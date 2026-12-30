// Turns Razer's own software off and back on, or starts its uninstallers.
// Off covers services, startup entries, scheduled tasks and running programs. Drivers are left alone.
// What was turned off is recorded under Software\rzmouse so it can be restored.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

// An entry in Windows' list of installed apps.
sealed class RazerProgram
{
    public string Name, Command, Key;
    public RegistryHive Hive;
    public RegistryView View;

    public bool IsInstalled()
    {
        using (RegistryKey hive = RegistryKey.OpenBaseKey(Hive, View))
        using (RegistryKey key = hive.OpenSubKey(Key))
            return key != null;
    }
}

static class RazerSoftware
{
    public const string OffArgument = "--razer-off", OnArgument = "--razer-on";

    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    const string SavedServices = @"Software\rzmouse\DisabledServices";
    const string SavedTasks = @"Software\rzmouse\DisabledTasks";
    const string SavedStartup = @"Software\rzmouse\Disabled"; // + Run or Run32

    static readonly string[] Folders = new[] { "ProgramW6432", "ProgramFiles(x86)", "ProgramData", "LocalAppData" }
        .Select(Environment.GetEnvironmentVariable)
        .Where(root => !string.IsNullOrEmpty(root))
        .SelectMany(root => new[] { root + @"\Razer\", root + @"\Razer Chroma SDK\" }).ToArray();

    // Startup keys and the matching StartupApproved key, which is what Task Manager toggles.
    static readonly string[,] StartupKeys =
    {
        { @"Software\Microsoft\Windows\CurrentVersion\Run", "Run" },
        { @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32" }
    };

    // True if any Razer software is running or set to start.
    public static bool IsOn()
    {
        return Services().Any() || Startup(Registry.CurrentUser).Any() || Startup(Registry.LocalMachine).Any()
            || Tasks().Any() || KillProcesses(false);
    }

    // True if anything that was turned off still exists, i.e. was not uninstalled since.
    public static bool CanRestore()
    {
        return SavedNames(Registry.LocalMachine, SavedServices).Any(ServiceExists)
            || CanRestoreStartup(Registry.LocalMachine) || CanRestoreStartup(Registry.CurrentUser)
            || CanRestoreTasks();
    }

    static bool ServiceExists(string name)
    {
        using (RegistryKey key = Registry.LocalMachine.OpenSubKey(ServicesKey + "\\" + name))
            return key != null;
    }

    static bool CanRestoreStartup(RegistryKey hive)
    {
        for (int i = 0; i < StartupKeys.GetLength(0); i++)
            using (RegistryKey run = hive.OpenSubKey(StartupKeys[i, 0]))
                if (run != null && SavedNames(hive, SavedStartup + StartupKeys[i, 1]).Intersect(run.GetValueNames()).Any())
                    return true;
        return false;
    }

    static bool CanRestoreTasks()
    {
        string[] saved = SavedNames(Registry.LocalMachine, SavedTasks);
        if (saved.Length == 0)
            return false;
        dynamic root = TaskScheduler().GetFolder("\\");
        foreach (string path in saved)
            try
            {
                root.GetTask(path);
                return true;
            }
            catch (System.IO.IOException) { } // uninstalled since
        return false;
    }

    // Razer programs in Windows' list of installed apps.
    public static List<RazerProgram> Installed()
    {
        List<RazerProgram> found = new List<RazerProgram>();
        AddInstalled(RegistryHive.LocalMachine, RegistryView.Registry64, found);
        AddInstalled(RegistryHive.LocalMachine, RegistryView.Registry32, found);
        AddInstalled(RegistryHive.CurrentUser, RegistryView.Default, found);
        return found;
    }

    static void AddInstalled(RegistryHive hive, RegistryView view, List<RazerProgram> found)
    {
        using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
        using (RegistryKey list = root.OpenSubKey(UninstallKey))
        {
            if (list == null)
                return;
            foreach (string id in list.GetSubKeyNames())
                using (RegistryKey key = list.OpenSubKey(id))
                {
                    string name = key.GetValue("DisplayName") as string;
                    string command = key.GetValue("UninstallString") as string;
                    string publisher = key.GetValue("Publisher") as string ?? name;
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(command)
                        || Equals(key.GetValue("SystemComponent"), 1) // hidden from the list
                        || !Regex.IsMatch(publisher, @"^Razer\b", RegexOptions.IgnoreCase))
                        continue;
                    RazerProgram program = new RazerProgram();
                    program.Name = name;
                    program.Command = command;
                    program.Key = UninstallKey + "\\" + id;
                    program.Hive = hive;
                    program.View = view;
                    found.Add(program);
                }
        }
    }

    // Runs a program's own uninstaller and waits for it to close, which does not mean it succeeded.
    // Returns false if the user declined the Windows prompt.
    public static bool Uninstall(RazerProgram program)
    {
        // The path is often unquoted even when it contains spaces.
        Match command = Regex.Match(program.Command, @"^\s*(?:""([^""]+)""|(.+?\.exe)(?=\s|$))\s*(.*)$", RegexOptions.IgnoreCase);
        if (!command.Success)
            throw new Exception("Could not start the uninstaller of " + program.Name);
        string file = command.Groups[1].Value + command.Groups[2].Value;
        string arguments = command.Groups[3].Value;
        if (Regex.IsMatch(file, @"(^|\\)msiexec\.exe$", RegexOptions.IgnoreCase))
            arguments = Regex.Replace(arguments, @"/I\s*(?=\{)", "/X", RegexOptions.IgnoreCase); // /I would offer a repair

        KillProcesses(true); // open apps can block their own removal
        ProcessStartInfo info = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(file), arguments);
        info.UseShellExecute = true; // lets the uninstaller ask for admin approval
        try
        {
            using (Process uninstaller = Process.Start(info))
                uninstaller.WaitForExit();
        }
        catch (Win32Exception e)
        {
            if (e.NativeErrorCode == 1223) // ERROR_CANCELLED
                return false;
            throw new Exception("Could not start the uninstaller of " + program.Name);
        }
        return true;
    }

    // Called from the normal app. Machine-wide changes run in an elevated copy, per-user ones here.
    // Returns false if the user declined the Windows prompt.
    public static bool Switch(bool on)
    {
        ProcessStartInfo info = new ProcessStartInfo(Application.ExecutablePath, on ? OnArgument : OffArgument);
        info.Verb = "runas";
        info.UseShellExecute = true;
        int exitCode;
        try
        {
            using (Process elevated = Process.Start(info))
            {
                elevated.WaitForExit();
                exitCode = elevated.ExitCode;
            }
        }
        catch (Win32Exception e)
        {
            if (e.NativeErrorCode == 1223) // ERROR_CANCELLED
                return false;
            throw;
        }
        SwitchStartup(Registry.CurrentUser, on);
        if (exitCode != 0)
            throw new Exception("Some Razer software could not be changed");
        return true;
    }

    // Entry point of the elevated copy; returns its exit code.
    public static int SwitchMachine(bool on)
    {
        try
        {
            SwitchStartup(Registry.LocalMachine, on);
            bool ok = on ? RestoreTasks() & RestoreServices() : DisableTasks() & DisableServices();
            if (!on)
                KillProcesses(true);
            return ok ? 0 : 1;
        }
        catch (Exception)
        {
            return 1;
        }
    }

    static bool IsRazer(string command)
    {
        if (command == null)
            return false;
        command = Environment.ExpandEnvironmentVariables(command).TrimStart('"', ' ');
        return Folders.Any(folder => command.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            && command.IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) < 0;
    }

    static string[] SavedNames(RegistryKey hive, string path)
    {
        using (RegistryKey key = hive.OpenSubKey(path))
            return key == null ? new string[0] : key.GetValueNames();
    }

    // Names and start modes of Razer services that are not disabled.
    static Dictionary<string, string> Services()
    {
        Dictionary<string, string> found = new Dictionary<string, string>();
        using (RegistryKey services = Registry.LocalMachine.OpenSubKey(ServicesKey))
            foreach (string name in services.GetSubKeyNames())
                using (RegistryKey key = services.OpenSubKey(name))
                {
                    int type = key.GetValue("Type") as int? ?? 0;
                    int start = key.GetValue("Start") as int? ?? 4;
                    // 0x30: programs rather than drivers
                    if ((type & 0x30) == 0 || start == 4 || !IsRazer(key.GetValue("ImagePath") as string))
                        continue;
                    bool delayed = (key.GetValue("DelayedAutostart") as int? ?? 0) != 0;
                    found[name] = start != 2 ? "demand" : delayed ? "delayed-auto" : "auto";
                }
        return found;
    }

    static bool DisableServices()
    {
        bool ok = true;
        Dictionary<string, string> services = Services();
        using (RegistryKey saved = Registry.LocalMachine.CreateSubKey(SavedServices))
            foreach (KeyValuePair<string, string> service in services)
            {
                saved.SetValue(service.Key, service.Value);
                ok &= Configure(service.Key, "disabled");
            }
        foreach (string name in services.Keys)
            try
            {
                using (ServiceController service = new ServiceController(name))
                {
                    if (service.Status != ServiceControllerStatus.Stopped)
                        service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                }
            }
            catch (Exception) { } // whatever does not stop is ended with the other processes
        return ok;
    }

    static bool RestoreServices()
    {
        bool ok = true;
        foreach (KeyValuePair<string, string> service in Saved(Registry.LocalMachine, SavedServices))
        {
            bool exists = ServiceExists(service.Key); // false if uninstalled since
            if (exists && !Configure(service.Key, service.Value))
            {
                ok = false;
                continue;
            }
            Forget(Registry.LocalMachine, SavedServices, service.Key);
            if (exists && service.Value != "demand")
                try
                {
                    using (ServiceController controller = new ServiceController(service.Key))
                        controller.Start();
                }
                catch (Exception) { } // it starts with Windows anyway
        }
        return ok;
    }

    static bool Configure(string service, string start)
    {
        ProcessStartInfo info = new ProcessStartInfo(Environment.SystemDirectory + @"\sc.exe",
            "config \"" + service + "\" start= " + start);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        using (Process sc = Process.Start(info))
        {
            sc.WaitForExit();
            return sc.ExitCode == 0;
        }
    }

    // Enabled Razer startup entries, as { StartupApproved key, name }.
    static List<string[]> Startup(RegistryKey hive)
    {
        List<string[]> found = new List<string[]>();
        for (int i = 0; i < StartupKeys.GetLength(0); i++)
            using (RegistryKey run = hive.OpenSubKey(StartupKeys[i, 0]))
            using (RegistryKey approved = hive.OpenSubKey(ApprovedKey + StartupKeys[i, 1]))
            {
                if (run == null)
                    continue;
                foreach (string name in run.GetValueNames())
                {
                    byte[] state = approved == null ? null : approved.GetValue(name) as byte[];
                    bool disabled = state != null && state.Length > 0 && (state[0] & 1) != 0;
                    if (!disabled && IsRazer(run.GetValue(name) as string))
                        found.Add(new[] { StartupKeys[i, 1], name });
                }
            }
        return found;
    }

    static void SwitchStartup(RegistryKey hive, bool on)
    {
        if (!on)
        {
            foreach (string[] entry in Startup(hive))
            {
                using (RegistryKey saved = hive.CreateSubKey(SavedStartup + entry[0]))
                    saved.SetValue(entry[1], "");
                SetApproved(hive, entry[0], entry[1], 3);
            }
            return;
        }
        for (int i = 0; i < StartupKeys.GetLength(0); i++)
            foreach (string name in SavedNames(hive, SavedStartup + StartupKeys[i, 1]))
            {
                SetApproved(hive, StartupKeys[i, 1], name, 2);
                Forget(hive, SavedStartup + StartupKeys[i, 1], name);
            }
    }

    static void SetApproved(RegistryKey hive, string list, string name, byte state)
    {
        byte[] value = new byte[12];
        value[0] = state;
        using (RegistryKey approved = hive.CreateSubKey(ApprovedKey + list))
            approved.SetValue(name, value);
    }

    // Paths of enabled scheduled tasks that run Razer programs.
    static List<string> Tasks()
    {
        List<string> found = new List<string>();
        dynamic scheduler = TaskScheduler();
        AddTasks(scheduler.GetFolder("\\"), found);
        return found;
    }

    static void AddTasks(dynamic folder, List<string> found)
    {
        foreach (dynamic task in folder.GetTasks(1)) // include hidden
        {
            if (!task.Enabled)
                continue;
            foreach (dynamic action in task.Definition.Actions)
                if (action.Type == 0 && IsRazer((string)action.Path)) // 0: runs a program
                {
                    found.Add((string)task.Path);
                    break;
                }
        }
        foreach (dynamic child in folder.GetFolders(0))
            AddTasks(child, found);
    }

    static dynamic TaskScheduler()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        scheduler.Connect();
        return scheduler;
    }

