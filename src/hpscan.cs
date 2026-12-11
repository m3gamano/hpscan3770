// hpscan.exe: command-line scanner for the HP Scanjet 3770. Talks to HP's COM scan engine directly and writes an uncompressed TIFF.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace HpScanCli
{
    /// <summary>
    /// HP's scanner COM interface (the engine's scanner object). Only the vtable order matters to COM: do not reorder,
    /// remove or insert methods, even unused ones, or every later call lands on the wrong slot.
    /// </summary>
    [ComImport, Guid("26955994-8038-444b-82fd-794a41367dd7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IScanner
    {
        /// <summary>Opens a session on the named scanner device.</summary>
        [PreserveSig]
        int OpenScannerSession([MarshalAs(UnmanagedType.LPWStr)] string dev, uint io, out uint h, out uint err);

        /// <summary>Closes a scanner session.</summary>
        [PreserveSig]
        int CloseScannerSession(uint h, out uint err);

        /// <summary>Locks the scanner for exclusive use.</summary>
        [PreserveSig]
        int LockScanner(uint h, ushort type, uint timeout, out uint err);

        /// <summary>Releases the scanner lock.</summary>
        [PreserveSig]
        int UnlockScanner(uint h, out uint err);

        /// <summary>Reads whether the lamp is on.</summary>
        [PreserveSig]
        int GetLampStatus(uint h, out byte on, out uint err);

        /// <summary>Turns the lamp on.</summary>
        [PreserveSig]
        int LampOn(uint h, out uint err);

        /// <summary>Turns the lamp off.</summary>
        [PreserveSig]
        int LampOff(uint h, out uint err);

        /// <summary>Reads the scanner capability block.</summary>
        [PreserveSig]
        int GetScannerCapabilities(uint h, [In, Out, MarshalAs(UnmanagedType.LPArray)] byte[] caps, out uint err);

        /// <summary>Reads the buffer layout for the given scan parameters.</summary>
        [PreserveSig]
        int GetBufferInfo(uint h, [In, MarshalAs(UnmanagedType.LPArray)] byte[] p, [In, Out, MarshalAs(UnmanagedType.LPArray)] byte[] info, out uint err);

        /// <summary>Initializes the scanner.</summary>
        [PreserveSig]
        int InitializeScanner(uint h, out uint err);

        /// <summary>Resets the scanner.</summary>
        [PreserveSig]
        int ResetScanner(uint h, out uint err);

        /// <summary>Sends the scan parameter block.</summary>
        [PreserveSig]
        int SetScannerParameters(uint h, [In, MarshalAs(UnmanagedType.LPArray)] byte[] p, out uint err);

        /// <summary>Uploads the gamma tables.</summary>
        [PreserveSig]
        int SetGammaTable(uint h, uint sz, [In, MarshalAs(UnmanagedType.LPArray)] byte[] r, [In, MarshalAs(UnmanagedType.LPArray)] byte[] g, [In, MarshalAs(UnmanagedType.LPArray)] byte[] b, out uint err);

        /// <summary>Starts the scan.</summary>
        [PreserveSig]
        int StartScan(uint h, out uint err);

        /// <summary>Stops the scan.</summary>
        [PreserveSig]
        int StopScan(uint h, out uint err);

        /// <summary>Reads scan data into the buffer.</summary>
        [PreserveSig]
        int ReadScan(uint h, IntPtr buf, uint n, out uint err);

        /// <summary>Reads scan data into the buffer and reports how many bytes arrived.</summary>
        [PreserveSig]
        int ReadScanEx(uint h, IntPtr buf, uint n, out uint got, out uint err);
    }

    /// <summary>
    /// The command-line scanner: scans the glass (or an area of it) into a TIFF, printing progress lines that
    /// HpCommon.Job parses ("NN%", "Saved:", "ERROR...", "Lamp...", "Calibrating..."). Do not change those texts.
    /// </summary>
    public static class HpScan
    {
        // CLSID of HP's scanner COM class (created through its registration; no type library needed).
        private static readonly Guid ScannerClsid = new Guid("008DDD7C-B790-4212-ACB3-B2E8833668B7");

        // The engine measures the scan area in 1/300 inch units whatever the dpi (see the parameter block below).
        private const double AreaUnitsPerInch = 300;
        private const double MmPerInch = 25.4;

        // Largest area of the glass in those units: 215.9 x 297.2 mm (letter width, 11.7 in length).
        private const uint GlassWidth = 2550;
        private const uint GlassHeight = 3510;

        private const int MaxXDpi = 1200;
        private const int MaxYDpi = 2400;

        // The scanner lamp takes about 30 s to stabilise when it was off.
        private const int LampWarmupSeconds = 30;

        // The watchdog gives up when no scanner call has made progress for this long.
        private const double WatchdogTimeoutSeconds = 180;

        // Scanner session and lock arguments, as HP's own software passes them.
        private const uint OpenSessionIoMode = 1;
        private const ushort LockType = 1;
        private const uint LockTimeoutMs = 5000;

        // Reads from the scanner in chunks of roughly this many bytes (rounded down to whole lines).
        private const int ReadChunkBytes = 262144;

        // Refuse images that would not fit in the 32-bit offsets of a classic TIFF.
        private const long MaxImageBytes = 4000000000L;

        // CreateFile arguments for probing the USB scanner ports.
        private const uint GENERIC_READ_WRITE = 0xC0000000;
        private const uint FILE_SHARE_READ_WRITE = 3;
        private const uint OPEN_EXISTING = 3;
        private const int MaxUsbPorts = 32;

        // Layout of the 84-byte parameter block passed to GetBufferInfo and SetScannerParameters. Only the fields
        // below are known (found by observing HP's own software); every other byte is zero in that traffic.
        private const int ParamBlockSize = 84;
        private const int ParamLeft = 0;        // uint: left edge of the area, 1/300 in
        private const int ParamTop = 4;         // uint: top edge, 1/300 in
        private const int ParamWidth = 8;       // uint: width, 1/300 in
        private const int ParamHeight = 12;     // uint: height, 1/300 in
        private const int ParamColorMode = 16;  // uint: 1 = colour, 2 = gray
        private const int ParamBitsPerChannel = 24; // byte: 8 or 16
        private const int ParamXDpi = 26;       // ushort: horizontal resolution
        private const int ParamYDpi = 28;       // ushort: vertical resolution
        private const int ParamGrayFlag = 30;   // ushort: 2 for gray scans, left 0 for colour (meaning unknown)
        private const uint ColorModeColor = 1;
        private const uint ColorModeGray = 2;
        private const ushort GrayFlagValue = 2;

        // Layout of the 64-byte buffer info returned by GetBufferInfo (the remaining bytes are unused here).
        private const int BufferInfoSize = 64;
        private const int InfoPixelsPerLine = 0; // uint
        private const int InfoLines = 4;         // uint
        private const int InfoBytesPerLine = 8;  // uint: may include padding after the pixels

        // TIFF constants for the little-endian classic TIFF we write.
        private const byte TiffVersion = 42;
        private const int TiffHeaderSize = 8;
        private const int TiffIfdOffsetPosition = 4; // where the first-IFD offset lives in the header
        private const ushort TiffTypeShort = 3;
        private const ushort TiffTypeLong = 4;
        private const ushort TiffTypeRational = 5;
        private const ushort TagImageWidth = 256;
        private const ushort TagImageLength = 257;
        private const ushort TagBitsPerSample = 258;
        private const ushort TagCompression = 259;
        private const ushort TagPhotometric = 262;
        private const ushort TagStripOffsets = 273;
        private const ushort TagSamplesPerPixel = 277;
        private const ushort TagRowsPerStrip = 278;
        private const ushort TagStripByteCounts = 279;
        private const ushort TagXResolution = 282;
        private const ushort TagYResolution = 283;
        private const ushort TagResolutionUnit = 296;
        private const ushort PhotometricRgb = 2;
        private const ushort PhotometricBlackIsZero = 1;
        private const ushort ResolutionUnitInch = 2;
        private const ushort IfdEntryCount = 12;

        // Set by Ctrl+C or the cancel file; the scan loop stops cleanly and the partial TIFF is still finished.
        private static volatile bool _cancel = false;
        // Last time (UTC ticks) the scanner showed life; read by the watchdog thread.
        private static long _lastTick;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>Records that the scanner is still responding (resets the watchdog).</summary>
        private static void Beat()
        {
            Interlocked.Exchange(ref _lastTick, DateTime.UtcNow.Ticks);
        }

        /// <summary>Throws when a COM call failed (negative HRESULT) or the scanner reported an error code.</summary>
        private static void Check(string name, int hr, uint scannerError)
        {
            if (hr < 0 || scannerError != 0)
            {
                throw new Exception(name + " failed: hr=0x" + hr.ToString("X8") + ", scanner error " + scannerError);
            }
        }

        /// <summary>Finds the first \\.\UsbscanN device that can be opened, which is the plugged-in scanner.</summary>
        private static string FindPort()
        {
            for (int i = 0; i < MaxUsbPorts; i++)
            {
                string name = @"\\.\Usbscan" + i;
                IntPtr handle = CreateFileW(name, GENERIC_READ_WRITE, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (handle.ToInt64() != -1)
                {
                    CloseHandle(handle);
                    return name;
                }
            }

            throw new Exception("No USB scanner port found. Is the scanner plugged in and switched on?");
        }

        /// <summary>Returns the option value, or the default when the option was not given.</summary>
        private static string Opt(Dictionary<string, string> options, string key, string defaultValue)
        {
            string value;
            return options.TryGetValue(key, out value) ? value : defaultValue;
        }

        /// <summary>Converts a millimetre option to the engine's 1/300 inch area units.</summary>
        private static double MmToUnits(Dictionary<string, string> options, string key, string defaultValue)
        {
            return double.Parse(Opt(options, key, defaultValue), CultureInfo.InvariantCulture) * AreaUnitsPerInch / MmPerInch;
        }

        /// <summary>
        /// Starts the background watchdog: watches for the cancel file (another program cancels a scan cleanly by
        /// creating it) and gives up if the scanner has been silent for too long.
        /// </summary>
        private static void StartWatchdog(string cancelFile)
        {
            var thread = new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(1000);
                    if (cancelFile != null && !_cancel && File.Exists(cancelFile))
                    {
                        _cancel = true;
                        Console.WriteLine("\nCancelling...");
                    }

                    if ((DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastTick)) / 1e7 > WatchdogTimeoutSeconds)
                    {
                        Console.WriteLine("\nERROR: the scanner has not answered for 3 minutes; giving up. Unplug and replug it.");
                        Environment.Exit(3);
                    }
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        /// <summary>Entry point. Returns 0 on success, 1 on error or cancel, 2 on a usage error, 3 from the watchdog.</summary>
        public static int Main(string[] args)
        {
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string file = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith("--"))
                {
                    if (i + 1 >= args.Length)
                    {
                        Console.WriteLine("Missing value for " + args[i]);
                        return 2;
                    }

                    options[args[i].Substring(2)] = args[++i];
                }
                else
                {
                    file = args[i];
                }
            }

            if (file == null)
            {
                Console.WriteLine("hpscan OUT.tif [--xdpi 1200] [--ydpi 1200] [--bits 16|8] [--mode color|gray] [--x mm] [--y mm] [--w mm] [--h mm] [--port \\\\.\\UsbscanN] [--cancel-file PATH]\nDefault: whole glass, 1200x1200 dpi, 48-bit colour.");
                return 2;
            }

            try
            {
                ushort xdpi = ushort.Parse(Opt(options, "xdpi", "1200"));
                ushort ydpi = ushort.Parse(Opt(options, "ydpi", "1200"));
                byte bits = byte.Parse(Opt(options, "bits", "16"));
                bool gray = Opt(options, "mode", "color").StartsWith("g");

                uint left = (uint)Math.Round(MmToUnits(options, "x", "0"));
                uint top = (uint)Math.Round(MmToUnits(options, "y", "0"));
                uint width = options.ContainsKey("w") ? (uint)Math.Round(MmToUnits(options, "w", "0")) : GlassWidth - left;
                uint height = options.ContainsKey("h") ? (uint)Math.Round(MmToUnits(options, "h", "0")) : GlassHeight - top;
                if ((bits != 8 && bits != 16) || xdpi > MaxXDpi || ydpi > MaxYDpi
                    || left >= GlassWidth || top >= GlassHeight || width < 10 || height < 10
                    || left + width > GlassWidth || top + height > GlassHeight)
                {
                    throw new Exception("Settings out of range (max 1200x2400 dpi, 8 or 16 bits, area within 215.9 x 297.2 mm).");
                }

                Beat();
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    _cancel = true;
                    Console.WriteLine("\nCancelling...");
                };
                StartWatchdog(Opt(options, "cancel-file", null));

                string port = Opt(options, "port", null) ?? FindPort();
                var scanner = (IScanner)Activator.CreateInstance(Type.GetTypeFromCLSID(ScannerClsid));
                uint handle;
                uint error;
                Check("Open " + port, scanner.OpenScannerSession(port, OpenSessionIoMode, out handle, out error), error);

                bool locked = false;
                bool started = false;
                IntPtr buffer = IntPtr.Zero;
                try
                {
                    Check("Lock", scanner.LockScanner(handle, LockType, LockTimeoutMs, out error), error);
                    locked = true;
                    if (Opt(options, "init", "1") == "1")
                    {
                        Check("InitializeScanner", scanner.InitializeScanner(handle, out error), error);
                        Beat();
                    }

                    byte lamp;
                    scanner.GetLampStatus(handle, out lamp, out error);
                    if (lamp == 0)
                    {
                        Check("Lamp", scanner.LampOn(handle, out error), error);
                        Console.WriteLine("Lamp was off, warming up 30 s...");
                        for (int i = 0; i < LampWarmupSeconds && !_cancel; i++)
                        {
                            Thread.Sleep(1000);
                            Beat();
                        }
                    }

                    byte[] parameters = BuildParameterBlock(left, top, width, height, gray, bits, xdpi, ydpi);

                    // Ask the engine how big the image will be (pixels, lines, bytes per line, which may be padded).
                    var info = new byte[BufferInfoSize];
                    Check("GetBufferInfo", scanner.GetBufferInfo(handle, parameters, info, out error), error);
                    uint pixelsPerLine = BitConverter.ToUInt32(info, InfoPixelsPerLine);
                    uint lines = BitConverter.ToUInt32(info, InfoLines);
                    uint bytesPerLine = BitConverter.ToUInt32(info, InfoBytesPerLine);
                    int channels = gray ? 1 : 3;
                    long total = (long)bytesPerLine * lines;
                    if (total > MaxImageBytes)
                    {
                        throw new Exception("Image over 4 GB; choose a smaller area.");
                    }

                    Console.WriteLine(pixelsPerLine + " x " + lines + " pixels, " + (bits * channels) + "-bit, " + xdpi + "x" + ydpi + " dpi, " + (total / 1048576) + " MB");

                    Check("SetScannerParameters", scanner.SetScannerParameters(handle, parameters, out error), error);
                    Beat();
                    SetGamma(scanner, handle, Opt(options, "gamma", "linear"));

                    Console.WriteLine("Calibrating...");
                    started = true;
                    Check("StartScan", scanner.StartScan(handle, out error), error);
                    Beat();

                    // Read whole lines at a time so a chunk never splits a pixel row.
                    uint chunk = bytesPerLine * (uint)Math.Max(1, ReadChunkBytes / (int)bytesPerLine);
                    buffer = Marshal.AllocHGlobal((int)chunk);
                    var managed = new byte[chunk];
                    long done = 0;
                    int lastPct = -1;
                    int rowBytes = (int)pixelsPerLine * channels * bits / 8;
                    uint rows = 0;
                    using (var stream = new BufferedStream(new FileStream(file, FileMode.Create, FileAccess.Write), 1 << 20))
                    {
                        // TIFF header with a zero first-IFD offset, patched at the end once the data length is known.
                        stream.Write(new byte[] { 0x49, 0x49, TiffVersion, 0, 0, 0, 0, 0 }, 0, TiffHeaderSize);
                        while (done < total && !_cancel)
                        {
                            uint want = (uint)Math.Min(chunk, total - done);
                            uint got;
                            int hr = scanner.ReadScanEx(handle, buffer, want, out got, out error);
                            if (hr < 0 || error != 0)
                            {
                                // An error with data still delivered is tolerated; one with none ends the scan.
                                if (got == 0)
                                {
                                    throw new Exception("ReadScan failed after " + done + " of " + total + " bytes: hr=0x" + hr.ToString("X8") + ", scanner error " + error);
                                }
                            }

                            if (got > 0)
                            {
                                Beat();
                                Marshal.Copy(buffer, managed, 0, (int)got);
                                stream.Write(managed, 0, (int)got);
                                done += got;
                            }
                            else
                            {
                                Thread.Sleep(20);
                            }

                            int pct = (int)(done * 100 / total);
                            if (pct / 10 != lastPct / 10 || lastPct < 0)
                            {
                                Console.WriteLine(pct + "%");
                                lastPct = pct;
                            }
                        }

                        // A cancelled scan keeps the complete lines read so far.
                        rows = (uint)(done / bytesPerLine);
                        if (_cancel)
                        {
                            Console.WriteLine("Cancelled.");
                        }

                        if (rowBytes != bytesPerLine)
                        {
                            Console.WriteLine("NOTE: line has " + (bytesPerLine - rowBytes) + " padding bytes");
                        }

                        WriteTiffTrailer(stream, TiffHeaderSize + done, bits, channels, xdpi, ydpi, pixelsPerLine, rows, bytesPerLine);
                    }

                    Console.WriteLine(_cancel ? "Partial file: " + file : "Saved: " + file);
                }
                finally
                {
                    Beat();
                    if (buffer != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(buffer);
                    }

                    if (started)
                    {
                        scanner.StopScan(handle, out error);
                    }

                    if (locked)
                    {
                        scanner.UnlockScanner(handle, out error);
                    }

                    scanner.CloseScannerSession(handle, out error);
                }

                return _cancel ? 1 : 0;
            }
            catch (Exception x)
            {
                Console.WriteLine("ERROR: " + x.Message);
                return 1;
            }
        }

        /// <summary>Builds the 84-byte parameter block (area, colour mode, depth, dpi); layout in the Param* constants.</summary>
        private static byte[] BuildParameterBlock(uint left, uint top, uint width, uint height, bool gray, byte bits, ushort xdpi, ushort ydpi)
        {
            var p = new byte[ParamBlockSize];
            BitConverter.GetBytes(left).CopyTo(p, ParamLeft);
            BitConverter.GetBytes(top).CopyTo(p, ParamTop);
            BitConverter.GetBytes(width).CopyTo(p, ParamWidth);
            BitConverter.GetBytes(height).CopyTo(p, ParamHeight);
            BitConverter.GetBytes(gray ? ColorModeGray : ColorModeColor).CopyTo(p, ParamColorMode);
            p[ParamBitsPerChannel] = bits;
            BitConverter.GetBytes(xdpi).CopyTo(p, ParamXDpi);
            BitConverter.GetBytes(ydpi).CopyTo(p, ParamYDpi);
            if (gray)
            {
                BitConverter.GetBytes(GrayFlagValue).CopyTo(p, ParamGrayFlag);
            }

            return p;
        }

        /// <summary>
        /// Loads a gamma table into the scanner. "none" leaves the engine's default, "linear" is gamma 1.0 (raw
        /// sensor values; the callers apply sRGB themselves), anything else is a numeric gamma.
        /// </summary>
        private static void SetGamma(IScanner scanner, uint handle, string gammaOption)
        {
            if (gammaOption == "none")
            {
                return;
            }

            double gamma = gammaOption == "linear" ? 1.0 : double.Parse(gammaOption, CultureInfo.InvariantCulture);
            var table = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                table[i] = (byte)Math.Round(255 * Math.Pow(i / 255.0, 1 / gamma));
            }

            uint error;
            Check("SetGammaTable", scanner.SetGammaTable(handle, 256, table, table, table, out error), error);
        }

        /// <summary>
        /// Appends the pixel-data padding, the bits-per-sample and resolution values and the IFD after the strip,
        /// then patches the header so it points at the IFD. The file is a single-strip little-endian TIFF.
        /// </summary>
        private static void WriteTiffTrailer(Stream f, long dataEnd, byte bits, int channels, ushort xdpi, ushort ydpi, uint pixelsPerLine, uint rows, uint bytesPerLine)
        {
            long len = dataEnd;
            if (len % 2 == 1)
            {
                // TIFF values must start on a word boundary.
                f.WriteByte(0);
                len++;
            }

            var w = new BinaryWriter(f);
            uint bitsOffset = (uint)len;
            for (int i = 0; i < 3; i++)
            {
                w.Write((ushort)bits);
            }

            uint resolutionOffset = bitsOffset + 6;
            w.Write((uint)xdpi);
            w.Write(1u);
            w.Write((uint)ydpi);
            w.Write(1u);
            uint ifd = resolutionOffset + 16;

            Action<ushort, ushort, uint, uint> tag = (id, type, count, value) =>
            {
                w.Write(id);
                w.Write(type);
                w.Write(count);
                w.Write(value);
            };
            w.Write(IfdEntryCount);
            tag(TagImageWidth, TiffTypeLong, 1, pixelsPerLine);
            tag(TagImageLength, TiffTypeLong, 1, rows);
            if (channels == 3)
            {
                tag(TagBitsPerSample, TiffTypeShort, 3, bitsOffset);
            }
            else
            {
                tag(TagBitsPerSample, TiffTypeShort, 1, bits);
            }

            tag(TagCompression, TiffTypeShort, 1, 1);
            tag(TagPhotometric, TiffTypeShort, 1, channels == 3 ? PhotometricRgb : PhotometricBlackIsZero);
            tag(TagStripOffsets, TiffTypeLong, 1, TiffHeaderSize);
            tag(TagSamplesPerPixel, TiffTypeShort, 1, (uint)channels);
            tag(TagRowsPerStrip, TiffTypeLong, 1, rows);
            tag(TagStripByteCounts, TiffTypeLong, 1, rows * bytesPerLine);
            tag(TagXResolution, TiffTypeRational, 1, resolutionOffset);
            tag(TagYResolution, TiffTypeRational, 1, resolutionOffset + 8);
            tag(TagResolutionUnit, TiffTypeShort, 1, ResolutionUnitInch);
            w.Write(0u);
            w.Flush();
            f.Flush();
            f.Seek(TiffIfdOffsetPosition, SeekOrigin.Begin);
            w.Write(ifd);
            w.Flush();
        }
    }
}
