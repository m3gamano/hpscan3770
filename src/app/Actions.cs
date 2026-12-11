// What a button press (or the Scan/Copy buttons of the window) does: scan, copy, open the app or run a command.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HpCommon;

namespace HpScanApp
{
    /// <summary>One running action: lets the window cancel it (hpscan --cancel-file) and read its result.</summary>
    public sealed class Runner
    {
        /// <summary>The scan job in progress, or null between jobs.</summary>
        public volatile Job Current;

        /// <summary>Set by <see cref="Cancel"/>; also honoured when the job starts after the request.</summary>
        public volatile bool Cancelled;

        /// <summary>Path of the last file the action wrote.</summary>
        public string LastFile;

        /// <summary>Asks the running job (if any) to stop, and remembers the request for a job that has not started yet.</summary>
        public void Cancel()
        {
            Cancelled = true;
            Job job = Current;
            if (job != null)
            {
                job.Cancel();
            }
        }
    }

    /// <summary>The actions a hardware button or the window's Scan/Copy buttons can run.</summary>
    public static class Actions
    {
        private const string ScanMutexName = "Local\\hpscan-scan-button";
        private const int PollIntervalMs = 100;

        // Printing works in 1/100 inch units (GDI+ page units for PrintPage).
        private const float PrintUnitsPerInch = 100f;

        // Error text of the last failed scan on this thread; read by the callers when ScanTemp/ScanToFile return null.
        [ThreadStatic]
        private static string _lastError;

