// Razer mouse detection and settings, shared by the CLI and the tray app.
// Models differ only in transaction ID, polling command and DPI stage support, so those are
// probed with read-only commands instead of being looked up per model.
// Protocol reference: https://github.com/openrazer/openrazer
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

sealed class MouseState
{
    public string Name;
    public int DpiX, DpiY;
    public int ActiveStage;
    public int[] StagesX, StagesY; // null if the mouse has no configurable stages
    public int[] Rates;            // selectable polling rates; empty if not configurable
    public int PollRate;
}

sealed class Mouse : IDisposable
{
    // Range across all models. The rated maximum can't be queried, and some mice accept values above it.
    public const int MinDpi = 100, MaxDpi = 50000, MaxStages = 5;

    static readonly byte[] TransactionIds = { 0x1F, 0x3F, 0xFF };
    static readonly int[] NoRates = { };
    static readonly int[] StandardRates = { 125, 500, 1000 };
    static readonly int[] HighRates = { 125, 500, 1000, 2000, 4000, 8000 };

    sealed class Features
    {
        public string Path;
        public byte DpiId, DpiStore;
        public byte StagesId; // 0 if unsupported
        public byte PollId;   // 0 if unsupported
        public int[] Rates;
    }

    // Held while a Mouse is open: the tray app and the CLI would otherwise take each other's replies.
    static readonly Mutex exclusive = CreateMutex();

    static Features known; // last detected mouse
    static readonly HashSet<string> notMice = new HashSet<string>();

    readonly HidDevice device;
    readonly Features features;

    Mouse(HidDevice device, Features features)
    {
        this.device = device;
        this.features = features;
    }

    public void Dispose()
    {
        device.Dispose();
        exclusive.ReleaseMutex();
    }

