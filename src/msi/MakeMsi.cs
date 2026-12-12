// Builds HpScan3770.msi straight through msi.dll (no WiX) and checks it afterwards.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace MakeMsi
{
    /// <summary>Builds HpScan3770.msi with msi.dll (no WiX). Usage: makemsi OUT.msi BINDIR VERSIONFILE | makemsi --check X.msi | makemsi --dump X.msi Table</summary>
    static class Program
    {
        // Stable identities: never change these, or upgrades stop working.
        const string UpgradeCode = "{9B9624F5-C631-4CA0-ADC4-A6FAECFCDFCC}";
        const string CompApp = "{59D56F9A-02DC-49C8-BA17-6BA5023332FB}";
        const string CompCli = "{10E36FD4-4C13-4C0A-B903-BA25EBD65792}";
        const string CompTwain = "{D35CE6D4-FFCD-4140-A6FE-AE28833E4AAF}";
        const string ProductName = "HP Scanjet 3770 (hpscan)";
        const string Manufacturer = "hpscan";

        // Component.Attributes: install into the 64-bit registry view / 64-bit locations.
        const int msidbComponentAttributes64bit = 256;

        // Feature.Attributes: the feature cannot be advertised.
        const int msidbFeatureAttributesDisallowAdvertise = 8;

        // File.Attributes: the file is vital, installation fails when it cannot be installed.
        const int msidbFileAttributesVital = 512;

        // Upgrade.Attributes bits (Windows Installer SDK, Upgrade table).
        const int msidbUpgradeAttributesOnlyDetect = 2;
        const int msidbUpgradeAttributesVersionMinInclusive = 256;
        const int msidbUpgradeAttributesVersionMaxInclusive = 512;

        // CustomAction.Type bits (Windows Installer SDK, Custom Action Type Numbers).
        // Low bits: what to run.
        const int msidbCustomActionTypeExe = 2;

        // Source of the target: 0 = Binary table (msidbCustomActionTypeBinaryData), 16 = a File table key.
        const int msidbCustomActionTypeBinaryData = 0;
        const int msidbCustomActionTypeSourceFile = 16;

        // Return handling and execution flags.
        const int msidbCustomActionTypeAsync = 128;       // do not wait for the process to exit
        const int msidbCustomActionTypeContinue = 64;     // ignore the exit code
        const int msidbCustomActionTypeInScript = 1024;   // deferred: runs during the execute script
        const int msidbCustomActionTypeNoImpersonate = 2048; // deferred as SYSTEM instead of the installing user

        // Exe from the installed copy of a file / from the Binary table.
        const int ExeFromFile = msidbCustomActionTypeExe | msidbCustomActionTypeSourceFile;
        const int ExeFromBinary = msidbCustomActionTypeExe | msidbCustomActionTypeBinaryData;

        // Cabinet stream name inside the MSI; the Media row refers to it as "#hpscan.cab".
        const string CabinetName = "hpscan.cab";

        // Condition: uninstall that is not the removal step of an upgrade.
        const string UninstallOnly = "REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE";

        static readonly string[] PropertyColumns = { "Property", "Value" };

        // Standard actions we use in the sequence tables; anything else must be one of our custom actions.
        static readonly HashSet<string> StandardActions = new HashSet<string>
        {
            "FindRelatedProducts", "LaunchConditions", "CostInitialize", "FileCost", "CostFinalize", "InstallValidate", "InstallInitialize",
            "RemoveExistingProducts", "ProcessComponents", "UnpublishFeatures", "RemoveShortcuts", "RemoveFiles", "RemoveFolders", "CreateFolders", "InstallFiles", "CreateShortcuts",
            "RegisterProduct", "PublishFeatures", "PublishProduct", "InstallFinalize", "ExecuteAction", "InstallAdminPackage"
        };

        /// <summary>One file that goes into the cabinet.</summary>
        class PackagedFile
        {
            public string Key;   // File table key
            public string Comp;  // Component table key
            public string Long;  // long file name
            public string Short; // 8.3 name
            public string Src;   // path of the build output
        }

        /// <summary>Entry point: build (default), --check or --dump.</summary>
        /// <param name="args">Command line arguments.</param>
        /// <returns>Process exit code.</returns>
        static int Main(string[] args)
        {
            try
            {
                if (args.Length == 2 && args[0] == "--check")
                {
                    return Check(args[1]);
                }

                if (args.Length == 3 && args[0] == "--dump")
                {
                    using (Db db = new Db(args[1], false, true))
                    {
                        foreach (string[] row in db.Query("SELECT * FROM `" + args[2] + "`"))
                        {
                            Console.WriteLine(string.Join(" | ", row));
                        }
                    }

                    return 0;
                }

                if (args.Length != 3)
                {
                    Console.Error.WriteLine("usage: makemsi OUT.msi BINDIR VERSIONFILE");
                    return 2;
                }

                Build(args[0], args[1], File.ReadAllText(args[2]).Trim());
                return Check(args[0]);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("makemsi: " + e.Message);
                return 1;
            }
        }

        /// <summary>Creates the MSI: cabinet first, then every table, then the summary information.</summary>
        static void Build(string outMsi, string bin, string version)
        {
            string twainDir = Path.Combine(bin, "twain");
            PackagedFile[] files =
            {
                new PackagedFile { Key = "F_HpScan3770_exe", Comp = "C_App", Long = "HpScan3770.exe", Short = "HPSCAN~1.EXE", Src = Path.Combine(bin, "HpScan3770.exe") },
                new PackagedFile { Key = "F_hpscan_exe", Comp = "C_Cli", Long = "hpscan.exe", Short = "HPSCAN.EXE", Src = Path.Combine(bin, "hpscan.exe") },
                new PackagedFile { Key = "F_Twain_ds", Comp = "C_Twain", Long = "HpScan3770.ds", Short = "HPSCAN~1.DS", Src = Path.Combine(twainDir, "HpScan3770.ds") },
                new PackagedFile { Key = "F_Twain_core_dll", Comp = "C_Twain", Long = "HpScan3770.Core.dll", Short = "HPSCAN~1.DLL", Src = Path.Combine(twainDir, "HpScan3770.Core.dll") },
                new PackagedFile { Key = "F_Twain_hpscan_exe", Comp = "C_Twain", Long = "hpscan.exe", Short = "HPSCAN.EXE", Src = Path.Combine(twainDir, "hpscan.exe") }
            };
            foreach (PackagedFile file in files)
            {
                if (!File.Exists(file.Src))
                {
                    throw new Exception("missing " + file.Src + " (run build.cmd)");
                }
            }

            // Fresh codes per build: every build is a new product version-wise (see the Upgrade rows below).
            string productCode = "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";
            string packageCode = "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";
            string work = Path.Combine(Path.GetTempPath(), "makemsi-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                string cab = MakeCab(work, files);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outMsi)));
                if (File.Exists(outMsi))
                {
                    File.Delete(outMsi);
                }

                using (Db d = new Db(Path.GetFullPath(outMsi), true))
                {
                    CreateSchema(d);
                    InsertProperties(d, productCode, version);
                    InsertDirectories(d);
                    InsertComponents(d);
                    InsertFiles(d, files, cab);
                    InsertUpgradeAndConditions(d, version);
                    InsertCustomActions(d);
                    InsertSequences(d);
                    d.Commit();

                    // Summary information PIDs (PID_*): 2 title, 3 subject, 4 author, 5 keywords, 6 comments,
                    // 7 template (platform;language), 8 last author, 9 revision number (= package code),
                    // 12 create time, 13 last save time, 14 page count (= minimum Windows Installer version 5.0, as 500),
                    // 15 word count (= 2: source files are compressed), 18 application, 19 security (2 = read-only recommended).
                    d.Summary(new Dictionary<int, object>
                    {
                        { 2, "Installation Database" },
                        { 3, ProductName },
                        { 4, Manufacturer },
                        { 5, "Installer" },
                        { 6, "HP Scanjet 3770 scanner app, command-line scanner and TWAIN source" },
                        { 7, "x64;1033" },
                        { 8, Manufacturer },
                        { 9, packageCode },
                        { 12, DateTime.UtcNow },
                        { 13, DateTime.UtcNow },
                        { 14, 500 },
                        { 15, 2 },
                        { 18, "makemsi" },
                        { 19, 2 }
                    });
                    d.Commit();
                }

                Console.WriteLine("Built " + outMsi + " (version " + version + ", ProductCode " + productCode + ")");
            }
            finally
            {
                try
                {
                    Directory.Delete(work, true);
                }
                catch (IOException)
                {
                    // Temp cleanup is best effort.
                }
                catch (UnauthorizedAccessException)
                {
                    // Temp cleanup is best effort.
                }
            }
        }

        /// <summary>Property table: product identity, ARP settings and the upgrade-detection properties.</summary>
        static void InsertProperties(Db d, string productCode, string version)
        {
            d.Insert("Property", PropertyColumns, "ProductCode", productCode);
            d.Insert("Property", PropertyColumns, "ProductName", ProductName);
            d.Insert("Property", PropertyColumns, "ProductVersion", version);
            d.Insert("Property", PropertyColumns, "Manufacturer", Manufacturer);
            d.Insert("Property", PropertyColumns, "ProductLanguage", "1033");
            d.Insert("Property", PropertyColumns, "UpgradeCode", UpgradeCode);
            d.Insert("Property", PropertyColumns, "ALLUSERS", "1");        // per-machine install
            d.Insert("Property", PropertyColumns, "ARPNOMODIFY", "1");     // no Change button in Programs and Features
            d.Insert("Property", PropertyColumns, "INSTALLLEVEL", "1");
            // Properties that the Upgrade rows fill in must be secure to survive the elevated (server) side.
            d.Insert("Property", PropertyColumns, "SecureCustomProperties", "OLDERFOUND;NEWERPRODUCTFOUND");
            d.Insert("Property", PropertyColumns, "ARPCOMMENTS", "HP Scanjet 3770 scanner app, command-line scanner and 64-bit TWAIN source");
        }

        /// <summary>Directory table: Program Files\HP Scanjet 3770, %windir%\twain_64\HpScan3770 and the Start menu.</summary>
        static void InsertDirectories(Db d)
        {
            string[] columns = { "Directory", "Directory_Parent", "DefaultDir" };
            d.Insert("Directory", columns, "TARGETDIR", null, "SourceDir");
            d.Insert("Directory", columns, "ProgramFiles64Folder", "TARGETDIR", ".");
            d.Insert("Directory", columns, "INSTALLDIR", "ProgramFiles64Folder", "HPSCAN~1|HP Scanjet 3770");
            d.Insert("Directory", columns, "WindowsFolder", "TARGETDIR", ".");
            d.Insert("Directory", columns, "TWAIN64DIR", "WindowsFolder", "twain_64");
            d.Insert("Directory", columns, "TWAINDIR", "TWAIN64DIR", "HPSCAN~1|HpScan3770");
            d.Insert("Directory", columns, "ProgramMenuFolder", "TARGETDIR", ".");
        }

        /// <summary>Component, Feature and FeatureComponents tables: three 64-bit components in one feature.</summary>
        static void InsertComponents(Db d)
        {
            // Every component is 64-bit; its key path is the main file (so repair checks that file).
            string[] columns = { "Component", "ComponentId", "Directory_", "Attributes", "KeyPath" };
            d.Insert("Component", columns, "C_App", CompApp, "INSTALLDIR", msidbComponentAttributes64bit, "F_HpScan3770_exe");
            d.Insert("Component", columns, "C_Cli", CompCli, "INSTALLDIR", msidbComponentAttributes64bit, "F_hpscan_exe");
            d.Insert("Component", columns, "C_Twain", CompTwain, "TWAINDIR", msidbComponentAttributes64bit, "F_Twain_ds");

            // Display = 1 (first expanded top-level feature), Level = 1 (installed by default).
            d.Insert("Feature", new[] { "Feature", "Title", "Display", "Level", "Directory_", "Attributes" },
                "Main", "HP Scanjet 3770", 1, 1, "INSTALLDIR", msidbFeatureAttributesDisallowAdvertise);
            foreach (string component in new[] { "C_App", "C_Cli", "C_Twain" })
            {
                d.Insert("FeatureComponents", new[] { "Feature_", "Component_" }, "Main", component);
            }
        }

        /// <summary>File, MsiFileHash, Media, the cabinet stream, the Binary copy of the exe and the Start menu shortcut.</summary>
        static void InsertFiles(Db d, PackagedFile[] files, string cab)
        {
            // File.Sequence is the position in the cabinet (1..n); Media.LastSequence must equal the last one.
            int sequence = 0;
            foreach (PackagedFile file in files)
            {
                sequence++;
                d.Insert("File", new[] { "File", "Component_", "FileName", "FileSize", "Attributes", "Sequence" },
                    file.Key, file.Comp, file.Short + "|" + file.Long, (int)new FileInfo(file.Src).Length, msidbFileAttributesVital, sequence);
                int[] hash = Db.Hash(file.Src);
                d.Insert("MsiFileHash", new[] { "File_", "Options", "HashPart1", "HashPart2", "HashPart3", "HashPart4" },
                    file.Key, 0, hash[0], hash[1], hash[2], hash[3]);
            }

            d.Insert("Media", new[] { "DiskId", "LastSequence", "Cabinet" }, 1, files.Length, "#" + CabinetName);
            d.Insert("_Streams", new[] { "Name", "Data" }, CabinetName, new Db.Stream(cab));

            // The StopWatcher custom action must run the NEW exe before the files are installed, so a copy lives in Binary.
            d.Insert("Binary", new[] { "Name", "Data" }, "HpScanBin", new Db.Stream(files[0].Src));
            d.Insert("Shortcut", new[] { "Shortcut", "Directory_", "Name", "Component_", "Target", "Description", "WkDir" },
                "S_HpScan3770", "ProgramMenuFolder", "HPSCAN~1|HP Scanjet 3770", "C_App", "[#F_HpScan3770_exe]", "HP Scanjet 3770 scanner app", "INSTALLDIR");
        }

        /// <summary>Upgrade and LaunchCondition tables.</summary>
        static void InsertUpgradeAndConditions(Db d, string version)
        {
            // Upgrades: older versions (and same-version rebuilds, hence both bounds inclusive) are removed
            // by RemoveExistingProducts; a newer version only sets NEWERPRODUCTFOUND, which blocks the install.
            string[] columns = { "UpgradeCode", "VersionMin", "VersionMax", "Attributes", "ActionProperty" };
            d.Insert("Upgrade", columns, UpgradeCode, "0.0.0", version,
                msidbUpgradeAttributesVersionMinInclusive + msidbUpgradeAttributesVersionMaxInclusive, "OLDERFOUND");
            d.Insert("Upgrade", columns, UpgradeCode, version, "255.255.65535", msidbUpgradeAttributesOnlyDetect, "NEWERPRODUCTFOUND");

            d.Insert("LaunchCondition", new[] { "Condition", "Description" }, "Installed OR VersionNT64", "This program needs 64-bit Windows.");
            d.Insert("LaunchCondition", new[] { "Condition", "Description" }, "NOT NEWERPRODUCTFOUND", "A newer version of " + ProductName + " is already installed.");
        }

        /// <summary>CustomAction table. All run the app exe with a switch; Continue means a failure never aborts the install.</summary>
        static void InsertCustomActions(Db d)
        {
            string[] columns = { "Action", "Type", "Source", "Target" };

            // Immediate, binary copy of the new exe, as the user.
            d.Insert("CustomAction", columns, "StopWatcher", ExeFromBinary + msidbCustomActionTypeContinue, "HpScanBin", "--stop-watcher");

            // Immediate, as the user.
            d.Insert("CustomAction", columns, "CleanupUser", ExeFromFile + msidbCustomActionTypeContinue, "F_HpScan3770_exe", "--cleanup");

            // Deferred, SYSTEM (touches machine-wide registrations).
            d.Insert("CustomAction", columns, "UnregisterAll",
                ExeFromFile + msidbCustomActionTypeContinue + msidbCustomActionTypeInScript + msidbCustomActionTypeNoImpersonate,
                "F_HpScan3770_exe", "--unregister-all");

            // Deferred, SYSTEM.
            d.Insert("CustomAction", columns, "InstallHandlers",
                ExeFromFile + msidbCustomActionTypeContinue + msidbCustomActionTypeInScript + msidbCustomActionTypeNoImpersonate,
                "F_HpScan3770_exe", "--install-handlers");

            // Immediate, async, as the user.
            d.Insert("CustomAction", columns, "SyncUser", ExeFromFile + msidbCustomActionTypeContinue + msidbCustomActionTypeAsync,
                "F_HpScan3770_exe", "--sync");

            // Immediate, async, as the user: open the app (it syncs autostart itself).
            d.Insert("CustomAction", columns, "LaunchApp", ExeFromFile + msidbCustomActionTypeContinue + msidbCustomActionTypeAsync,
                "F_HpScan3770_exe", null);
        }

        /// <summary>
        /// The four sequence tables. Numbers follow the standard sequence of the Windows Installer SDK; our custom actions
        /// are slotted between the standard actions they must run before or after.
        /// </summary>
        static void InsertSequences(Db d)
        {
            // InstallExecuteSequence (silent and full UI installs).
            //   1350 StopWatcher: before InstallValidate, so the running watcher no longer holds the files when files-in-use is checked.
            //   1450 CleanupUser: uninstall only, in the user context before the script starts.
            //   3400 UnregisterAll: uninstall only, deferred, before RemoveFiles so the exe still exists.
            //   4100 InstallHandlers: deferred, after InstallFiles (needs the new exe), registry only: one handler per button in each device instance; not on uninstall.
            //   6650 SyncUser / 6660 LaunchApp: after InstallFinalize, user context. UILevel 3 and above = basic or full UI
            //   (LaunchApp opens the app only then); silent installs (UILevel < 3) only sync autostart.
            InsertSequence(d, "InstallExecuteSequence",
                new object[] { "FindRelatedProducts", null, 25 },
                new object[] { "LaunchConditions", null, 100 },
                new object[] { "CostInitialize", null, 800 },
                new object[] { "FileCost", null, 900 },
                new object[] { "CostFinalize", null, 1000 },
                new object[] { "StopWatcher", null, 1350 },
                new object[] { "InstallValidate", null, 1400 },
                new object[] { "CleanupUser", UninstallOnly, 1450 },
                new object[] { "InstallInitialize", null, 1500 },
                new object[] { "RemoveExistingProducts", null, 1525 },
                new object[] { "ProcessComponents", null, 1600 },
                new object[] { "UnpublishFeatures", null, 1800 },
                new object[] { "RemoveShortcuts", null, 3200 },
                new object[] { "UnregisterAll", UninstallOnly, 3400 },
                new object[] { "RemoveFiles", null, 3500 },
                new object[] { "RemoveFolders", null, 3600 },
                new object[] { "CreateFolders", null, 3700 },
                new object[] { "InstallFiles", null, 4000 },
                new object[] { "InstallHandlers", "REMOVE<>\"ALL\"", 4100 },
                new object[] { "CreateShortcuts", null, 4500 },
                new object[] { "RegisterProduct", null, 6100 },
                new object[] { "PublishFeatures", null, 6300 },
                new object[] { "PublishProduct", null, 6400 },
                new object[] { "InstallFinalize", null, 6600 },
                new object[] { "SyncUser", "REMOVE<>\"ALL\" AND UILevel<3", 6650 },
                new object[] { "LaunchApp", "REMOVE<>\"ALL\" AND UILevel>=3", 6660 });

            // InstallUISequence: only costing, then hand over to the execute sequence.
            InsertSequence(d, "InstallUISequence",
                new object[] { "FindRelatedProducts", null, 25 },
                new object[] { "LaunchConditions", null, 100 },
                new object[] { "CostInitialize", null, 800 },
                new object[] { "FileCost", null, 900 },
                new object[] { "CostFinalize", null, 1000 },
                new object[] { "ExecuteAction", null, 1300 });

            // AdminExecuteSequence: msiexec /a (administrative image) just copies the files.
            InsertSequence(d, "AdminExecuteSequence",
                new object[] { "CostInitialize", null, 800 },
                new object[] { "FileCost", null, 900 },
                new object[] { "CostFinalize", null, 1000 },
                new object[] { "InstallValidate", null, 1400 },
                new object[] { "InstallInitialize", null, 1500 },
                new object[] { "InstallAdminPackage", null, 3900 },
                new object[] { "InstallFiles", null, 4000 },
                new object[] { "InstallFinalize", null, 6600 });

            // AdminUISequence.
            InsertSequence(d, "AdminUISequence",
                new object[] { "CostInitialize", null, 800 },
                new object[] { "FileCost", null, 900 },
                new object[] { "CostFinalize", null, 1000 },
                new object[] { "ExecuteAction", null, 1300 });
        }

        /// <summary>Inserts {Action, Condition, Sequence} rows into a sequence table.</summary>
        static void InsertSequence(Db d, string table, params object[][] rows)
        {
            string[] columns = { "Action", "Condition", "Sequence" };
            foreach (object[] row in rows)
            {
                d.Insert(table, columns, row);
            }
        }

        /// <summary>Packs the files into hpscan.cab with makecab.exe (cabinet file names are the File table keys).</summary>
        /// <returns>Path of the cabinet.</returns>
        static string MakeCab(string work, PackagedFile[] files)
        {
            string ddf = Path.Combine(work, "cab.ddf");
            string outDir = Path.Combine(work, "out");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(".OPTION EXPLICIT");
            sb.AppendLine(".Set CabinetNameTemplate=" + CabinetName);
            sb.AppendLine(".Set DiskDirectoryTemplate=" + outDir);
            sb.AppendLine(".Set Cabinet=on");
            sb.AppendLine(".Set Compress=on");
            sb.AppendLine(".Set CompressionType=MSZIP");
            sb.AppendLine(".Set UniqueFiles=Off");      // both hpscan.exe copies are packed; do not drop "duplicates"
            sb.AppendLine(".Set MaxDiskSize=0");        // a single cabinet, no size limit
            sb.AppendLine(".Set InfFileName=NUL");
            sb.AppendLine(".Set RptFileName=NUL");
            foreach (PackagedFile file in files)
            {
                sb.AppendLine("\"" + Path.GetFullPath(file.Src) + "\" " + file.Key);
            }

            File.WriteAllText(ddf, sb.ToString());
            ProcessStartInfo startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "makecab.exe"), "/F \"" + ddf + "\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using (Process process = Process.Start(startInfo))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    throw new Exception("makecab failed:\n" + output);
                }
            }

            return Path.Combine(outDir, CabinetName);
        }

        /// <summary>CREATE TABLE helper.</summary>
        static void CreateTable(Db d, string name, string columns, string primaryKey)
        {
            d.Exec("CREATE TABLE `" + name + "` (" + columns + " PRIMARY KEY " + primaryKey + ")");
        }

        /// <summary>Creates the tables we use, with the column definitions from the Windows Installer SDK.</summary>
        static void CreateSchema(Db d)
        {
            CreateTable(d, "Property", "`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL LOCALIZABLE", "`Property`");
            CreateTable(d, "Directory", "`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE", "`Directory`");
            CreateTable(d, "Component", "`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72)", "`Component`");
            CreateTable(d, "Feature", "`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL", "`Feature`");
            CreateTable(d, "FeatureComponents", "`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL", "`Feature_`, `Component_`");
            CreateTable(d, "File", "`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` LONG NOT NULL", "`File`");
            CreateTable(d, "MsiFileHash", "`File_` CHAR(72) NOT NULL, `Options` SHORT NOT NULL, `HashPart1` LONG NOT NULL, `HashPart2` LONG NOT NULL, `HashPart3` LONG NOT NULL, `HashPart4` LONG NOT NULL", "`File_`");
            CreateTable(d, "Media", "`DiskId` SHORT NOT NULL, `LastSequence` LONG NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72)", "`DiskId`");
            CreateTable(d, "Shortcut", "`Shortcut` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(128) NOT NULL LOCALIZABLE, `Component_` CHAR(72) NOT NULL, `Target` CHAR(72) NOT NULL, `Arguments` CHAR(255), `Description` CHAR(255) LOCALIZABLE, `Hotkey` SHORT, `Icon_` CHAR(72), `IconIndex` SHORT, `ShowCmd` SHORT, `WkDir` CHAR(72)", "`Shortcut`");
            CreateTable(d, "Upgrade", "`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL", "`UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`");
            CreateTable(d, "LaunchCondition", "`Condition` CHAR(255) NOT NULL, `Description` CHAR(255) NOT NULL LOCALIZABLE", "`Condition`");
            CreateTable(d, "CustomAction", "`Action` CHAR(72) NOT NULL, `Type` SHORT NOT NULL, `Source` CHAR(72), `Target` CHAR(255), `ExtendedType` LONG", "`Action`");
            CreateTable(d, "Binary", "`Name` CHAR(72) NOT NULL, `Data` OBJECT NOT NULL", "`Name`");
            foreach (string table in new[] { "InstallExecuteSequence", "InstallUISequence", "AdminExecuteSequence", "AdminUISequence" })
            {
                CreateTable(d, table, "`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT", "`Action`");
            }
        }

        /// <summary>ICE-like self check of the finished MSI (references, sequence numbers, action order).</summary>
        /// <param name="msi">Path of the MSI to check.</param>
        /// <returns>0 when no problems were found, 1 otherwise.</returns>
        static int Check(string msi)
        {
            List<string> errors = new List<string>();
            using (Db d = new Db(msi, false, true))
            {
                List<string[]> comps = d.Query("SELECT `Component`,`KeyPath`,`Directory_`,`ComponentId` FROM `Component`");
                List<string[]> files = d.Query("SELECT `File`,`Component_`,`Sequence`,`FileSize` FROM `File`");
                HashSet<string> compNames = new HashSet<string>(comps.Select(c => c[0]));
                HashSet<string> fileKeys = new HashSet<string>(files.Select(f => f[0]));
                HashSet<string> dirs = new HashSet<string>(d.Query("SELECT `Directory` FROM `Directory`").Select(r => r[0]));

                foreach (string[] comp in comps)
                {
                    if (comp[1].Length == 0)
                    {
                        errors.Add("component " + comp[0] + " has no KeyPath");
                    }
                    else if (!fileKeys.Contains(comp[1]))
                    {
                        errors.Add("component " + comp[0] + " KeyPath " + comp[1] + " is not a file");
                    }

                    if (!dirs.Contains(comp[2]))
                    {
                        errors.Add("component " + comp[0] + " directory " + comp[2] + " missing");
                    }

                    if (!files.Any(f => f[1] == comp[0]))
                    {
                        errors.Add("component " + comp[0] + " has no files");
                    }
                }

                foreach (string[] file in files)
                {
                    if (!compNames.Contains(file[1]))
                    {
                        errors.Add("file " + file[0] + " not in a component");
                    }
                }

                List<string> featureComps = d.Query("SELECT `Component_` FROM `FeatureComponents`").Select(r => r[0]).ToList();
                foreach (string comp in compNames)
                {
                    if (!featureComps.Contains(comp))
                    {
                        errors.Add("component " + comp + " in no feature");
                    }
                }

                // File sequence numbers must be exactly 1..n (they index the cabinet).
                int[] sequences = files.Select(f => int.Parse(f[2])).OrderBy(x => x).ToArray();
                for (int i = 0; i < sequences.Length; i++)
                {
                    if (sequences[i] != i + 1)
                    {
                        errors.Add("file sequence not 1..n");
                    }
                }

                List<string[]> media = d.Query("SELECT `LastSequence` FROM `Media`");
                if (media.Count != 1 || int.Parse(media[0][0]) != files.Count)
                {
                    errors.Add("Media.LastSequence != file count");
                }

                if (d.Query("SELECT `Name` FROM `_Streams` WHERE `Name`='" + CabinetName + "'").Count != 1)
                {
                    errors.Add("cabinet stream missing");
                }

                List<string[]> customActions = d.Query("SELECT `Action`,`Type`,`Source` FROM `CustomAction`");
                HashSet<string> actionNames = new HashSet<string>(customActions.Select(c => c[0]));
                foreach (string[] action in customActions)
                {
                    // Low 6 bits = base type and source; 18 = exe from an installed file, whose key must exist.
                    int type = int.Parse(action[1]);
                    if ((type & 0x3F) == ExeFromFile && !fileKeys.Contains(action[2]))
                    {
                        errors.Add("CA " + action[0] + " file " + action[2] + " missing");
                    }
                }

                foreach (string table in new[] { "InstallExecuteSequence", "InstallUISequence", "AdminExecuteSequence", "AdminUISequence" })
                {
                    List<string[]> rows = d.Query("SELECT `Action`,`Sequence` FROM `" + table + "`");
                    HashSet<int> seen = new HashSet<int>();
                    foreach (string[] row in rows)
                    {
                        int number = int.Parse(row[1]);
                        if (!seen.Add(number))
                        {
                            errors.Add(table + ": duplicate sequence " + number);
                        }

                        if (!actionNames.Contains(row[0]) && !StandardActions.Contains(row[0]))
                        {
                            errors.Add(table + ": unknown action " + row[0]);
                        }
                    }
                }

                Dictionary<string, int> seqs = d.Query("SELECT `Action`,`Sequence` FROM `InstallExecuteSequence`").ToDictionary(r => r[0], r => int.Parse(r[1]));
                if (!(seqs["InstallInitialize"] < seqs["InstallFiles"] && seqs["InstallFiles"] < seqs["InstallFinalize"] && seqs["CostFinalize"] < seqs["InstallValidate"]))
                {
                    errors.Add("standard action order");
                }

                if (!(seqs["UnregisterAll"] < seqs["RemoveFiles"] && seqs["InstallHandlers"] > seqs["InstallFiles"] && seqs["InstallHandlers"] < seqs["InstallFinalize"]))
                {
                    errors.Add("CA order");
                }

                if (d.Query("SELECT `Value` FROM `Property` WHERE `Property`='ProductCode'").Count != 1)
                {
                    errors.Add("ProductCode missing");
                }
            }

            foreach (string error in errors)
            {
                Console.Error.WriteLine("check: " + error);
            }

            Console.WriteLine(errors.Count == 0 ? "check: OK (" + msi + ")" : "check: " + errors.Count + " problem(s)");
            return errors.Count == 0 ? 0 : 1;
        }
    }
}