        /// <summary>Runs a hardware button's action. Returns a short result message.</summary>
        /// <param name="button">scan, copy or share.</param>
        /// <param name="st">The settings to use.</param>
        /// <param name="stiDevice">The /StiDevice: argument Windows passed, or null.</param>
        /// <param name="dryRun">No scanning, printing, typing or opening, only the log.</param>
        /// <param name="r">Lets the caller cancel and read the result; may be null.</param>
        /// <param name="progress">Called with a percentage and a status text; may be null.</param>
        /// <returns>A message for the status line.</returns>
        public static string RunButton(string button, Settings st, string stiDevice, bool dryRun, Runner r, Action<int, string> progress)
        {
            if (progress == null)
            {
                progress = delegate { };
            }

            if (r == null)
            {
                r = new Runner();
            }

            BtnCfg cfg = st.Button(button);
            if (cfg.Action == "none")
            {
                Log.Write(button + ": no action set");
                return "No action set.";
            }

            // One action at a time: a second press while one runs is ignored.
            using (Mutex mutex = new Mutex(false, ScanMutexName))
            {
                bool acquired = false;
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    // The previous owner died; the mutex is ours now.
                    acquired = true;
                }

                if (!acquired)
                {
                    Log.Write(button + ": busy, press ignored");
                    return "Busy: another scan is running.";
                }

                try
                {
                    try
                    {
                        switch (cfg.Action)
                        {
                            case "scan":
                                return DoScan(button, st.Scan, dryRun, r, progress);
                            case "copy":
                                return DoCopy(button, st, dryRun, r, progress);
                            case "open":
                                return OpenApp(button, dryRun);
                            case "command":
                                return Command(button, st, cfg, stiDevice, dryRun, r, progress);
                        }

                        return "Unknown action " + cfg.Action;
                    }
                    catch (Exception e)
                    {
                        Log.Write(button + ": ERROR " + e);
                        return "Error: " + e.Message;
                    }
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        /// <summary>The Scan tab's Scan button: same as a hardware press, but with the settings of the window.</summary>
        /// <param name="st">The window's settings.</param>
        /// <param name="r">Lets the window cancel and read the result.</param>
        /// <param name="progress">Called with a percentage and a status text.</param>
        /// <returns>A message for the status line.</returns>
        public static string RunScan(Settings st, Runner r, Action<int, string> progress)
        {
            return RunButton("scan", Direct(st, "scan"), null, false, r, progress);
        }

        /// <summary>The Scan tab's Copy button: same as a hardware press, but with the settings of the window.</summary>
        /// <param name="st">The window's settings.</param>
        /// <param name="r">Lets the window cancel and read the result.</param>
        /// <param name="progress">Called with a percentage and a status text.</param>
        /// <returns>A message for the status line.</returns>
        public static string RunCopy(Settings st, Runner r, Action<int, string> progress)
        {
            return RunButton("copy", Direct(st, "copy"), null, false, r, progress);
        }

        /// <summary>Converts a 16-bit scan TIFF into the target file (8-bit output).</summary>
        /// <param name="tif">The source TIFF.</param>
        /// <param name="target">The file to write.</param>
        /// <param name="format">tif, png, jpg or pdf.</param>
        public static void Convert(string tif, string target, string format)
        {
            Output.Write(tif, target, format, 8);
        }

        /// <summary>Opens the app, or raises it if it is already open (a second instance raises the running window and exits).</summary>
        private static string OpenApp(string button, bool dryRun)
        {
            Log.Write(button + ": open app" + (dryRun ? " (dry run)" : ""));
            if (dryRun)
            {
                return "Dry run: open the app.";
            }

            ProcessStartInfo info = new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = false };
            Process.Start(info);
            return "App opened.";
        }

        /// <summary>Settings whose buttons all run the given action, so the window's buttons reuse the hardware path.</summary>
        private static Settings Direct(Settings st, string action)
        {
            Settings direct = new Settings { Scan = st.Scan, Copy = st.Copy };
            direct.ButtonScan = new BtnCfg { Action = action };
            direct.ButtonCopy = new BtnCfg { Action = action };
            return direct;
        }

        // ---- scanning ----

        /// <summary>Builds the output path from the folder and the file name pattern; appends _2, _3... so nothing is overwritten.</summary>
        private static string BuildPath(string button, ScanCfg c)
        {
            string folder = string.IsNullOrEmpty(c.Folder) ? Settings.DefaultFolder : Environment.ExpandEnvironmentVariables(c.Folder);
            string name = (c.Pattern ?? "Scan_{date}")
                .Replace("{date}", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"))
                .Replace("{button}", button);
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }

            string ext = "." + c.Format;
            string path = Path.Combine(folder, name + ext);
            for (int n = 2; File.Exists(path); n++)
            {
                path = Path.Combine(folder, name + "_" + n + ext);
            }

            return path;
        }

        /// <summary>Runs hpscan.exe (through the shared job runner) into a temporary 16-bit TIFF. Returns its path, or null (see r / log).</summary>
        private static string ScanTemp(string button, ScanCfg c, Runner r, Action<int, string> progress)
        {
            string tif = Path.Combine(Path.GetTempPath(), "hpscan_" + Guid.NewGuid().ToString("N") + ".tif");
            ScanSpec spec = new ScanSpec { XDpi = c.XDpi, YDpi = c.YDpi, Bits = 16, Gray = c.Mode == "gray", X = c.X, Y = c.Y, W = c.W, H = c.H };
            Job job = Job.Start(spec, tif);
            r.Current = job;

            // The window may have asked to cancel before the job existed.
            if (r.Cancelled)
            {
                job.Cancel();
            }

            while (!job.Finished)
            {
                progress(job.Pct, job.Status);
                Thread.Sleep(PollIntervalMs);
            }

            r.Current = null;
            Log.Write(button + ": hpscan " + (job.Ok ? "saved" : job.Cancelled ? "cancelled" : "FAILED: " + job.Error));
            if (!job.Ok)
            {
                job.Cleanup();
                _lastError = job.Cancelled ? "Cancelled." : (job.Error.Length > 0 ? job.Error : "Scan failed.");
                return null;
            }

            try
            {
                if (File.Exists(tif + ".cancel"))
                {
                    File.Delete(tif + ".cancel");
                }
            }
            catch
            {
                // Best effort: a stale marker file in the temp folder is harmless.
            }

            return tif;
        }

        /// <summary>Scans and writes the final file in the chosen format. Returns the path or null.</summary>
        private static string ScanToFile(string button, ScanCfg c, Runner r, Action<int, string> progress)
        {
            string target = BuildPath(button, c);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string tif = ScanTemp(button, c, r, progress);
            if (tif == null)
            {
                return null;
            }

            try
            {
                progress(100, "Writing " + c.Format.ToUpperInvariant() + "...");
                Output.Write(tif, target, c.Format, c.Bits);
                Log.Write(button + ": wrote " + target);
                return target;
            }
            finally
            {
                DeleteQuietly(tif);
            }
        }

        /// <summary>Shows the file in Explorer and/or opens it, as the settings ask.</summary>
        private static void Finish(ScanCfg c, string file, bool dryRun)
        {
            if (dryRun)
            {
                return;
            }

            if (c.ShowInExplorer)
            {
                Process.Start("explorer.exe", "/select,\"" + file + "\"");
            }

            if (c.OpenFile)
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            }
        }

        private static string DoScan(string button, ScanCfg c, bool dryRun, Runner r, Action<int, string> progress)
        {
            if (dryRun)
            {
                string planned = BuildPath(button, c);
                Log.Write(button + ": dry run, would scan " + c.XDpi + "x" + c.YDpi + " dpi " + c.Mode + " " + c.Bits
                    + " bit, area " + c.X + "," + c.Y + " " + c.W + "x" + c.H + " mm to " + planned);
                return "Dry run: would scan to " + planned;
            }

            string file = ScanToFile(button, c, r, progress);
            if (file == null)
            {
                return _lastError ?? "Scan failed (see the log).";
            }

            r.LastFile = file;
            Finish(c, file, dryRun);
            return "Saved " + file;
        }

