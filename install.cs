// Starting with Windows, and replacing older copies of the app with newer ones.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Installation
{
    public const string TrayArgument = "--tray";
    public const string UpdatedArgument = "--updated";      // started by the newer copy that replaced this file
    public const string HandedOverArgument = "--installed"; // started by another copy that then closed
    public const string RestartedArgument = "--restarted";  // started by the older version of this file it replaced
    public const string RunningEvent = @"Local\rzmouse-show";

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string RunName = "rzmouse";
    const string OwnKey = @"Software\rzmouse", PathName = "Path"; // where the app last ran
    const string FileName = "rzmouse-tray.exe"; // in the file's version info, so it survives renaming
    const string CommandLineName = "rzmouse.exe"; // optional; also a resource of this program

    static readonly string Self = Application.ExecutablePath;

    // Updates older copies, then starts the installed one. Returns true if it did, so this process should close.
    // The copy that starts with Windows counts as installed; otherwise the one that was updated does.
    public static bool HandOver(bool tray)
    {
        Version mine = VersionOf(Self);
        string startup = StartupPath();
        string home = null;
        List<string> old = new List<string>();
        foreach (string path in OtherCopies(startup))
        {
            if (VersionOf(path) < mine)
                old.Add(path);
            else if (Same(path, startup))
                home = path;
        }

        bool updated = false;
        if (old.Count > 0)
        {
            Close(old);
            byte[] content = File.ReadAllBytes(Self);
            foreach (string path in old)
                if (Replace(path, content))
                {
                    DeleteSoon(path + ".old");
                    updated = true;
                    home = home ?? path;
                }
            // If the old file could not be replaced, don't let it start with Windows again.
            if (old.Any(path => Same(path, startup)))
                WriteRunCommand(home ?? Self);
        }
        if (home == null)
            return false;

        ProcessStartInfo info = new ProcessStartInfo(home,
            (updated ? UpdatedArgument : HandedOverArgument) + (tray ? " " + TrayArgument : ""));
        info.UseShellExecute = false;
        try
        {
            using (Process.Start(info))
                return true;
        }
        catch (Win32Exception)
        {
            return false; // run from here instead
        }
    }

    // Replaces the running program's file. Windows allows renaming it but not deleting it,
    // so the new version removes the renamed file in FinishUpdate.
    public static bool ReplaceSelf(byte[] content)
    {
        return Replace(Self, content);
    }

    public static void Restart(bool tray)
    {
        ProcessStartInfo info = new ProcessStartInfo(Self, RestartedArgument + (tray ? " " + TrayArgument : ""));
        info.UseShellExecute = false;
        using (Process.Start(info)) { }
    }

    // Waits for the version that started this one to close.
    public static void WaitForOldVersion()
    {
        EventWaitHandle running;
        for (int i = 0; i < 100 && EventWaitHandle.TryOpenExisting(RunningEvent, out running); i++)
        {
            running.Dispose();
            Thread.Sleep(100);
        }
    }

    // Removes what ReplaceSelf left, and updates an older command-line program in the same folder.
    public static void FinishUpdate()
    {
        DeleteSoon(Self + ".old");

        string path = Path.Combine(Path.GetDirectoryName(Self), CommandLineName);
        Version version = VersionOf(path, CommandLineName);
        if (version == null || version >= VersionOf(Self))
            return;
        using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(CommandLineName))
        using (MemoryStream content = new MemoryStream())
        {
            resource.CopyTo(content);
            if (Replace(path, content.ToArray()))
                DeleteSoon(path + ".old");
        }
    }

    public static void RememberPath()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(OwnKey))
            key.SetValue(PathName, Self);
    }

    // Points the startup entry here if the file it names is gone, i.e. the app was moved.
    public static void RepairStartup()
    {
        string path = StartupPath();
        if (path != null && !File.Exists(path))
            WriteRunCommand(Self);
    }

    public static bool StartsWithWindows()
    {
        if (!Same(StartupPath(), Self))
            return false;
        // Task Manager turns entries off here; an odd first byte means off.
        byte[] state = ReadValue(ApprovedKey, RunName) as byte[];
        return state == null || state.Length == 0 || (state[0] & 1) == 0;
    }

    public static void SetStartsWithWindows(bool enabled)
    {
        using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
            if (approved != null)
                approved.DeleteValue(RunName, false); // no value means on
        if (enabled)
            WriteRunCommand(Self);
        else
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                key.DeleteValue(RunName, false);
    }

    static void WriteRunCommand(string path)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            key.SetValue(RunName, "\"" + path + "\" " + TrayArgument);
    }

    // The file that starts with Windows, or null.
    static string StartupPath()
    {
        string command = ReadValue(RunKey, RunName) as string;
        if (command == null)
            return null;
        string[] parts = command.Split('"');
        return parts.Length > 1 ? parts[1] : command;
    }

    static object ReadValue(string path, string name)
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path))
            return key == null ? null : key.GetValue(name);
    }

    static bool Same(string a, string b)
    {
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    // Other copies of the app that start with Windows, ran last, or are running now.
    static List<string> OtherCopies(string startup)
    {
        List<string> paths = new List<string>();
        paths.Add(startup);
        paths.Add(ReadValue(OwnKey, PathName) as string);
        EventWaitHandle running;
        if (EventWaitHandle.TryOpenExisting(RunningEvent, out running))
        {
            running.Dispose();
            ForEachProcess((process, path) => paths.Add(path));
        }
        return paths.Where(path => path != null && !Same(path, Self))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => VersionOf(path) != null).ToList();
    }

    // Returns null if the file is missing or is not this app. Versions before 1.1.2 report 0.0.0.0.
    static Version VersionOf(string path, string originalName = FileName)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            return Same(info.OriginalFilename, originalName)
                ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) : null;
        }
        catch (Exception) // the path comes from the registry and can be anything
        {
            return null;
        }
    }

    // Visits the other programs of this Windows session that may be inspected.
    static void ForEachProcess(Action<Process, string> visit)
    {
        using (Process self = Process.GetCurrentProcess())
            foreach (Process process in Process.GetProcesses())
                using (process)
                    try
                    {
                        if (process.SessionId == self.SessionId && process.Id != self.Id)
                            visit(process, process.MainModule.FileName);
                    }
                    catch (Win32Exception) { }           // protected or elevated
                    catch (InvalidOperationException) { } // already exited
    }

    static void Close(List<string> paths)
    {
        ForEachProcess(delegate(Process process, string path)
        {
            if (!paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                return;
            // Ends the message loop, so the app removes its tray icon. Closing its window would only hide it.
            foreach (ProcessThread thread in process.Threads)
                PostThreadMessage(thread.Id, 0x12, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
            if (!process.WaitForExit(3000))
            {
                process.Kill();
                process.WaitForExit(3000);
            }
        });
    }

    // Puts a new version in place of a file, which is renamed to .old.
    // Returns false, leaving the file as it was, if that is not possible.
    static bool Replace(string path, byte[] content)
    {
        string fresh = path + ".new", backup = path + ".old";
        for (int attempt = 0; attempt < 12; attempt++)
            try
            {
                File.WriteAllBytes(fresh, content);
                File.Delete(backup);
                File.Move(path, backup);
                try
                {
                    File.Move(fresh, path);
                }
                catch
                {
                    File.Move(backup, path);
                    throw;
                }
                return true;
            }
            catch (IOException)
            {
                Thread.Sleep(250); // e.g. a virus scanner is still reading it
            }
            catch (UnauthorizedAccessException)
            {
                break;
            }
        DeleteSoon(fresh);
        return false;
    }

    static void DeleteSoon(string path)
    {
        for (int attempt = 0; attempt < 12; attempt++)
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException) { Thread.Sleep(250); }
            catch (UnauthorizedAccessException) { Thread.Sleep(250); } // the program is still closing
    }

    [DllImport("user32.dll")]
    static extern bool PostThreadMessage(int thread, int message, IntPtr w, IntPtr l);
}
