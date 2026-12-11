// Per-session names, the "open when the scanner is connected" autostart and watcher, and raising the running app's window.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HpScanApp
{
    /// <summary>Names of the per-session objects. HPSCAN_INSTANCE adds a suffix (tests, so they never touch the real app/watcher).</summary>
    internal static class Names
    {
        /// <summary>The window title of the main window (also used to find it from another instance).</summary>
        public const string WindowTitle = "HP Scanjet 3770";

        /// <summary>Single-instance mutex of the app window.</summary>
        public static string AppMutex
        {
            get { return @"Local\hpscan-app" + Sfx; }
        }

        /// <summary>Single-instance mutex of the watcher.</summary>
        public static string WatchMutex
        {
            get { return @"Local\hpscan-watcher" + Sfx; }
        }

        /// <summary>Event that asks the watcher to exit.</summary>
        public static string StopEvent
        {
            get { return @"Local\hpscan-watcher-stop" + Sfx; }
        }

        /// <summary>The HPSCAN_INSTANCE suffix, or "".</summary>
        internal static string Sfx
        {
            get { return Environment.GetEnvironmentVariable("HPSCAN_INSTANCE") ?? ""; }
        }
    }

    /// <summary>The per-user "open when the scanner is connected" setting: the Run value and the watcher process.</summary>
    public static class Autostart
    {
        private const int StopPollIntervalMs = 100;

        /// <summary>The Run value name; HPSCAN_INSTANCE keeps test runs off the real value.</summary>
        public static string ValueName
        {
            get { return "HpScan3770 watcher" + Names.Sfx; }
        }

        /// <summary>The command the Run value holds.</summary>
        public static string Command
        {
            get { return "\"" + Application.ExecutablePath + "\" --watch"; }
        }

        /// <summary>HPSCAN_RUN_KEY replaces the Run key path under HKCU (tests).</summary>
        private static string KeyPath
        {
            get
            {
                string overrideKey = Environment.GetEnvironmentVariable("HPSCAN_RUN_KEY");
                return string.IsNullOrEmpty(overrideKey) ? @"Software\Microsoft\Windows\CurrentVersion\Run" : overrideKey;
            }
        }

        /// <summary>True when a watcher of this session is running (its mutex exists).</summary>
        public static bool WatcherRunning()
        {
            Mutex mutex;
            if (!Mutex.TryOpenExisting(Names.WatchMutex, out mutex))
            {
                return false;
            }

            mutex.Close();
            return true;
        }

        /// <summary>Run value present iff enabled (HKCU, no admin); starts or stops the watcher accordingly.</summary>
        /// <param name="enabled">The open-on-connect setting.</param>
        public static void Sync(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (enabled)
                    {
                        // Rewrite only when it differs, so an unchanged value is not touched on every start.
                        if (!string.Equals(key.GetValue(ValueName) as string, Command, StringComparison.Ordinal))
                        {
                            key.SetValue(ValueName, Command);
                        }
                    }
                    else if (key.GetValue(ValueName) != null)
                    {
                        key.DeleteValue(ValueName, false);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Write("autostart: " + e.Message);
            }

            if (enabled)
            {
                if (!WatcherRunning())
                {
                    StartWatcher();
                }
            }
            else
            {
                StopWatcher(0);
            }
        }

        /// <summary>Removes the Run value and stops the watcher (uninstall), waiting up to 5 s for it to exit.</summary>
        public static void Cleanup()
        {
            Sync(false);
            StopWatcher(5000);
        }

        /// <summary>Signals a running watcher to exit; waits up to waitMs for it to be gone.</summary>
        /// <param name="waitMs">How long to wait, in milliseconds; 0 = do not wait.</param>
        public static void StopWatcher(int waitMs)
        {
            EventWaitHandle stop;
            if (EventWaitHandle.TryOpenExisting(Names.StopEvent, out stop))
            {
                try
                {
                    stop.Set();
                }
                finally
                {
                    stop.Close();
                }
            }

            for (int waited = 0; waited < waitMs && WatcherRunning(); waited += StopPollIntervalMs)
            {
                Thread.Sleep(StopPollIntervalMs);
            }
        }

        private static void StartWatcher()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--watch") { UseShellExecute = false });
            }
            catch (Exception e)
            {
                Log.Write("cannot start the watcher: " + e.Message);
            }
        }
    }

    /// <summary>--watch: a hidden message-only window that opens the app when the scanner's USB device arrives.</summary>
    public sealed class Watcher : NativeWindow
    {
        /// <summary>USB vendor and product id of the scanner, as it appears in the device interface path.</summary>
        public const string VidPid = "VID_03F0&PID_2505";

        // Window messages and WM_DEVICECHANGE codes (winuser.h, dbt.h).
        private const int WM_CLOSE = 0x0010;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVTYP_DEVICEINTERFACE = 5;

        // RegisterDeviceNotification: the recipient is a window handle (not a service).
        private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0;

        // Parent handle that makes CreateHandle create a message-only window.
        private const int HWND_MESSAGE = -3;

        // DEV_BROADCAST_DEVICEINTERFACE layout: DWORD dbcc_size @0, DWORD dbcc_devicetype @4, DWORD reserved @8,
        // GUID dbcc_classguid @12, TCHAR dbcc_name[] @28 (the structure is 32 bytes as we build it).
        private const int DevBroadcastSize = 32;
        private const int DevTypeOffset = 4;
        private const int ClassGuidOffset = 12;
        private const int NameOffset = 28;

        // Several interface arrivals come for one plug-in; open the app only once in this window.
        private const int ReopenGuardSeconds = 5;

        // GUID_DEVINTERFACE_USB_DEVICE: every USB device; the scanner is picked out by VidPid in the name.
        private static readonly Guid UsbDevice = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");

        private DateTime _lastOpen = DateTime.MinValue;

        /// <summary>True when a device interface path belongs to the scanner.</summary>
        /// <param name="deviceName">The device interface path from the notification, or null.</param>
        public static bool IsScanner(string deviceName)
        {
            return deviceName != null && deviceName.IndexOf(VidPid, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Re-reads the settings; opens (or raises) the app if the device is the scanner and the setting is on.</summary>
        /// <param name="deviceName">The device interface path.</param>
        /// <returns>0 = opened, 1 = other device, 4 = setting off.</returns>
        public static int OnArrival(string deviceName)
        {
            if (!IsScanner(deviceName))
            {
                return 1;
            }

            if (!Settings.Load().OpenOnConnect)
            {
                Log.Write("scanner connected, open-on-connect is off");
                return 4;
            }

            Log.Write("scanner connected, opening the app");
            try
            {
                // A second instance raises the running window and exits.
                Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = false });
            }
            catch (Exception e)
            {
                Log.Write("cannot open the app: " + e.Message);
            }

            return 0;
        }

        /// <summary>Runs the watcher until it is asked to stop (<see cref="Names.StopEvent"/>).</summary>
        /// <returns>The process exit code (always 0).</returns>
        public static int Run()
        {
            bool created;
            using (Mutex mutex = new Mutex(false, Names.WatchMutex, out created))
            {
                // One watcher per session.
                if (!mutex.WaitOne(0))
                {
                    return 0;
                }

                try
                {
                    if (!Settings.Load().OpenOnConnect)
                    {
                        return 0;
                    }

                    using (EventWaitHandle stop = new EventWaitHandle(false, EventResetMode.ManualReset, Names.StopEvent))
                    {
                        stop.Reset();
                        RunMessageLoop(stop);
                    }
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }

            return 0;
        }

        /// <summary>Creates the message-only window, registers for USB arrivals and pumps messages until the stop event is set.</summary>
        private static void RunMessageLoop(EventWaitHandle stop)
        {
            Watcher watcher = new Watcher();
            watcher.CreateHandle(new CreateParams { Parent = new IntPtr(HWND_MESSAGE) });

            // Build the DEV_BROADCAST_DEVICEINTERFACE filter by hand: size, device type, the USB device interface class GUID.
            IntPtr filter = Marshal.AllocHGlobal(DevBroadcastSize);
            for (int i = 0; i < DevBroadcastSize; i++)
            {
                Marshal.WriteByte(filter, i, 0);
            }

            Marshal.WriteInt32(filter, 0, DevBroadcastSize);
            Marshal.WriteInt32(filter, DevTypeOffset, DBT_DEVTYP_DEVICEINTERFACE);
            Marshal.Copy(UsbDevice.ToByteArray(), 0, IntPtr.Add(filter, ClassGuidOffset), 16);
            IntPtr notification = NativeMethods.RegisterDeviceNotification(watcher.Handle, filter, DEVICE_NOTIFY_WINDOW_HANDLE);
            Log.Write("watcher started" + (notification == IntPtr.Zero ? " (device notification failed)" : ""));

            // The stop event fires on a thread-pool thread: post WM_CLOSE to the window so the message loop ends on its own thread.
            IntPtr hwnd = watcher.Handle;
            RegisteredWaitHandle registered = ThreadPool.RegisterWaitForSingleObject(
                stop,
                delegate(object state, bool timedOut)
                {
                    NativeMethods.PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                },
                null,
                Timeout.Infinite,
                true);
            Application.Run();
            registered.Unregister(null);
            if (notification != IntPtr.Zero)
            {
                NativeMethods.UnregisterDeviceNotification(notification);
            }

            watcher.DestroyHandle();
            Marshal.FreeHGlobal(filter);
            Log.Write("watcher stopped");
        }

        /// <summary>Handles WM_CLOSE (ends the loop) and WM_DEVICECHANGE arrivals of the scanner.</summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLOSE)
            {
                Application.ExitThread();
                return;
            }

            // LParam points to a DEV_BROADCAST_HDR; only device-interface arrivals carry a device path.
            if (m.Msg == WM_DEVICECHANGE
                && m.WParam.ToInt64() == DBT_DEVICEARRIVAL
                && m.LParam != IntPtr.Zero
                && Marshal.ReadInt32(m.LParam, DevTypeOffset) == DBT_DEVTYP_DEVICEINTERFACE)
            {
                string name = Marshal.PtrToStringUni(IntPtr.Add(m.LParam, NameOffset));
                if (IsScanner(name) && (DateTime.UtcNow - _lastOpen).TotalSeconds > ReopenGuardSeconds)
                {
                    _lastOpen = DateTime.UtcNow;
                    OnArrival(name);
                }
            }

            base.WndProc(ref m);
        }

        private static class NativeMethods
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            internal static extern IntPtr RegisterDeviceNotification(IntPtr recipient, IntPtr filter, int flags);

            [DllImport("user32.dll")]
            internal static extern bool UnregisterDeviceNotification(IntPtr handle);

            [DllImport("user32.dll")]
            internal static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        }
    }

    /// <summary>Brings the running app's window to the front.</summary>
    internal static class Raise
    {
        // ShowWindow: restore a minimized window.
        private const int SW_RESTORE = 9;

        // SetWindowPos insert-after handles.
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        // SetWindowPos flags: SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE.
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        /// <summary>Brings the running app's window to the front (the topmost toggle works even when Windows refuses to hand over focus).</summary>
        public static void ExistingApp()
        {
            IntPtr hwnd = NativeMethods.FindWindow(null, Names.WindowTitle);
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (NativeMethods.IsIconic(hwnd))
            {
                NativeMethods.ShowWindow(hwnd, SW_RESTORE);
            }

            const uint flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE;
            NativeMethods.SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, flags);
            NativeMethods.SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
            NativeMethods.SetForegroundWindow(hwnd);
        }

        private static class NativeMethods
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            internal static extern IntPtr FindWindow(string className, string title);

            [DllImport("user32.dll")]
            internal static extern bool ShowWindow(IntPtr hwnd, int command);

            [DllImport("user32.dll")]
            internal static extern bool IsIconic(IntPtr hwnd);

            [DllImport("user32.dll")]
            internal static extern bool SetForegroundWindow(IntPtr hwnd);

            [DllImport("user32.dll")]
            internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        }
    }
}