    static Mutex CreateMutex()
    {
        // Lets a normal process share a mutex created by an elevated one.
        MutexSecurity security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            MutexRights.FullControl, AccessControlType.Allow));
        bool created;
        return new Mutex(false, @"Local\rzmouse-device", out created, security);
    }

    // Must be disposed on the same thread, which owns the mutex.
    public static Mouse Open()
    {
        try
        {
            if (!exclusive.WaitOne(10000))
                throw new Exception("Another rzmouse program is busy with the mouse. Try again");
        }
        catch (AbandonedMutexException) { } // the other program was killed; the mutex is ours now
        try
        {
            return Find();
        }
        catch
        {
            exclusive.ReleaseMutex();
            throw;
        }
    }

    static Mouse Find()
    {
        List<string> paths = HidDevice.RazerPaths();
        notMice.IntersectWith(paths);

        if (known != null && paths.Contains(known.Path))
        {
            HidDevice device = HidDevice.Open(known.Path);
            if (device != null)
                return new Mouse(device, known);
        }
        known = null;

        bool silent = false;
        foreach (string path in paths)
        {
            if (notMice.Contains(path))
                continue;
            HidDevice device = HidDevice.Open(path);
            if (device == null)
                continue;
            bool rejected;
            known = Detect(device, path, out rejected);
            if (known != null)
                return new Mouse(device, known);
            device.Dispose();
            if (rejected)
                notMice.Add(path);
            else
                silent = true;
        }

        if (silent)
            throw new Exception("Razer device found, but no mouse is answering. Is it turned on?");
        throw new Exception(notMice.Count > 0
            ? "Razer device found, but it is not a supported mouse"
            : "No supported Razer mouse found");
    }

    // rejected: the device answered and is definitely not a supported mouse, so don't ask again.
    static Features Detect(HidDevice device, string path, out bool rejected)
    {
        bool answered = false, asleep = false;
        rejected = false;
        Features f = new Features();
        f.Path = path;
        byte[] reply;

        for (byte store = 0; store < 2 && f.DpiId == 0; store++)
        {
            foreach (byte id in TransactionIds)
            {
                byte[] args = new byte[7];
                args[0] = store;
                int status = device.Send(id, 0x04, 0x85, args, out reply);
                if (status == HidDevice.Ok && U16(reply, 1) != 0)
                {
                    f.DpiId = id;
                    f.DpiStore = store;
                    break;
                }
                answered |= status != HidDevice.NoReply;
                asleep |= status == HidDevice.Timeout;
            }
        }
        if (f.DpiId == 0)
        {
            rejected = answered && !asleep;
            return null;
        }

        f.StagesId = Probe(device, f.DpiId, 0x04, 0x86, StagesQuery(),
            r => r[2] >= 1 && r[2] <= MaxStages);

        f.Rates = HighRates;
        f.PollId = Probe(device, f.DpiId, 0x00, 0xC0, new byte[1], r => Array.IndexOf(HighRates, Rate(8000, r[1])) >= 0);
        if (f.PollId == 0)
        {
            f.Rates = StandardRates;
            f.PollId = Probe(device, f.DpiId, 0x00, 0x85, new byte[1], r => r[0] != 0);
        }
        if (f.PollId == 0)
            f.Rates = NoRates;
        return f;
    }

    // Returns the transaction ID that works for a command, or 0.
    static byte Probe(HidDevice device, byte likely, byte commandClass, byte commandId, byte[] args,
        Predicate<byte[]> valid)
    {
        byte[] reply;
        if (device.Send(likely, commandClass, commandId, args, out reply) == HidDevice.Ok && valid(reply))
            return likely;
        foreach (byte id in TransactionIds)
            if (id != likely && device.Send(id, commandClass, commandId, args, out reply) == HidDevice.Ok && valid(reply))
                return id;
        return 0;
    }

    byte[] Send(byte id, byte commandClass, byte commandId, byte[] args)
    {
        byte[] reply;
        int status = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            status = device.Send(id, commandClass, commandId, args, out reply);
            if (status == HidDevice.Ok)
                return reply;
            if (status != HidDevice.Failure && status != HidDevice.Timeout)
                break;
        }
        if (status == HidDevice.NoReply || status == HidDevice.Timeout)
        {
            known = null; // e.g. switched from dongle to cable: search again next time
            throw new Exception("The mouse stopped answering");
        }
        throw new Exception(string.Format("The mouse rejected the setting (command {0:X2}/{1:X2}, status {2})",
            commandClass, commandId, status));
    }

    public MouseState Read()
    {
        MouseState state = new MouseState();
        state.Name = device.Name;
        byte[] dpi = ReadDpi();
        state.DpiX = U16(dpi, 1);
        state.DpiY = U16(dpi, 3);
        if (features.StagesId != 0)
        {
            byte[] stages = ReadStages();
            int count = Math.Min((int)stages[2], MaxStages);
            state.ActiveStage = stages[1];
            state.StagesX = new int[count];
            state.StagesY = new int[count];
            for (int i = 0; i < count; i++)
            {
                state.StagesX[i] = U16(stages, 4 + i * 7);
                state.StagesY[i] = U16(stages, 6 + i * 7);
            }
        }
        state.Rates = features.Rates;
        if (features.PollId != 0)
            state.PollRate = ReadPoll();
        return state;
    }

    public void SetDpi(int x, int y)
    {
        byte[] a = new byte[7];
        a[0] = 1; // persistent storage
        PutDpi(a, 1, x, y);
        Send(features.DpiId, 0x04, 0x05, a);

        byte[] now = ReadDpi();
        if (U16(now, 1) != x || U16(now, 3) != y)
            throw new Exception("The mouse did not accept that DPI; it is using " + U16(now, 1) + " x " + U16(now, 3));
    }

    // active: 1-based stage to switch to
    public void SetStages(int[] x, int[] y, int active)
    {
        if (features.StagesId == 0)
            throw new Exception("This mouse has no configurable DPI stages");

        byte[] a = new byte[0x26];
        a[0] = 1; // persistent storage
        a[1] = (byte)active;
        a[2] = (byte)x.Length;
        for (int i = 0; i < x.Length; i++)
        {
            a[3 + i * 7] = (byte)i;
            PutDpi(a, 4 + i * 7, x[i], y[i]);
        }
        Send(features.StagesId, 0x04, 0x06, a);

        byte[] now = ReadStages();
        bool kept = now[2] == x.Length;
        for (int i = 0; kept && i < x.Length; i++)
            kept = U16(now, 4 + i * 7) == x[i] && U16(now, 6 + i * 7) == y[i];
        if (!kept)
            throw new Exception("The mouse did not accept those DPI stages as entered");

        SetDpi(x[active - 1], y[active - 1]);
    }

    // Switches to one of the mouse's stages (1-based), like its DPI button does.
    public void SelectStage(int stage)
    {
        byte[] a = ReadStages();
        if (stage > a[2])
            throw new Exception("The mouse no longer has that DPI stage");
        Array.Resize(ref a, 0x26);
        a[0] = 1; // persistent storage
        a[1] = (byte)stage;
        for (int i = 0; i < a[2]; i++)
            a[3 + i * 7] = (byte)i;
        Send(features.StagesId, 0x04, 0x06, a);

        int offset = 4 + (stage - 1) * 7;
        SetDpi(U16(a, offset), U16(a, offset + 2));
    }

    public void SetPoll(int hz)
    {
        if (Array.IndexOf(features.Rates, hz) < 0)
            throw new Exception("This mouse does not support " + hz + " Hz");

        if (features.Rates == HighRates)
        {
            // Synapse sends this command once with 0 and once with 1.
            Send(features.PollId, 0x00, 0x40, new byte[] { 0, (byte)(8000 / hz) });
            Send(features.PollId, 0x00, 0x40, new byte[] { 1, (byte)(8000 / hz) });
        }
        else
        {
            Send(features.PollId, 0x00, 0x05, new byte[] { (byte)(1000 / hz) });
        }

        int now = ReadPoll();
        if (now != hz)
            throw new Exception("The mouse did not accept " + hz + " Hz; it is using " + now + " Hz");
    }

    byte[] ReadDpi()
    {
        byte[] args = new byte[7];
        args[0] = features.DpiStore;
        return Send(features.DpiId, 0x04, 0x85, args);
    }

    byte[] ReadStages()
    {
        return Send(features.StagesId, 0x04, 0x86, StagesQuery());
    }

    int ReadPoll()
    {
        return features.Rates == HighRates
            ? Rate(8000, Send(features.PollId, 0x00, 0xC0, new byte[1])[1])
            : Rate(1000, Send(features.PollId, 0x00, 0x85, new byte[1])[0]);
    }

    static byte[] StagesQuery()
    {
        byte[] args = new byte[0x26];
        args[0] = 1; // persistent storage
        return args;
    }

    static int Rate(int max, byte divisor)
    {
        return divisor == 0 ? 0 : max / divisor;
    }

    static void PutDpi(byte[] a, int offset, int x, int y)
    {
        a[offset] = (byte)(x >> 8);
        a[offset + 1] = (byte)x;
        a[offset + 2] = (byte)(y >> 8);
        a[offset + 3] = (byte)y;
    }

    static int U16(byte[] a, int offset)
    {
        return a[offset] << 8 | a[offset + 1];
    }
}

