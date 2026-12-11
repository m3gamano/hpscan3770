// The app's settings (settings.json) and its log file.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace HpScanApp
{
    // The classes below are serialized to settings.json by JavaScriptSerializer, which writes every public instance
    // field and property: keep their names, and do not add public instance members that are not settings.

    /// <summary>What "Scan" does: the scanner, area and output settings of the Scan tab.</summary>
    public class ScanCfg
    {
        /// <summary>Horizontal resolution, dpi.</summary>
        public int XDpi = 300;

        /// <summary>Vertical resolution, dpi.</summary>
        public int YDpi = 300;

        /// <summary>color | gray</summary>
        public string Mode = "color";

        /// <summary>8 | 16 (per channel, of the written file)</summary>
        public int Bits = 8;

        // Area on the glass, mm.
        /// <summary>Left edge of the area, mm.</summary>
        public double X = 0;
        /// <summary>Top edge of the area, mm.</summary>
        public double Y = 0;
        /// <summary>Width of the area, mm.</summary>
        public double W = 215.9;
        /// <summary>Height of the area, mm.</summary>
        public double H = 297.2;

        /// <summary>Folder the scans are saved to.</summary>
        public string Folder = "";

        /// <summary>{date} = yyyy-MM-dd_HH-mm-ss, {button}</summary>
        public string Pattern = "Scan_{date}";

        /// <summary>tif | png | jpg | pdf</summary>
        public string Format = "tif";

        /// <summary>Show the scanned file in Explorer afterwards.</summary>
        public bool ShowInExplorer = true;
        /// <summary>Open the scanned file afterwards.</summary>
        public bool OpenFile = false;
    }

    /// <summary>What "Copy" does after scanning with the Scan tab's settings.</summary>
    public class CopyCfg
    {
        /// <summary>"" = default printer</summary>
        public string Printer = "";

        /// <summary>Number of copies.</summary>
        public int Copies = 1;
        /// <summary>Scale the copy to fit the page.</summary>
        public bool FitToPage = true;
    }

    /// <summary>One hardware button.</summary>
    public class BtnCfg
    {
        /// <summary>none | scan | copy | open | command</summary>
        public string Action = "none";

        /// <summary>Program to run for the command action.</summary>
        public string Program = "";

        /// <summary>{file} = scanned file, {device} = /StiDevice:... argument</summary>
        public string Args = "\"{file}\"";

        /// <summary>false: run the command without scanning</summary>
        public bool ScanFirst = true;
    }

    /// <summary>All settings of the app, loaded from and saved to settings.json.</summary>
    public class Settings
    {
        /// <summary>The scanner's default STI device argument, used when Windows did not pass one.</summary>
        public const string DefaultDevice = "/StiDevice:{6BDD1FC6-810F-11D0-BEC7-08002BE2092F}\\0000";

        /// <summary>The actions a button can have.</summary>
        public static readonly string[] ValidActions = { "none", "scan", "copy", "open", "command" };

        /// <summary>The scanner's buttons.</summary>
        public static readonly string[] Buttons = { "scan", "copy", "share" };

        // Largest area the glass allows, mm (with a little tolerance for rounding of the stored values).
        private const double GlassWidthLimit = 215.95;
        private const double GlassHeightLimit = 297.25;

        /// <summary>Scan tab settings.</summary>
        public ScanCfg Scan = new ScanCfg();
        /// <summary>Copy settings.</summary>
        public CopyCfg Copy = new CopyCfg();
        /// <summary>Settings of the Scan button.</summary>
        public BtnCfg ButtonScan = new BtnCfg { Action = "scan" };
        /// <summary>Settings of the Copy button.</summary>
        public BtnCfg ButtonCopy = new BtnCfg();
        /// <summary>Settings of the Share button.</summary>
        public BtnCfg ButtonShare = new BtnCfg();

        /// <summary>Open the app when the scanner is plugged in (per-user watcher).</summary>
        public bool OpenOnConnect = true;

        /// <summary>The per-user settings folder.</summary>
        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "hpscan"); }
        }

        /// <summary>The settings file; HPSCAN_SETTINGS overrides it (tests).</summary>
        public static string FilePath
        {
            get
            {
                string overridePath = Environment.GetEnvironmentVariable("HPSCAN_SETTINGS");
                return string.IsNullOrEmpty(overridePath) ? Path.Combine(Dir, "settings.json") : overridePath;
            }
        }

        /// <summary>Where scans go when no folder is set.</summary>
        public static string DefaultFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Scans"); }
        }

        /// <summary>Loads the settings; a missing or unreadable file gives the defaults, and out-of-range values are repaired.</summary>
        /// <returns>Valid settings, never null.</returns>
        public static Settings Load()
        {
            Settings cfg = null;
            try
            {
                if (File.Exists(FilePath))
                {
                    cfg = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FilePath, Encoding.UTF8));
                }
            }
            catch (Exception e)
            {
                Log.Write("settings unreadable, using defaults: " + e.Message);
            }

            if (cfg == null)
            {
                cfg = new Settings();
            }

            // A hand-edited file may leave sections out (null after deserializing).
            if (cfg.Scan == null)
            {
                cfg.Scan = new ScanCfg();
            }

            if (cfg.Copy == null)
            {
                cfg.Copy = new CopyCfg();
            }

            if (cfg.ButtonScan == null)
            {
                cfg.ButtonScan = new BtnCfg();
            }

            if (cfg.ButtonCopy == null)
            {
                cfg.ButtonCopy = new BtnCfg();
            }

            if (cfg.ButtonShare == null)
            {
                cfg.ButtonShare = new BtnCfg();
            }

            foreach (string button in Buttons)
            {
                BtnCfg buttonCfg = cfg.Button(button);
                if (Array.IndexOf(ValidActions, buttonCfg.Action) < 0)
                {
                    buttonCfg.Action = "none";
                }
            }

            if (string.IsNullOrEmpty(cfg.Scan.Folder))
            {
                cfg.Scan.Folder = DefaultFolder;
            }

            // An area outside the glass falls back to the whole glass.
            ScanCfg scan = cfg.Scan;
            if (scan.W < 1 || scan.H < 1 || scan.X < 0 || scan.Y < 0
                || scan.X + scan.W > GlassWidthLimit || scan.Y + scan.H > GlassHeightLimit)
            {
                scan.X = 0;
                scan.Y = 0;
                scan.W = 215.9;
                scan.H = 297.2;
            }

            int[] dpi = HpCommon.Dpi.Snap(scan.XDpi, scan.YDpi);
            scan.XDpi = dpi[0];
            scan.YDpi = dpi[1];
            return cfg;
        }

        /// <summary>The settings of one button.</summary>
        /// <param name="name">scan, copy or share.</param>
        /// <returns>The button's settings.</returns>
        public BtnCfg Button(string name)
        {
            switch (name)
            {
                case "scan":
                    return ButtonScan;
                case "copy":
                    return ButtonCopy;
                case "share":
                    return ButtonShare;
            }

            throw new ArgumentException("unknown button " + name);
        }

        /// <summary>Writes the settings to <see cref="FilePath"/> as UTF-8 without a BOM.</summary>
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
        }
    }

    /// <summary>The app log (app.log in the data folder); logging never throws.</summary>
    public static class Log
    {
        private static readonly object _lock = new object();

        /// <summary>The log file.</summary>
        public static string FilePath
        {
            get { return Path.Combine(HpCommon.Env.DataDir, "app.log"); }
        }

        /// <summary>Appends a timestamped line; failures (locked file, no folder rights) are ignored.</summary>
        /// <param name="message">The text to log.</param>
        public static void Write(string message)
        {
            try
            {
                lock (_lock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    File.AppendAllText(FilePath, DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
                }
            }
            catch
            {
                // The log must never break the action it reports on.
            }
        }
    }
}