    static bool DisableTasks()
    {
        dynamic root = TaskScheduler().GetFolder("\\");
        using (RegistryKey saved = Registry.LocalMachine.CreateSubKey(SavedTasks))
            foreach (string path in Tasks())
            {
                saved.SetValue(path, "");
                root.GetTask(path).Enabled = false;
            }
        return true;
    }

    static bool RestoreTasks()
    {
        bool ok = true;
        dynamic root = TaskScheduler().GetFolder("\\");
        foreach (string path in SavedNames(Registry.LocalMachine, SavedTasks))
        {
            try { root.GetTask(path).Enabled = true; }
            catch (System.IO.FileNotFoundException) { }      // uninstalled since
            catch (System.IO.DirectoryNotFoundException) { } // uninstalled since
            catch (Exception)
            {
                ok = false;
                continue;
            }
            Forget(Registry.LocalMachine, SavedTasks, path);
        }
        return ok;
    }

    // Returns the recorded entries. Forget each one only once it is restored, so a failure can be retried.
    static Dictionary<string, string> Saved(RegistryKey hive, string path)
    {
        Dictionary<string, string> entries = new Dictionary<string, string>();
        using (RegistryKey key = hive.OpenSubKey(path))
        {
            if (key == null)
                return entries;
            foreach (string name in key.GetValueNames())
                entries[name] = (string)key.GetValue(name);
        }
        return entries;
    }

    static void Forget(RegistryKey hive, string path, string name)
    {
        using (RegistryKey key = hive.OpenSubKey(path, true))
            key.DeleteValue(name, false);
    }

    // Returns whether any Razer program is running, ending them all if asked.
    static bool KillProcesses(bool kill)
    {
        bool found = false;
        foreach (Process process in Process.GetProcesses())
            using (process)
                try
                {
                    if (!IsRazer(process.MainModule.FileName))
                        continue;
                    found = true;
                    if (kill)
                        process.Kill();
                }
                catch (Win32Exception) { }          // protected system process
                catch (InvalidOperationException) { } // already exited
        return found;
    }
}