// A Razer control interface: 90-byte reports exchanged as HID feature reports.
sealed class HidDevice : IDisposable
{
    public const int NoReply = 0, Ok = 2, Failure = 3, Timeout = 4;
    const int Busy = 1;
    const int ReportLength = 91; // report ID + 90-byte Razer report

    readonly SafeFileHandle handle;

    HidDevice(SafeFileHandle handle)
    {
        this.handle = handle;
    }

    public void Dispose()
    {
        handle.Dispose();
    }

    // Returns null if the interface is not a Razer control interface.
    public static HidDevice Open(string path)
    {
        // Windows holds mouse collections exclusively; zero access still permits feature reports.
        SafeFileHandle h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (!h.IsInvalid && FeatureLength(h) == ReportLength)
            return new HidDevice(h);
        h.Dispose();
        return null;
    }

    public string Name
    {
        get
        {
            StringBuilder name = new StringBuilder(127);
            return HidD_GetProductString(handle, name, name.Capacity * 2) && name.Length > 0
                ? name.ToString() : "Razer mouse";
        }
    }

    // Returns the device's status code; reply holds the 80 argument bytes when it is Ok.
    public int Send(byte transactionId, byte commandClass, byte commandId, byte[] args, out byte[] reply)
    {
        reply = null;
        byte[] request = new byte[ReportLength];
        request[2] = transactionId;
        request[6] = (byte)args.Length;
        request[7] = commandClass;
        request[8] = commandId;
        args.CopyTo(request, 9);
        for (int i = 3; i < 89; i++)
            request[89] ^= request[i];

        if (!HidD_SetFeature(handle, request, request.Length))
            return NoReply;

        // Wired mice answer within milliseconds; some wireless ones need about 400 ms.
        byte[] response = new byte[ReportLength];
        int status = NoReply;
        for (int attempt = 0; attempt < 60; attempt++)
        {
            Thread.Sleep(10);
            response[0] = 0;
            // Skip replies to other software talking to the mouse.
            if (!HidD_GetFeature(handle, response, response.Length) || response[2] != transactionId
                || response[7] != commandClass || response[8] != commandId)
                continue;
            status = response[1];
            if (status > Busy)
                break;
        }
        if (status == Busy)
            status = Ok; // some models never clear this flag although the command succeeded
        if (status == Ok)
        {
            reply = new byte[80];
            Array.Copy(response, 9, reply, 0, reply.Length);
        }
        return status;
    }

