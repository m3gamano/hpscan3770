// Entry point of HpScan3770.exe: command-line modes (button events, registration, watcher, tests) or the main window.
using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using HpCommon;

namespace HpScanApp
{
    /// <summary>Process entry point and command-line dispatch.</summary>
    internal static class Program
    {
        /// <summary>
        /// Runs the command-line mode named by <paramref name="args"/>, or opens the main window when there is none.
        /// </summary>
        /// <param name="args">The command-line arguments.</param>
        /// <returns>The process exit code.</returns>
        [STAThread]
        private static int Main(string[] args)
        {
            Env.HomeDir = System.IO.Path.GetDirectoryName(Application.ExecutablePath);
            Env.LogSink = Log.Write;

            // Windows appends /StiDevice:<id> /StiEvent:<id> to the registered command line.
            string stiDevice = args.FirstOrDefault(a => a.StartsWith("/StiDevice:", StringComparison.OrdinalIgnoreCase));
            bool dryRun = args.Contains("--dry-run");

            // --event <button>: a hardware button was pressed (called by WIA with the /Sti arguments).
            int eventIndex = Array.IndexOf(args, "--event");
            if (eventIndex >= 0 && eventIndex + 1 < args.Length)
            {
                return RunEvent(args, args[eventIndex + 1].ToLowerInvariant(), stiDevice, dryRun);
            }

            // --convert in.tif out.ext (png|jpg|pdf), for testing.
            int convertIndex = Array.IndexOf(args, "--convert");
            if (convertIndex >= 0 && convertIndex + 2 < args.Length)
            {
                string target = args[convertIndex + 2];
                string format = System.IO.Path.GetExtension(target).TrimStart('.').ToLowerInvariant();
                Actions.Convert(args[convertIndex + 1], target, format);
                return 0;
            }

            if (args.Contains("--register"))
            {
                return Wia.Apply(Settings.Load(), false);
            }

            if (args.Contains("--unregister"))
            {
                return Wia.Apply(Settings.Load(), true);
            }

            if (args.Contains("--unregister-all"))
            {
                return Wia.UnregisterAll();
            }

            if (args.Contains("--install-handlers"))
            {
                return Wia.InstallHandlers();
            }

            if (args.Contains("--watch"))
            {
                return Watcher.Run();
            }

            if (args.Contains("--stop-watcher"))
            {
                Autostart.StopWatcher(5000);
                return 0;
            }

            if (args.Contains("--cleanup"))
            {
                Autostart.Cleanup();
                return 0;
            }

            if (args.Contains("--sync"))
            {
                Autostart.Sync(Settings.Load().OpenOnConnect);
                return 0;
            }

            // Test: act as if a USB device with this name arrived (default: the scanner).
            int simulateIndex = Array.IndexOf(args, "--simulate-arrival");
            if (simulateIndex >= 0)
            {
                string deviceName = simulateIndex + 1 < args.Length
                    ? args[simulateIndex + 1]
                    : @"\\?\USB#" + Watcher.VidPid + @"#5&1234&0&1#{a5dcbf10-6530-11d2-901f-00c04fb951ed}";
                return Watcher.OnArrival(deviceName);
            }

            // One window only: a second start raises the running one.
            bool isFirst;
            Mutex single = new Mutex(true, Names.AppMutex, out isFirst);
            if (!isFirst)
            {
                Raise.ExistingApp();
                return 0;
            }

            Autostart.Sync(Settings.Load().OpenOnConnect);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            GC.KeepAlive(single);
            return 0;
        }

        /// <summary>Handles <c>--event &lt;button&gt;</c>: runs the button's configured action and logs the outcome.</summary>
        /// <param name="args">The command-line arguments (only logged here).</param>
        /// <param name="button">The lower-cased button name.</param>
        /// <param name="stiDevice">The /StiDevice argument WIA passed, or null.</param>
        /// <param name="dryRun">True to log what would happen without scanning.</param>
        /// <returns>0, or 2 when the button name is unknown.</returns>
        private static int RunEvent(string[] args, string button, string stiDevice, bool dryRun)
        {
            if (!Settings.Buttons.Contains(button))
            {
                Log.Write("unknown button " + button);
                return 2;
            }

            Log.Write("event " + button + (dryRun ? " (dry run)" : "") + " " + string.Join(" ", args.Where(a => a.StartsWith("/Sti"))));
            string result = Actions.RunButton(button, Settings.Load(), stiDevice, dryRun, null, null);
            Log.Write(button + ": " + result);
            return 0;
        }
    }
}
