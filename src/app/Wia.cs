// WIA button-event registration (persistent events in the registry), handler status, and the TWAIN driver install helper.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HpScanApp
{
    /// <summary>
    /// Registers this app as the handler of the scanner's buttons and reports who handles them.
    /// </summary>
    /// <remarks>
    /// Registry layout (all under HKLM, so changes need admin rights):
    /// <list type="bullet">
    /// <item>Global list: <c>SYSTEM\CurrentControlSet\Control\StillImage\Events\&lt;event name&gt;</c>. Each event key has a
    /// <c>GUID</c> value (the event GUID, see <see cref="Events"/>) and one subkey per registered handler, whose
    /// <c>Cmdline</c> value is the command Windows runs. The installer (hpgt3770.inf) creates the 3770_* keys here.</item>
    /// <item>Per device: <c>SYSTEM\CurrentControlSet\Control\Class\{6BDD1FC6-...}\&lt;nnnn&gt;\Events\&lt;event name&gt;</c>, the
    /// device class key of the imaging device. <c>RegisterPersistentEvent</c> with a device id writes the handler there
    /// instead of into the global list, with the same GUID/Cmdline layout.</item>
    /// </list>
    /// Both places are read, because a handler may live in either one (installer-made ones in the global list,
    /// ones made by this app through WIA in the device key); reading only one would miss handlers or leave
    /// duplicates behind that make Windows ask which program to run.
    /// </remarks>
    public static class Wia
    {
        /// <summary>The WIA device name of the scanner.</summary>
        public const string DeviceName = "HP Scanjet 3770";

        /// <summary>Button event GUIDs from hpgt3770.inf, by button name.</summary>
        public static readonly Dictionary<string, string> Events = new Dictionary<string, string>
        {
            { "scan", "{1ABA425C-1AAA-4c4d-A4E3-9A43D86D53E0}" },
            { "copy", "{A579C79B-BEB6-4fa7-AB2E-571B78E4EB18}" },
            { "share", "{7DCD6EC9-3E05-4eaf-B229-2B6B39C445AA}" }
        };

        /// <summary>Button titles used in the handler names, by button name.</summary>
        public static readonly Dictionary<string, string> Titles = new Dictionary<string, string>
        {
            { "scan", "Scan" },
            { "copy", "Copy" },
            { "share", "HP Instant Share" }
        };

        // Global list of persistent events (see the class remarks).
        private const string EventsKey = @"SYSTEM\CurrentControlSet\Control\StillImage\Events";

        // Device class key of the imaging devices ({6BDD1FC6-...} is GUID_DEVCLASS_IMAGE); each device is a numbered subkey.
        private const string ScannerClass = @"SYSTEM\CurrentControlSet\Control\Class\{6BDD1FC6-810F-11D0-BEC7-08002BE2092F}";

        // Test registrations may only live under this HKCU key (see Root).
        private const string TestRootPrefix = @"Software\hpscan-test";

        // Length of "--event " in a handler command line.
        private const int EventArgLength = 8;

        /// <summary>Folder of the TWAIN driver (data source) the TWAIN installer writes.</summary>
        public static string TwainDir
        {
            get { return Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows", "twain_64", "HpScan3770"); }
        }

        /// <summary>True when the TWAIN installer script is next to the program (so the Install button can work).</summary>
        public static bool TwainCanInstall
        {
            get { return TwainScript != null; }
        }

        private static string TwainSource
        {
            get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "twain", "HpScan3770.ds"); }
        }

        /// <summary>Finds twain\install.ps1 in the repository layout (..\twain) or the installed layout (.\twain); null if neither exists.</summary>
        private static string TwainScript
        {
            get
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                string[] candidates = new[]
                {
                    Path.Combine(dir, "..", "twain", "install.ps1"),
                    Path.Combine(dir, "twain", "install.ps1")
                };
                foreach (string candidate in candidates)
                {
                    if (File.Exists(candidate))
                    {
                        return Path.GetFullPath(candidate);
                    }
                }

                return null;
            }
        }

        /// <summary>
        /// Needs admin. Registers a handler for every button whose action is not None and removes the rest.
        /// </summary>
        /// <param name="cfg">The settings that say which buttons have an action.</param>
        /// <param name="removeAll">Remove every registration instead.</param>
        /// <returns>0 = done, 1 = failed, 3 = the scanner was not found by WIA.</returns>
        public static int Apply(Settings cfg, bool removeAll)
        {
            try
            {
                dynamic deviceManager = Activator.CreateInstance(Type.GetTypeFromProgID("WIA.DeviceManager"));
                dynamic device = FindDevice(deviceManager);
                if (device == null)
                {
                    Log.Write("register: " + DeviceName + " not found by WIA (plugged in?)");
                    return 3;
                }

                string deviceId = (string)device.DeviceID;
                // Registrations of another copy of this app (e.g. the build folder next to an installed copy)
                // would make Windows ask which one to run.
                string self = Application.ExecutablePath;
                try
                {
                    EachOurs(delegate(RegistryKey eventKey, string handlerName, string cmdline)
                    {
                        if (!string.Equals(ExeOf(cmdline), self, StringComparison.OrdinalIgnoreCase))
                        {
                            DeleteHandler(eventKey, handlerName);
                            Log.Write("removed other copy's handler " + cmdline);
                        }
                    });
                }
                catch (Exception e)
                {
                    Log.Write("cleanup of other copies failed: " + e.Message);
                }

                foreach (string button in Settings.Buttons)
                {
                    string name = "HP Scanjet 3770 " + Titles[button];
                    string description = "HP Scanjet 3770 app: " + Titles[button] + " button";
                    // Windows would otherwise keep pointing the event's default at the handler about to vanish.
                    ForEachButtonHandler(button, ReleaseDefault);
                    try
                    {
                        deviceManager.UnregisterPersistentEvent(Cmd(button), name, description, "", Events[button], deviceId);
                    }
                    catch
                    {
                        // Not registered: nothing to remove.
                    }

                    if (!removeAll && cfg.Button(button).Action != "none")
                    {
                        deviceManager.RegisterPersistentEvent(
                            Cmd(button), name, description, Application.ExecutablePath + ",0", Events[button], deviceId);
                        Log.Write("registered " + button + " -> " + Cmd(button));

                        // With several handlers registered Windows asks which to run, unless DefaultHandler names one.
                        ForEachButtonHandler(button, MakeDefault);
                    }
                    else
                    {
                        Log.Write("unregistered " + button);
                    }
                }

                return 0;
            }
            catch (Exception e)
            {
                Log.Write("register failed: " + e);
                return 1;
            }
        }

        /// <summary>
        /// Reads the persistent-event registry (global StillImage\Events and the device's own Events keys).
        /// Returns "yes" (this exe), "other:&lt;exe&gt;" (another copy of this app) or "no".
        /// </summary>
        /// <param name="button">scan, copy or share.</param>
        /// <returns>The status text described above.</returns>
        public static string Status(string button)
        {
            string result = "no";
            string mine = Cmd(button);
            try
            {
                foreach (string keyPath in EventKeyPaths())
                {
                    using (RegistryKey eventKey = Root.OpenSubKey(keyPath))
                    {
                        if (eventKey == null)
                        {
                            continue;
                        }

                        // Only event keys whose GUID is this button's event are relevant.
                        string guid = eventKey.GetValue("GUID") as string;
                        if (guid == null || !string.Equals(guid, Events[button], StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        foreach (string handlerName in eventKey.GetSubKeyNames())
                        {
                            using (RegistryKey handler = eventKey.OpenSubKey(handlerName))
                            {
                                string cmd = handler.GetValue("Cmdline") as string ?? "";
                                if (string.Equals(cmd, mine, StringComparison.OrdinalIgnoreCase))
                                {
                                    return "yes";
                                }

                                bool forThisButton = cmd.IndexOf("--event " + button, StringComparison.OrdinalIgnoreCase) >= 0;
                                if (IsOurs(cmd) && forThisButton)
                                {
                                    result = "other:" + ExeOf(cmd);
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Unreadable registry (no rights, key vanished): report what was found so far.
            }

            return result;
        }

        /// <summary>
        /// Read-only: handlers other programs registered for the scanner's button events (and the generic scan-button events).
        /// Never changed by this app.
        /// </summary>
        /// <returns>One line per foreign handler, or a message when there are none.</returns>
        public static string OtherHandlers()
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                using (RegistryKey events = Root.OpenSubKey(EventsKey))
                {
                    if (events == null)
                    {
                        return "(no event registry found)";
                    }

                    foreach (string eventName in events.GetSubKeyNames())
                    {
                        // The scanner's own events (3770_*) and the generic scan-button events.
                        bool relevant = eventName.StartsWith("3770_", StringComparison.OrdinalIgnoreCase)
                            || eventName == "ScanButton"
                            || eventName == "STIProxyEvent";
                        using (RegistryKey eventKey = events.OpenSubKey(eventName))
                        {
                            if (!relevant)
                            {
                                continue;
                            }

                            foreach (string handlerName in eventKey.GetSubKeyNames())
                            {
                                using (RegistryKey handler = eventKey.OpenSubKey(handlerName))
                                {
                                    string cmd = handler.GetValue("Cmdline") as string ?? "";
                                    string displayName = handler.GetValue("Name") as string ?? handlerName;

                                    // Skip ours, and the plain Windows default handler (no command line).
                                    if (IsOurs(cmd) || cmd.Length == 0)
                                    {
                                        continue;
                                    }

                                    sb.AppendLine(eventName + ": " + displayName + "  " + cmd);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                return "(cannot read: " + e.Message + ")";
            }

            return sb.Length == 0 ? "No other programs are registered for the scanner's buttons." : sb.ToString().TrimEnd();
        }

        // ---- installer helpers (run elevated / as SYSTEM, registry only: works with the scanner unplugged) ----

        /// <summary>Removes every button registration that runs HpScan3770.exe, whatever the settings say.</summary>
        /// <returns>0 = done, 1 = failed.</returns>
        public static int UnregisterAll()
        {
            try
            {
                int removed = EachOurs(delegate(RegistryKey eventKey, string handlerName, string cmdline)
                {
                    DeleteHandler(eventKey, handlerName);
                });
                Log.Write("unregister-all: removed " + removed);
                return 0;
            }
            catch (Exception e)
            {
                Log.Write("unregister-all failed: " + e.Message);
                return 1;
            }
        }

        /// <summary>
        /// Registry only (no WIA, no scanner needed, no user settings): in every scanner device instance that has the three
        /// button events, leaves exactly one handler of this exe per button and makes it the event's DefaultHandler.
        /// </summary>
        /// <returns>0 = done (also when no device instance exists yet), 1 = failed.</returns>
        public static int InstallHandlers()
        {
            try
            {
                string exe = Application.ExecutablePath;
                int devices = 0;
                using (RegistryKey deviceClass = Root.OpenSubKey(ScannerClass))
                {
                    if (deviceClass != null)
                    {
                        foreach (string device in deviceClass.GetSubKeyNames())
                        {
                            if (InstallHandlersFor(ScannerClass + "\\" + device + "\\Events", exe))
                            {
                                devices++;
                            }
                        }
                    }
                }

                Log.Write(devices > 0
                    ? "install-handlers: " + devices + " device instance(s) -> " + exe
                    : "install-handlers: no scanner device instance with button events found (driver not installed yet); nothing to do");
                return 0;
            }
            catch (Exception e)
            {
                Log.Write("install-handlers failed: " + e.Message);
                return 1;
            }
        }

        private static bool InstallHandlersFor(string eventsPath, string exe)
        {
            using (RegistryKey events = Root.OpenSubKey(eventsPath))
            {
                if (events == null)
                {
                    return false;
                }

                Dictionary<string, string> eventKeys = new Dictionary<string, string>();
                foreach (string name in events.GetSubKeyNames())
                {
                    using (RegistryKey eventKey = events.OpenSubKey(name))
                    {
                        string guid = eventKey == null ? null : eventKey.GetValue("GUID") as string;
                        foreach (string button in Settings.Buttons)
                        {
                            if (guid != null && string.Equals(guid, Events[button], StringComparison.OrdinalIgnoreCase))
                            {
                                eventKeys[button] = name;
                            }
                        }
                    }
                }

                if (eventKeys.Count != Settings.Buttons.Length)
                {
                    return false;
                }

                foreach (string button in Settings.Buttons)
                {
                    using (RegistryKey eventKey = Root.OpenSubKey(eventsPath + "\\" + eventKeys[button], true))
                    {
                        InstallHandler(eventKey, button, exe);
                    }
                }

                return true;
            }
        }

        private static void InstallHandler(RegistryKey eventKey, string button, string exe)
        {
            string wanted = "\"" + exe + "\" --event " + button;
            string kept = null;
            List<string> extra = new List<string>();
            foreach (string handlerName in eventKey.GetSubKeyNames())
            {
                string cmd;
                using (RegistryKey handler = eventKey.OpenSubKey(handlerName))
                {
                    cmd = handler == null ? "" : handler.GetValue("Cmdline") as string ?? "";
                }

                if (!IsOurs(cmd) || cmd.IndexOf("--event " + button, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (kept == null)
                {
                    kept = handlerName;
                }
                else if (string.Equals(cmd, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    extra.Add(kept);
                    kept = handlerName;
                }
                else
                {
                    extra.Add(handlerName);
                }
            }

            if (kept == null)
            {
                kept = "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";
                Log.Write("install-handlers: new " + button + " handler " + kept + " in " + eventKey.Name);
            }

            using (RegistryKey handler = eventKey.CreateSubKey(kept))
            {
                handler.SetValue("Name", "HP Scanjet 3770 " + Titles[button]);
                handler.SetValue("Desc", "HP Scanjet 3770 app: " + Titles[button] + " button");
                handler.SetValue("Cmdline", wanted);
                handler.SetValue("Icon", exe + ",0");
            }

            foreach (string name in extra)
            {
                DeleteHandler(eventKey, name, kept);
                Log.Write("install-handlers: removed duplicate " + button + " handler " + name);
            }

            MakeDefault(eventKey, kept);
        }

        // ---- TWAIN driver ----

        /// <summary>Whether the TWAIN driver is installed and current.</summary>
        /// <returns>A status line for the Config tab.</returns>
        public static string TwainStatus()
        {
            string installed = Path.Combine(TwainDir, "HpScan3770.ds");
            if (!File.Exists(installed))
            {
                return "Not installed";
            }

            try
            {
                // The 2 s slack absorbs timestamp rounding of the copy.
                if (File.Exists(TwainSource) && File.GetLastWriteTimeUtc(TwainSource) > File.GetLastWriteTimeUtc(installed).AddSeconds(2))
                {
                    return "Installed (a newer build is available: install again)";
                }
            }
            catch
            {
                // Unreadable timestamps: just report it as installed.
            }

            return "Installed in " + TwainDir;
        }

        /// <summary>Runs twain\install.ps1 elevated (UAC). Returns an empty string on success, else the problem.</summary>
        /// <param name="remove">Uninstall instead of install.</param>
        /// <returns>An empty string on success, else the problem.</returns>
        public static string TwainInstall(bool remove)
        {
            string script = TwainScript;
            if (script == null)
            {
                return "twain\\install.ps1 not found next to the program.";
            }

            return Elevated("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"" + (remove ? " -Remove" : ""));
        }

        /// <summary>Runs a program hidden with the UAC prompt and waits for it.</summary>
        /// <param name="exe">The program.</param>
        /// <param name="args">Its command line arguments.</param>
        /// <returns>An empty string on success, else "Exit code N" or the error message (e.g. the UAC prompt was declined).</returns>
        public static string Elevated(string exe, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args)
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process process = Process.Start(psi))
                {
                    process.WaitForExit();
                    return process.ExitCode == 0 ? "" : "Exit code " + process.ExitCode;
                }
            }
            catch (Exception e)
            {
                return e.Message;
            }
        }

        /// <summary>
        /// The registry hive the event keys live in: HKLM, or for tests the key named by the HPSCAN_WIA_TEST_ROOT
        /// environment variable, which must be under HKCU\Software\hpscan-test (so a test can never reach the real keys).
        /// </summary>
        private static RegistryKey Root
        {
            get
            {
                string test = Environment.GetEnvironmentVariable("HPSCAN_WIA_TEST_ROOT");
                if (string.IsNullOrEmpty(test))
                {
                    return Registry.LocalMachine;
                }

                if (!test.StartsWith(TestRootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("HPSCAN_WIA_TEST_ROOT must start with " + TestRootPrefix);
                }

                return Registry.CurrentUser.CreateSubKey(test);
            }
        }

        /// <summary>Calls act(eventKey, handlerName) for this exe's handler of the button in every device/global event key of the button's GUID.</summary>
        private static void ForEachButtonHandler(string button, Action<RegistryKey, string> act)
        {
            string mine = Cmd(button);
            foreach (string keyPath in EventKeyPaths())
            {
                using (RegistryKey eventKey = Root.OpenSubKey(keyPath, true))
                {
                    if (eventKey == null)
                    {
                        continue;
                    }

                    string guid = eventKey.GetValue("GUID") as string;
                    if (guid == null || !string.Equals(guid, Events[button], StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    foreach (string handlerName in eventKey.GetSubKeyNames())
                    {
                        string cmd;
                        using (RegistryKey handler = eventKey.OpenSubKey(handlerName))
                        {
                            cmd = handler == null ? "" : handler.GetValue("Cmdline") as string ?? "";
                        }

                        if (string.Equals(cmd, mine, StringComparison.OrdinalIgnoreCase))
                        {
                            act(eventKey, handlerName);
                        }
                    }
                }
            }
        }

        /// <summary>Makes the handler the event's DefaultHandler, so Windows runs it without the "choose a program" prompt.</summary>
        private static void MakeDefault(RegistryKey eventKey, string handlerName)
        {
            eventKey.SetValue("DefaultHandler", handlerName);
            Log.Write("default handler of " + eventKey.Name + " -> " + handlerName);
        }

        /// <summary>
        /// If the event's DefaultHandler is the given handler (about to be removed), hands the default back to the
        /// "Internal" handler of that event key (the driver's own prompt), or deletes the value when there is none.
        /// </summary>
        private static void ReleaseDefault(RegistryKey eventKey, string handlerName)
        {
            string current = eventKey.GetValue("DefaultHandler") as string;
            if (!string.Equals(current, handlerName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Found by its Name, not by the GUID HP's driver happens to use.
            foreach (string other in eventKey.GetSubKeyNames())
            {
                using (RegistryKey handler = eventKey.OpenSubKey(other))
                {
                    if (handler != null && string.Equals(handler.GetValue("Name") as string, "Internal", StringComparison.OrdinalIgnoreCase))
                    {
                        eventKey.SetValue("DefaultHandler", other);
                        Log.Write("default handler of " + eventKey.Name + " -> Internal " + other);
                        return;
                    }
                }
            }

            eventKey.DeleteValue("DefaultHandler", false);
            Log.Write("default handler of " + eventKey.Name + " removed");
        }

        /// <summary>Deletes a handler subkey, first fixing the event's DefaultHandler if it pointed at it (to newDefault if given, else see <see cref="ReleaseDefault"/>).</summary>
        private static void DeleteHandler(RegistryKey eventKey, string handlerName, string newDefault = null)
        {
            if (newDefault != null && string.Equals(eventKey.GetValue("DefaultHandler") as string, handlerName, StringComparison.OrdinalIgnoreCase))
            {
                MakeDefault(eventKey, newDefault);
            }
            else
            {
                ReleaseDefault(eventKey, handlerName);
            }

            eventKey.DeleteSubKeyTree(handlerName, false);
        }

        /// <summary>The command line Windows runs for a button: this exe with --event &lt;button&gt;.</summary>
        private static string Cmd(string button)
        {
            return "\"" + Application.ExecutablePath + "\" --event " + button;
        }

        /// <summary>Finds the scanner among the WIA devices by its name; null if it is not connected.</summary>
        private static dynamic FindDevice(dynamic deviceManager)
        {
            dynamic infos = deviceManager.DeviceInfos;
            int count = (int)infos.Count;

            // WIA collections are 1-based.
            for (int i = 1; i <= count; i++)
            {
                dynamic info = infos.Item(i);
                if ((string)info.Properties.Item("Name").Value == DeviceName)
                {
                    return info;
                }
            }

            return null;
        }

        /// <summary>The program part of a command line: the quoted path, or the first word.</summary>
        private static string ExeOf(string cmd)
        {
            cmd = cmd.Trim();
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                if (end > 0)
                {
                    return cmd.Substring(1, end - 1);
                }
            }

            return cmd.Split(' ')[0];
        }

        /// <summary>
        /// Every event key that can hold button handlers: the global StillImage\Events list and each imaging device's own Events key
        /// (RegisterPersistentEvent with a device id writes there). See the class remarks for why both are needed.
        /// </summary>
        private static List<string> EventKeyPaths()
        {
            List<string> paths = new List<string>();
            using (RegistryKey global = Root.OpenSubKey(EventsKey))
            {
                if (global != null)
                {
                    foreach (string name in global.GetSubKeyNames())
                    {
                        paths.Add(EventsKey + "\\" + name);
                    }
                }
            }

            using (RegistryKey deviceClass = Root.OpenSubKey(ScannerClass))
            {
                if (deviceClass != null)
                {
                    foreach (string device in deviceClass.GetSubKeyNames())
                    {
                        string eventsPath = ScannerClass + "\\" + device + "\\Events";
                        try
                        {
                            using (RegistryKey events = Root.OpenSubKey(eventsPath))
                            {
                                if (events != null)
                                {
                                    foreach (string name in events.GetSubKeyNames())
                                    {
                                        paths.Add(eventsPath + "\\" + name);
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // E.g. "Properties" keys without read access.
                        }
                    }
                }
            }

            return paths;
        }

        /// <summary>True for a command line (or icon path) of this app (HpScan3770.exe).</summary>
        private static bool IsOurs(string cmd)
        {
            return cmd.IndexOf("HpScan3770.exe", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Calls act(handlerKey, handlerName, cmdline) for every handler of this app (HpScan3770.exe).</summary>
        /// <returns>The number of handlers visited.</returns>
        private static int EachOurs(Action<RegistryKey, string, string> act)
        {
            int count = 0;
            foreach (string keyPath in EventKeyPaths())
            {
                using (RegistryKey eventKey = Root.OpenSubKey(keyPath, true))
                {
                    if (eventKey == null)
                    {
                        continue;
                    }

                    foreach (string handlerName in eventKey.GetSubKeyNames())
                    {
                        string cmd;
                        using (RegistryKey handler = eventKey.OpenSubKey(handlerName))
                        {
                            cmd = handler == null ? "" : handler.GetValue("Cmdline") as string ?? "";
                        }

                        if (!IsOurs(cmd))
                        {
                            continue;
                        }

                        act(eventKey, handlerName, cmd);
                        count++;
                    }
                }
            }

            return count;
        }
    }
}
