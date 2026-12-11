// Shared host hooks, the list of verified resolutions and the hpscan.exe job runner used by the TWAIN source and the app.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace HpCommon
{
    /// <summary>Host hooks shared by the TWAIN source and the app: where hpscan.exe lives and where to log.</summary>
    public static class Env
    {
        /// <summary>Folder of the host binary; hpscan.exe is looked for here and in two parent layouts.</summary>
        public static string HomeDir = ".";

        /// <summary>Receives log lines; null means logging is off.</summary>
        public static Action<string> LogSink;

        /// <summary>Sends a line to <see cref="LogSink"/> if one is set.</summary>
        public static void Log(string m)
        {
            // Copy first: the sink may be cleared on another thread between the check and the call.
            var sink = LogSink;
            if (sink != null)
            {
                sink(m);
            }
        }

        /// <summary>
        /// %LOCALAPPDATA%\hpscan (HPSCAN_DATA_DIR overrides it, used by the tests).
        /// </summary>
        public static string DataDir
        {
            get
            {
                string dir = Environment.GetEnvironmentVariable("HPSCAN_DATA_DIR");
                if (string.IsNullOrEmpty(dir))
                {
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "hpscan");
                }

                return dir;
            }
        }
    }

    /// <summary>The only resolutions verified on the HP Scanjet 3770 (150 dpi crashed HP's engine): X x Y pairs.</summary>
    public static class Dpi
    {
        /// <summary>Allowed horizontal resolutions.</summary>
        public static readonly int[] XList = { 100, 200, 300, 600, 1200 };

        /// <summary>Allowed vertical resolutions.</summary>
        public static readonly int[] YList = { 100, 200, 300, 600, 1200, 2400 };

        /// <summary>The offered (X, Y) pairs; the last one is the only non-square pair.</summary>
        public static readonly int[][] Pairs =
        {
            new[] { 100, 100 },
            new[] { 200, 200 },
            new[] { 300, 300 },
            new[] { 600, 600 },
            new[] { 1200, 1200 },
            new[] { 1200, 2400 }
        };

        /// <summary>Display text for each entry of <see cref="Pairs"/>.</summary>
        public static readonly string[] Labels = { "100", "200", "300", "600", "1200", "1200 x 2400" };

        // Index of 300 x 300, the fallback pair.
        private const int DefaultIndex = 2;

        /// <summary>Nearest value of one axis; ties go up.</summary>
        public static int SnapAxis(double v, int[] list)
        {
            int best = list[0];
            foreach (int candidate in list)
            {
                if (Math.Abs(candidate - v) <= Math.Abs(best - v))
                {
                    best = candidate;
                }
            }

            return best;
        }

        /// <summary>Index into <see cref="Pairs"/>: 1200 x 2400 only if X snaps to 1200 and Y > 1200, else nearest by X with Y = X.</summary>
        public static int SnapIndex(double x, double y)
        {
            int snappedX = SnapAxis(x, XList);
            if (snappedX == 1200 && y > 1200)
            {
                return Pairs.Length - 1;
            }

            for (int i = 0; i < Pairs.Length - 1; i++)
            {
                if (Pairs[i][0] == snappedX)
                {
                    return i;
                }
            }

            return DefaultIndex;
        }

        /// <summary>The (X, Y) pair nearest to the requested resolution.</summary>
        public static int[] Snap(double x, double y)
        {
            return Pairs[SnapIndex(x, y)];
        }
    }

    /// <summary>What to scan: the arguments of one hpscan.exe run. Area in mm.</summary>
    public sealed class ScanSpec
    {
        /// <summary>Horizontal resolution in dpi.</summary>
        public int XDpi = 300;

        /// <summary>Vertical resolution in dpi.</summary>
        public int YDpi = 300;

        /// <summary>Bits per sample: 8 or 16.</summary>
        public int Bits = 16;

        /// <summary>True for a gray scan, false for colour.</summary>
        public bool Gray;

        /// <summary>Left edge of the area in mm.</summary>
        public double X;

        /// <summary>Top edge of the area in mm.</summary>
        public double Y;

        /// <summary>Width in mm (default: the whole glass).</summary>
        public double W = 215.9;

        /// <summary>Height in mm (default: the whole glass).</summary>
        public double H = 297.2;
    }

    /// <summary>One hpscan.exe run: started with <see cref="Start"/>, polled through its state fields, cancelled with <see cref="Cancel"/>.</summary>
    public sealed class Job
    {
        // How long a cancelled hpscan.exe may take to stop the scan and unlock the scanner before it is killed.
        private const int CancelKillTimeoutMs = 30000;

        /// <summary>The hpscan.exe process (null if it could not be started).</summary>
        public Process P;

        /// <summary>Path of the TIFF being written.</summary>
        public string Tmp;

        /// <summary>Scan progress in percent, -1 until known.</summary>
        public volatile int Pct = -1;

        /// <summary>Human-readable state for the UI.</summary>
        public volatile string Status = "Starting...";

        /// <summary>Set once hpscan.exe has exited (or could not start) and the output is fully read.</summary>
        public volatile bool Finished;

        /// <summary>True when the scan completed and the TIFF was saved.</summary>
        public volatile bool Ok;

        /// <summary>True once <see cref="Cancel"/> was called.</summary>
        public volatile bool Cancelled;

        /// <summary>Error text; empty when there was none.</summary>
        public string Error = "";

        /// <summary>Locates hpscan.exe: HPSCAN_EXE, then next to the host binary or in the usual parent folders. Null if not found.</summary>
        public static string FindExe()
        {
            string env = Environment.GetEnvironmentVariable("HPSCAN_EXE");
            if (!string.IsNullOrEmpty(env) && File.Exists(env))
            {
                return env;
            }

            string dir = Env.HomeDir;
            string[] candidates =
            {
                Path.Combine(dir, "hpscan.exe"),
                Path.Combine(dir, @"..\hpscan.exe"),
                Path.Combine(dir, @"..\..\bin\hpscan.exe")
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

        /// <summary>Starts a scan in the background. Failures to start are reported through Error/Finished, not thrown.</summary>
        /// <param name="s">What to scan.</param>
        /// <param name="tmp">Output TIFF path; a unique temp path if null.</param>
        public static Job Start(ScanSpec s, string tmp = null)
        {
            var job = new Job();
            string exe = FindExe();
            if (exe == null)
            {
                job.Error = "hpscan.exe not found next to the data source.";
                job.Finished = true;
                return job;
            }

            job.Tmp = tmp ?? Path.Combine(Path.GetTempPath(), "hpscan3770-" + Process.GetCurrentProcess().Id + "-" + Environment.TickCount + ".tif");
            var culture = CultureInfo.InvariantCulture;

            // Invariant culture: hpscan parses the millimetres with the invariant culture too.
            string args = "\"" + job.Tmp + "\" --xdpi " + s.XDpi + " --ydpi " + s.YDpi + " --bits " + s.Bits + " --mode " + (s.Gray ? "gray" : "color")
                + " --x " + s.X.ToString("F2", culture) + " --y " + s.Y.ToString("F2", culture)
                + " --w " + s.W.ToString("F2", culture) + " --h " + s.H.ToString("F2", culture)
                + " --cancel-file \"" + job.Tmp + ".cancel\"";
            Env.Log("run " + exe + " " + args);
            var startInfo = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            try
            {
                job.P = Process.Start(startInfo);
            }
            catch (Exception x)
            {
                job.Error = x.Message;
                job.Finished = true;
                return job;
            }

            var pumpThread = new Thread(job.Pump);
            pumpThread.IsBackground = true;
            pumpThread.Start();

            // Stderr is redirected only so it cannot block the child; its content is not used.
            job.P.ErrorDataReceived += (sender, e) => { };
            job.P.BeginErrorReadLine();
            return job;
        }

        /// <summary>Reads hpscan's stdout line by line, updating Pct/Status/Error until the process exits.</summary>
        private void Pump()
        {
            bool saved = false;
            try
            {
                string line;
                while ((line = P.StandardOutput.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    int percentSign = line.IndexOf('%');
                    int percent;
                    if (percentSign > 0 && int.TryParse(line.Substring(0, percentSign), out percent))
                    {
                        Pct = percent;
                        Status = "Scanning... " + percent + "%";
                    }
                    else if (line.StartsWith("Saved:"))
                    {
                        saved = true;
                    }
                    else if (line.StartsWith("ERROR"))
                    {
                        Error = line;
                    }
                    else if (line.StartsWith("Lamp"))
                    {
                        Status = "Warming up the lamp...";
                    }
                    else if (line.StartsWith("Calibrating"))
                    {
                        Status = "Calibrating...";
                    }

                    Env.Log("hpscan: " + line);
                }

                P.WaitForExit();
                Ok = !Cancelled && saved && P.ExitCode == 0 && File.Exists(Tmp);
                if (!Ok && Error.Length == 0 && !Cancelled)
                {
                    Error = "hpscan.exe failed (exit code " + P.ExitCode + ").";
                }
            }
            catch (Exception x)
            {
                Error = x.Message;
            }

            Finished = true;
        }

        /// <summary>Asks hpscan to stop cleanly (it stops the scan and unlocks the scanner); kills it only if it hangs.</summary>
        public void Cancel()
        {
            Cancelled = true;
            try
            {
                // hpscan polls for this file (--cancel-file).
                File.WriteAllText(Tmp + ".cancel", "");
            }
            catch
            {
            }

            var killer = new Thread(() =>
            {
                try
                {
                    if (P != null && !P.WaitForExit(CancelKillTimeoutMs))
                    {
                        P.Kill();
                    }
                }
                catch
                {
                }
            });
            killer.IsBackground = true;
            killer.Start();
        }

        /// <summary>Deletes the temporary TIFF and the cancel marker; errors are ignored.</summary>
        public void Cleanup()
        {
            try
            {
                if (Tmp != null)
                {
                    if (File.Exists(Tmp))
                    {
                        File.Delete(Tmp);
                    }

                    if (File.Exists(Tmp + ".cancel"))
                    {
                        File.Delete(Tmp + ".cancel");
                    }
                }
            }
            catch
            {
            }
        }
    }
}