        private static string DoCopy(string button, Settings st, bool dryRun, Runner r, Action<int, string> progress)
        {
            CopyCfg copy = st.Copy;
            string printer = copy.Printer == "" ? "default printer" : copy.Printer;
            if (dryRun)
            {
                Log.Write(button + ": dry run, would scan " + st.Scan.XDpi + " dpi and print on '" + printer + "' x" + copy.Copies);
                return "Dry run: would scan and print on " + printer;
            }

            string tif = ScanTemp(button, st.Scan, r, progress);
            if (tif == null)
            {
                return _lastError ?? "Scan failed (see the log).";
            }

            string png = Path.Combine(Path.GetTempPath(), "hpscan_print_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                progress(100, "Printing...");
                Output.Write(tif, png, "png", 8);
                Print(button, copy, png);
                return "Printed on " + printer + (copy.Copies > 1 ? " x" + copy.Copies : "");
            }
            finally
            {
                DeleteQuietly(tif);
                DeleteQuietly(png);
            }
        }

        /// <summary>Runs the button's program, optionally after a scan; {file} and {device} in the arguments are substituted.</summary>
        private static string Command(string button, Settings st, BtnCfg cfg, string stiDevice, bool dryRun, Runner r, Action<int, string> progress)
        {
            if (string.IsNullOrEmpty(cfg.Program))
            {
                return "No program set.";
            }

            string file = "";
            if (cfg.ScanFirst)
            {
                if (dryRun)
                {
                    file = BuildPath(button, st.Scan);
                }
                else
                {
                    file = ScanToFile(button, st.Scan, r, progress);
                    if (file == null)
                    {
                        return _lastError ?? "Scan failed (see the log).";
                    }

                    r.LastFile = file;
                }
            }

            string device = string.IsNullOrEmpty(stiDevice) ? Settings.DefaultDevice : stiDevice;
            string args = (cfg.Args ?? "").Replace("{file}", file).Replace("{device}", device);
            string program = Environment.ExpandEnvironmentVariables(cfg.Program);
            Log.Write(button + ": run " + program + " " + args);
            if (dryRun)
            {
                return "Dry run: " + program + " " + args;
            }

            ProcessStartInfo psi = new ProcessStartInfo(program, args);

            // A hidden console program (powershell -WindowStyle Hidden ...) is started without a window at all, so no console flashes.
            string exe = Path.GetFileNameWithoutExtension(program).ToLowerInvariant();
            bool hidden = (exe == "powershell" || exe == "pwsh" || exe == "cmd")
                && args.IndexOf("hidden", StringComparison.OrdinalIgnoreCase) >= 0;
            if (hidden)
            {
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
            }
            else
            {
                psi.UseShellExecute = true;
            }

            Process.Start(psi);
            return "Started " + cfg.Program;
        }

        // ---- printing ----

        /// <summary>Prints a TIFF, PNG or JPEG file; a TIFF is converted to PNG first because GDI+ prints it poorly.</summary>
        private static void Print(string button, CopyCfg c, string file)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "hpscan_print_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                string source = file;
                bool printable = file.EndsWith(".png", true, CultureInfo.InvariantCulture)
                    || file.EndsWith(".jpg", true, CultureInfo.InvariantCulture);
                if (!printable)
                {
                    if (!file.EndsWith(".tif", true, CultureInfo.InvariantCulture))
                    {
                        throw new InvalidOperationException("Printing needs TIFF, PNG or JPEG output.");
                    }

                    Convert(file, tmp, "png");
                    source = tmp;
                }

                using (Image img = Image.FromFile(source))
                using (PrintDocument doc = new PrintDocument())
                {
                    if (!string.IsNullOrEmpty(c.Printer))
                    {
                        doc.PrinterSettings.PrinterName = c.Printer;
                    }

                    doc.PrinterSettings.Copies = (short)Math.Max(1, c.Copies);
                    doc.DocumentName = Path.GetFileName(file);
                    doc.PrintPage += delegate(object sender, PrintPageEventArgs e)
                    {
                        RectangleF area = e.MarginBounds;

                        // Size of the image at its own resolution, in 1/100 inch.
                        float imageWidth = img.Width * PrintUnitsPerInch / img.HorizontalResolution;
                        float imageHeight = img.Height * PrintUnitsPerInch / img.VerticalResolution;
                        float fit = Math.Min(area.Width / imageWidth, area.Height / imageHeight);

                        // Without "fit to page" a small image stays at its natural size (never scaled up).
                        float scale = c.FitToPage ? fit : Math.Min(1f, fit);
                        e.Graphics.DrawImage(img, area.Left, area.Top, imageWidth * scale, imageHeight * scale);
                        e.HasMorePages = false;
                    };
                    doc.Print();
                }

                Log.Write(button + ": printed " + file);
            }
            finally
            {
                DeleteQuietly(tmp);
            }
        }

        /// <summary>Deletes a temporary file, ignoring any failure.</summary>
        private static void DeleteQuietly(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch
            {
                // Temp files are best effort.
            }
        }
    }
}