    static int FeatureLength(SafeFileHandle h)
    {
        IntPtr data;
        if (!HidD_GetPreparsedData(h, out data))
            return 0;
        try
        {
            ushort[] caps = new ushort[32]; // HIDP_CAPS; index 4 is FeatureReportByteLength
            return HidP_GetCaps(data, caps) == 0x00110000 ? caps[4] : 0;
        }
        finally
        {
            HidD_FreePreparsedData(data);
        }
    }

    public static List<string> RazerPaths()
    {
        List<string> paths = new List<string>();
        Guid hid;
        HidD_GetHidGuid(out hid);
        IntPtr set = SetupDiGetClassDevs(ref hid, null, IntPtr.Zero, 0x12); // present device interfaces
        if (set == new IntPtr(-1))
            throw new Win32Exception();
        try
        {
            InterfaceData item = new InterfaceData();
            item.Size = Marshal.SizeOf(typeof(InterfaceData));
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref item); i++)
            {
                int size;
                SetupDiGetDeviceInterfaceDetail(set, ref item, IntPtr.Zero, 0, out size, IntPtr.Zero);
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, 8); // x64 SP_DEVICE_INTERFACE_DETAIL_DATA size
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref item, detail, size, out size, IntPtr.Zero))
                        throw new Win32Exception();
                    string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                    if (path.IndexOf("vid_1532&", StringComparison.OrdinalIgnoreCase) >= 0)
                        paths.Add(path);
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return paths;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct InterfaceData
    {
        public int Size;
        public Guid Class;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("hid.dll")]
    static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_SetFeature(SafeFileHandle h, byte[] report, int length);
    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_GetFeature(SafeFileHandle h, [In, Out] byte[] report, int length);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder name, int bytes);
    [DllImport("hid.dll")]
    static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")]
    static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")]
    static extern int HidP_GetCaps(IntPtr data, [Out] ushort[] caps);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid, int index,
        ref InterfaceData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail,
        int size, out int required, IntPtr device);
    [DllImport("setupapi.dll")]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
