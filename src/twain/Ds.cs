// TWAIN data source logic for the HP Scanjet 3770 (64-bit). Called from the IL stub (stub.il) through Ds.Entry.
// The scan itself runs out of process: hpscan.exe writes a 16-bit TIFF that this code converts and hands to the host.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using HpCommon;

namespace HpTwain
{
    /// <summary>
    /// The scan settings negotiated with the TWAIN application through capabilities
    /// (resolution, pixel type, units, scan frame ...). Public field names are used by the settings window.
    /// </summary>
    public sealed class Settings
    {
        /// <summary>Horizontal resolution in dpi (ICAP_XRESOLUTION).</summary>
        public int XRes = 300;

        /// <summary>Vertical resolution in dpi (ICAP_YRESOLUTION).</summary>
        public int YRes = 300;

        /// <summary>Pixel type: 1 = gray, 2 = RGB (TWPT_GRAY, TWPT_RGB).</summary>
        public int PixelType = 2;

        /// <summary>Bits per channel on output: 8 or 16 (ICAP_BITDEPTH).</summary>
        public int Bits = 8;

        /// <summary>Transfer mechanism: 0 = native, 2 = memory (TWSX_NATIVE, TWSX_MEMORY).</summary>
        public int Mech = 0;

        /// <summary>Unit of measure: 0 = inches, 1 = centimetres (TWUN_INCHES, TWUN_CENTIMETERS).</summary>
        public int Units = 0;

        /// <summary>Paper size: 0 = none/custom, 1 = A4, 3 = US letter (TWSS_*).</summary>
        public int Size = 0;

        /// <summary>Images the application wants: -1 = as many as available (CAP_XFERCOUNT).</summary>
        public int XferCount = -1;

        /// <summary>Scan frame left edge in millimetres.</summary>
        public double L = 0;

        /// <summary>Scan frame top edge in millimetres.</summary>
        public double T = 0;

        /// <summary>Scan frame right edge in millimetres.</summary>
        public double R = 215.9;

        /// <summary>Scan frame bottom edge in millimetres.</summary>
        public double B = 297.2;

        /// <summary>Whether the progress indicator is shown (CAP_INDICATORS).</summary>
        public bool Indicators = true;

        /// <summary>Returns a shallow copy (all members are value types).</summary>
        public Settings Clone()
        {
            return (Settings)MemberwiseClone();
        }

        /// <summary>Millimetres per application unit.</summary>
        public double UnitMm
        {
            get { return Units == 1 ? 10.0 : 25.4; }
        }

        /// <summary>Selects a paper size and resets the frame to it.</summary>
        /// <param name="sz">TWSS value: 1 = A4, 3 = US letter, anything else = full glass.</param>
        public void SetSize(int sz)
        {
            Size = sz;
            L = 0;
            T = 0;
            if (sz == 1)
            {
                R = 210;
                B = 297;
            }
            else if (sz == 3)
            {
                R = 215.9;
                B = 279.4;
            }
            else
            {
                R = 215.9;
                B = 297.2;
            }
        }
    }

    /// <summary>
    /// The TWAIN data source (DS). All entry points funnel through <see cref="Entry"/> (DS_Entry in twain.h),
    /// which the IL stub calls with the application's triplet: DG (data group), DAT (data argument type),
    /// MSG (message) and a pointer to the triplet's data structure.
    ///
    /// TWAIN states used here (the DSM owns states 1-3, the DS starts at 3):
    ///   1 pre-session, 2 source manager loaded, 3 source manager open (no source yet),
    ///   4 source open (capabilities can be negotiated),
    ///   5 source enabled (UI shown / scan running on the session thread),
    ///   6 transfer ready (image scanned, waiting for the application to transfer it),
    ///   7 transferring (a transfer has started; ends with DAT_PENDINGXFERS / MSG_ENDXFER).
    ///
    /// Capability containers (the TW_CAPABILITY.hContainer handle) come in four shapes:
    ///   TW_ONEVALUE    = ItemType(2) + Item;
    ///   TW_ENUMERATION = ItemType(2) + NumItems(4) + CurrentIndex(4) + DefaultIndex(4) + ItemList;
    ///   TW_ARRAY       = ItemType(2) + NumItems(4) + ItemList;
    ///   TW_RANGE       = ItemType(2) + Min + Max + Step + Default + Current (only read here).
    ///
    /// Memory ownership: handles returned to the application (capability containers, the native DIB, the
    /// memory-transfer buffer when the DS owns it) are allocated here through the DSM's allocator
    /// (or GlobalAlloc as a fallback) and are freed by the APPLICATION. The identity copies of the DS and
    /// application (dsId, appId) are allocated and freed here with AllocHGlobal.
    /// </summary>
    public static class Ds
    {
        // ---- TWAIN constants, names as in twain.h

        // Data groups.
        private const uint DG_CONTROL = 1;
        private const uint DG_IMAGE = 2;

        // Data argument types.
        private const ushort DAT_NULL = 0;
        private const ushort DAT_CAPABILITY = 1;
        private const ushort DAT_EVENT = 2;
        private const ushort DAT_IDENTITY = 3;
        private const ushort DAT_PARENT = 4;
        private const ushort DAT_PENDINGXFERS = 5;
        private const ushort DAT_SETUPMEMXFER = 6;
        private const ushort DAT_STATUS = 8;
        private const ushort DAT_USERINTERFACE = 9;
        private const ushort DAT_XFERGROUP = 10;
        private const ushort DAT_CALLBACK = 0x10;
        private const ushort DAT_CALLBACK2 = 0x12;
        private const ushort DAT_ENTRYPOINT = 0x403;
        private const ushort DAT_IMAGEINFO = 0x101;
        private const ushort DAT_IMAGELAYOUT = 0x102;
        private const ushort DAT_IMAGEMEMXFER = 0x103;
        private const ushort DAT_IMAGENATIVEXFER = 0x104;

        // Messages.
        private const ushort MSG_GET = 1;
        private const ushort MSG_GETCURRENT = 2;
        private const ushort MSG_GETDEFAULT = 3;
        private const ushort MSG_SET = 6;
        private const ushort MSG_RESET = 7;
        private const ushort MSG_QUERYSUPPORT = 8;
        private const ushort MSG_XFERREADY = 0x101;
        private const ushort MSG_CLOSEDSREQ = 0x102;
        private const ushort MSG_OPENDS = 0x401;
        private const ushort MSG_CLOSEDS = 0x402;
        private const ushort MSG_DISABLEDS = 0x501;
        private const ushort MSG_ENABLEDS = 0x502;
        private const ushort MSG_ENABLEDSUIONLY = 0x503;
        private const ushort MSG_PROCESSEVENT = 0x601;
        private const ushort MSG_ENDXFER = 0x701;
        private const ushort MSG_REGISTER_CALLBACK = 0x902;

        // Return codes.
        private const ushort TWRC_SUCCESS = 0;
        private const ushort TWRC_FAILURE = 1;
        private const ushort TWRC_CHECKSTATUS = 2;
        private const ushort TWRC_DSEVENT = 4;
        private const ushort TWRC_NOTDSEVENT = 5;
        private const ushort TWRC_XFERDONE = 6;

        // Condition codes (reported through DAT_STATUS after a TWRC_FAILURE).
        private const ushort TWCC_SUCCESS = 0;
        private const ushort TWCC_BUMMER = 1;
        private const ushort TWCC_LOWMEMORY = 2;
        private const ushort TWCC_MAXCONNECTIONS = 4;
        private const ushort TWCC_OPERATIONERROR = 5;
        private const ushort TWCC_BADPROTOCOL = 9;
        private const ushort TWCC_BADVALUE = 10;
        private const ushort TWCC_SEQERROR = 11;
        private const ushort TWCC_CAPUNSUPPORTED = 13;
        private const ushort TWCC_CAPBADOPERATION = 14;
        private const ushort TWCC_CAPSEQERROR = 15;

        // Item types.
        private const ushort TWTY_INT8 = 0;
        private const ushort TWTY_INT16 = 1;
        private const ushort TWTY_INT32 = 2;
        private const ushort TWTY_UINT8 = 3;
        private const ushort TWTY_UINT16 = 4;
        private const ushort TWTY_UINT32 = 5;
        private const ushort TWTY_BOOL = 6;
        private const ushort TWTY_FIX32 = 7;
        private const ushort TWTY_FRAME = 8;

        // Container types.
        private const ushort TWON_ARRAY = 3;
        private const ushort TWON_ENUMERATION = 4;
        private const ushort TWON_ONEVALUE = 5;
        private const ushort TWON_RANGE = 6;

        // Capabilities supported (CAP_* / ICAP_*).
        private const ushort CAP_XFERCOUNT = 0x0001;
        private const ushort ICAP_COMPRESSION = 0x0100;
        private const ushort ICAP_PIXELTYPE = 0x0101;
        private const ushort ICAP_UNITS = 0x0102;
        private const ushort ICAP_XFERMECH = 0x0103;
        private const ushort CAP_SUPPORTEDCAPS = 0x1005;
        private const ushort CAP_INDICATORS = 0x100B;
        private const ushort CAP_UICONTROLLABLE = 0x100E;
        private const ushort CAP_DEVICEONLINE = 0x100F;
        private const ushort ICAP_PHYSICALWIDTH = 0x1111;
        private const ushort ICAP_PHYSICALHEIGHT = 0x1112;
        private const ushort ICAP_FRAMES = 0x1114;
        private const ushort ICAP_XNATIVERESOLUTION = 0x1116;
        private const ushort ICAP_YNATIVERESOLUTION = 0x1117;
        private const ushort ICAP_XRESOLUTION = 0x1118;
        private const ushort ICAP_YRESOLUTION = 0x1119;
        private const ushort ICAP_PLANARCHUNKY = 0x1120;
        private const ushort ICAP_SUPPORTEDSIZES = 0x1122;
        private const ushort ICAP_BITDEPTH = 0x112B;

        // Glass (maximum scan area) in millimetres.
        private const double GlassW = 215.9;
        private const double GlassH = 297.2;

        // Sizes of the structures written to the application, in bytes.
        private const int TW_IDENTITY_SIZE = 156;
        private const int GMEM_MOVEABLE_ZEROINIT = 0x42; // GMEM_MOVEABLE | GMEM_ZEROINIT

        // ---- fields

        private static readonly object Gate = new object();
        private static readonly ushort[] SupportedCaps =
        {
            CAP_XFERCOUNT, ICAP_COMPRESSION, ICAP_PIXELTYPE, ICAP_UNITS, ICAP_XFERMECH, CAP_SUPPORTEDCAPS,
            CAP_INDICATORS, CAP_UICONTROLLABLE, CAP_DEVICEONLINE, ICAP_PHYSICALWIDTH, ICAP_PHYSICALHEIGHT, ICAP_FRAMES,
            ICAP_XNATIVERESOLUTION, ICAP_YNATIVERESOLUTION, ICAP_XRESOLUTION, ICAP_YRESOLUTION,
            ICAP_PLANARCHUNKY, ICAP_SUPPORTEDSIZES, ICAP_BITDEPTH
        };

        private static readonly Queue<ushort> _events = new Queue<ushort>();

        /// <summary>Folder of this assembly (where hpscan.exe and the data live).</summary>
        public static string HomeDir;

        // The TWAIN state, 3..7 (see the class comment), and the condition code reported by DAT_STATUS.
        private static int _state = 3;
        private static ushort _conditionCode = 0;

        private static Settings _settings = new Settings();

        // Copies of the TW_IDENTITY structures of this source and of the application, used as origin/destination
        // of callbacks and DSM notifications.
        private static IntPtr _dsId = IntPtr.Zero;
        private static IntPtr _appId = IntPtr.Zero;

        // DSM entry point and memory functions, supplied by DAT_ENTRYPOINT (TWAIN 2.x); null for a 1.x DSM.
        private static DsmEntryD _dsmEntry;
        private static MemAllocD _dsmAlloc;
        private static MemFreeD _dsmFree;
        private static MemLockD _dsmLock;
        private static MemUnlockD _dsmUnlock;

        // Application callback registered with DAT_CALLBACK; used instead of the Windows message loop.
        private static DsmEntryD _callback;

        // Scan state.
        private static Job _job;
        private static Img _img;
        private static bool _xferStarted;
        private static bool _xferDone;
        private static int _nextRow;
        private static Thread _uiThread;
        private static volatile bool _disabling;

        // ---- native types

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate ushort DsmEntryD(IntPtr origin, IntPtr dest, uint dg, ushort dat, ushort msg, IntPtr data);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr MemAllocD(uint size);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void MemFreeD(IntPtr handle);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr MemLockD(IntPtr handle);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void MemUnlockD(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr handle);

        /// <summary>Capability descriptor: what the application sees for one capability.</summary>
        private sealed class CapDesc
        {
            public ushort Type;
            public bool ReadOnly;
            public bool IsArray;
            public double[] Items;
            public double Cur;
            public double Def;
        }

        // ---- construction and public helpers

        static Ds()
        {
            try
            {
                HomeDir = Path.GetDirectoryName(typeof(Ds).Assembly.Location);
            }
            catch
            {
                HomeDir = ".";
            }

            Env.HomeDir = HomeDir;
            Env.LogSink = Log;
        }

        /// <summary>Converts the negotiated settings into the spec passed to hpscan.exe.</summary>
        /// <param name="s">The settings.</param>
        /// <returns>The scan spec (always 16-bit; reduced to the output depth when the image is read).</returns>
        public static ScanSpec ToSpec(Settings s)
        {
            int[] dp = Dpi.Snap(s.XRes, s.YRes);
            return new ScanSpec
            {
                XDpi = dp[0],
                YDpi = dp[1],
                Gray = s.PixelType == 1,
                Bits = 16,
                X = s.L,
                Y = s.T,
                W = s.R - s.L,
                H = s.B - s.T
            };
        }

        /// <summary>Appends a line to twain.log in the local app data folder (restarted at about 500 KB).</summary>
        /// <param name="m">The message.</param>
        public static void Log(string m)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "hpscan");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "twain.log");
                if (File.Exists(file) && new FileInfo(file).Length > 500000)
                {
                    File.Delete(file);
                }

                File.AppendAllText(file, DateTime.Now.ToString("HH:mm:ss.fff") + " " + m + "\r\n");
            }
            catch
            {
            }
        }

        /// <summary>Returns a copy of the current settings (used by the settings window).</summary>
        public static Settings Snapshot()
        {
            lock (Gate)
            {
                return _settings.Clone();
            }
        }

        /// <summary>Stores the values the settings window may change back into the current settings.</summary>
        /// <param name="s">The edited settings.</param>
        public static void Store(Settings s)
        {
            lock (Gate)
            {
                _settings.XRes = s.XRes;
                _settings.YRes = s.YRes;
                _settings.PixelType = s.PixelType;
                _settings.Bits = s.Bits;
                _settings.Size = s.Size;
                _settings.L = s.L;
                _settings.T = s.T;
                _settings.R = s.R;
                _settings.B = s.B;
            }
        }

        /// <summary>Starts the out-of-process scan with the current settings.</summary>
        /// <returns>The running job.</returns>
        public static Job StartJob()
        {
            lock (Gate)
            {
                _job = Job.Start(ToSpec(_settings.Clone()));
                return _job;
            }
        }

        // ---- memory helpers
        // Handles given to the application come from the DSM allocator when it was supplied; the application frees them
        // through the DSM, so they must not be freed here.

        private static IntPtr Alloc(int bytes)
        {
            if (_dsmAlloc != null)
            {
                IntPtr handle = _dsmAlloc((uint)bytes);
                if (handle != IntPtr.Zero)
                {
                    return handle;
                }
            }

            return GlobalAlloc(GMEM_MOVEABLE_ZEROINIT, (UIntPtr)(uint)bytes);
        }

        private static IntPtr LockHandle(IntPtr handle)
        {
            return _dsmLock != null ? _dsmLock(handle) : GlobalLock(handle);
        }

        private static void UnlockHandle(IntPtr handle)
        {
            if (_dsmUnlock != null)
            {
                _dsmUnlock(handle);
            }
            else
            {
                GlobalUnlock(handle);
            }
        }

        private static ushort Fail(ushort conditionCode)
        {
            _conditionCode = conditionCode;
            return TWRC_FAILURE;
        }

        private static ushort Ok()
        {
            return TWRC_SUCCESS;
        }

        private static void WriteInt16(IntPtr p, int offset, int value)
        {
            Marshal.WriteInt16(p, offset, unchecked((short)value));
        }

        // TW_FIX32 is a signed 16-bit whole part followed by an unsigned 16-bit fraction (in 1/65536).
        private static double ReadFix(IntPtr p, int offset)
        {
            return (double)Marshal.ReadInt16(p, offset) + (double)(ushort)Marshal.ReadInt16(p, offset + 2) / 65536.0;
        }

        private static void WriteFix(IntPtr p, int offset, double value)
        {
            int fixedValue = (int)Math.Floor(value * 65536.0 + 0.5);
            WriteInt16(p, offset, (short)(fixedValue >> 16));
            WriteInt16(p, offset + 2, (short)(fixedValue & 0xFFFF));
        }

        // Size in bytes of one item of the given TWTY_ type.
        private static int ItemSize(ushort type)
        {
            switch (type)
            {
                case TWTY_INT8:
                case TWTY_UINT8:
                    return 1;
                case TWTY_INT16:
                case TWTY_UINT16:
                case TWTY_BOOL:
                    return 2;
                case TWTY_FRAME:
                    return 16;
                default:
                    return 4;
            }
        }

        private static double ReadItem(IntPtr p, int offset, ushort type)
        {
            switch (type)
            {
                case TWTY_INT8:
                    return (sbyte)Marshal.ReadByte(p, offset);
                case TWTY_UINT8:
                    return Marshal.ReadByte(p, offset);
                case TWTY_INT16:
                    return Marshal.ReadInt16(p, offset);
                case TWTY_UINT16:
                case TWTY_BOOL:
                    return (ushort)Marshal.ReadInt16(p, offset);
                case TWTY_INT32:
                    return Marshal.ReadInt32(p, offset);
                case TWTY_UINT32:
                    return (uint)Marshal.ReadInt32(p, offset);
                case TWTY_FIX32:
                    return ReadFix(p, offset);
            }

            return 0;
        }

        private static void WriteItem(IntPtr p, int offset, ushort type, double value)
        {
            switch (type)
            {
                case TWTY_INT8:
                case TWTY_UINT8:
                    Marshal.WriteByte(p, offset, (byte)(int)value);
                    break;
                case TWTY_INT16:
                case TWTY_UINT16:
                case TWTY_BOOL:
                    WriteInt16(p, offset, (short)(int)value);
                    break;
                case TWTY_INT32:
                case TWTY_UINT32:
                    Marshal.WriteInt32(p, offset, (int)(long)value);
                    break;
                case TWTY_FIX32:
                    WriteFix(p, offset, value);
                    break;
            }
        }

        // Writes a fixed-size zero-padded ASCII string field (TW_STR32 and friends).
        private static void WriteString(IntPtr p, int offset, string text, int max)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            for (int i = 0; i < max; i++)
            {
                Marshal.WriteByte(p, offset + i, i < bytes.Length && i < max - 1 ? bytes[i] : (byte)0);
            }
        }

        // ---- entry

        /// <summary>
        /// DS_Entry: the single entry point of the data source, called by the DSM (via the IL stub).
        /// Calls are serialised; any exception becomes TWRC_FAILURE with TWCC_BUMMER.
        /// </summary>
        /// <param name="origin">TW_IDENTITY of the calling application.</param>
        /// <param name="dg">Data group.</param>
        /// <param name="dat">Data argument type.</param>
        /// <param name="msg">Message.</param>
        /// <param name="data">Pointer to the triplet's data structure.</param>
        /// <returns>A TWRC_ return code.</returns>
        public static ushort Entry(IntPtr origin, uint dg, ushort dat, ushort msg, IntPtr data)
        {
            lock (Gate)
            {
                try
                {
                    ushort rc = Dispatch(origin, dg, dat, msg, data);
                    Log("dg=" + dg + " dat=0x" + dat.ToString("X") + " msg=0x" + msg.ToString("X") + " -> rc=" + rc
                        + " state=" + _state + (rc == 1 ? " cc=" + _conditionCode : ""));
                    return rc;
                }
                catch (Exception x)
                {
                    Log("EXCEPTION " + x);
                    _conditionCode = TWCC_BUMMER;
                    return TWRC_FAILURE;
                }
            }
        }

        private static ushort Dispatch(IntPtr origin, uint dg, ushort dat, ushort msg, IntPtr data)
        {
            if (dg == DG_CONTROL)
            {
                switch (dat)
                {
                    case DAT_IDENTITY:
                        return Identity(origin, msg, data);
                    case DAT_STATUS:
                        if (msg != MSG_GET)
                        {
                            return Fail(TWCC_BADPROTOCOL);
                        }

                        // TW_STATUS: ConditionCode, Data. Reading the status clears it.
                        WriteInt16(data, 0, (short)_conditionCode);
                        WriteInt16(data, 2, 0);
                        _conditionCode = TWCC_SUCCESS;
                        return Ok();
                    case DAT_CAPABILITY:
                        return Capability(msg, data);
                    case DAT_USERINTERFACE:
                        return UserInterface(msg, data);
                    case DAT_EVENT:
                        return Event(msg, data);
                    case DAT_PENDINGXFERS:
                        return Pending(msg, data);
                    case DAT_SETUPMEMXFER:
                        if (msg != MSG_GET)
                        {
                            return Fail(TWCC_BADPROTOCOL);
                        }

                        if (_state < 4)
                        {
                            return Fail(TWCC_SEQERROR);
                        }

                        // TW_SETUPMEMXFER: MinBufSize, MaxBufSize, Preferred.
                        Marshal.WriteInt32(data, 0, 65536);
                        Marshal.WriteInt32(data, 4, 4 << 20);
                        Marshal.WriteInt32(data, 8, 256 << 10);
                        return Ok();
                    case DAT_XFERGROUP:
                        if (_state < 4 || _state > 6)
                        {
                            return Fail(TWCC_SEQERROR);
                        }

                        if (msg == MSG_GET)
                        {
                            Marshal.WriteInt32(data, 0, (int)DG_IMAGE);
                            return Ok();
                        }

                        if (msg == MSG_SET)
                        {
                            return (uint)Marshal.ReadInt32(data, 0) == DG_IMAGE ? Ok() : Fail(TWCC_BADVALUE);
                        }

                        return Fail(TWCC_BADPROTOCOL);
                    case DAT_ENTRYPOINT:
                        if (msg != MSG_SET)
                        {
                            return Fail(TWCC_BADPROTOCOL);
                        }

                        SetEntryPoint(data);
                        return Ok();
                    case DAT_CALLBACK:
                    case DAT_CALLBACK2:
                        if (msg != MSG_REGISTER_CALLBACK)
                        {
                            return Fail(TWCC_BADPROTOCOL);
                        }

                        IntPtr proc = Marshal.ReadIntPtr(data, 0);
                        _callback = proc == IntPtr.Zero
                            ? null
                            : (DsmEntryD)Marshal.GetDelegateForFunctionPointer(proc, typeof(DsmEntryD));
                        return Ok();
                    case DAT_PARENT:
                    case DAT_NULL:
                        return Ok();
                    default:
                        return Fail(TWCC_BADPROTOCOL);
                }
            }

            if (dg == DG_IMAGE)
            {
                switch (dat)
                {
                    case DAT_IMAGEINFO:
                        return ImageInfo(msg, data);
                    case DAT_IMAGELAYOUT:
                        return ImageLayout(msg, data);
                    case DAT_IMAGENATIVEXFER:
                        return NativeXfer(msg, data);
                    case DAT_IMAGEMEMXFER:
                        return MemXfer(msg, data);
                    default:
                        return Fail(TWCC_BADPROTOCOL);
                }
            }

            return Fail(TWCC_BADPROTOCOL);
        }

        // DAT_ENTRYPOINT: TW_ENTRYPOINT (pack 2) = Size(4), DSM_Entry(8), MemAllocate(8), MemFree(8), MemLock(8),
        // MemUnlock(8), so the pointers sit at offsets 4, 12, 20, 28 and 36.
        private static void SetEntryPoint(IntPtr data)
        {
            _dsmEntry = (DsmEntryD)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(data, 4), typeof(DsmEntryD));
            _dsmAlloc = (MemAllocD)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(data, 12), typeof(MemAllocD));
            _dsmFree = (MemFreeD)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(data, 20), typeof(MemFreeD));
            _dsmLock = (MemLockD)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(data, 28), typeof(MemLockD));
            _dsmUnlock = (MemUnlockD)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(data, 36), typeof(MemUnlockD));
        }

        // DAT_IDENTITY. MSG_OPENDS moves state 3 -> 4, MSG_CLOSEDS moves it back to 3.
        private static ushort Identity(IntPtr origin, ushort msg, IntPtr data)
        {
            switch (msg)
            {
                case MSG_GET:
                    // TW_IDENTITY (pack 2): Id@0 Version@4(42) ProtoMaj@46 ProtoMin@48 Groups@50 Manufacturer@54 Family@88 Product@122
                    // Version: MajorNum 1, MinorNum 0, Language 13 (TWLG_ENGLISH_USA), Country 1 (TWCY_USA).
                    WriteInt16(data, 4, 1);
                    WriteInt16(data, 6, 0);
                    WriteInt16(data, 8, 13);
                    WriteInt16(data, 10, 1);
                    WriteString(data, 12, "1.0 hpscan", 34);
                    // Protocol 2.4; Groups = DG_CONTROL | DG_IMAGE | DF_DS2 (0x10000000).
                    WriteInt16(data, 46, 2);
                    WriteInt16(data, 48, 4);
                    Marshal.WriteInt32(data, 50, 0x10000003);
                    WriteString(data, 54, "hpscan", 34);
                    WriteString(data, 88, "HP Scanjet", 34);
                    WriteString(data, 122, "HP Scanjet 3770 (hpscan)", 34);
                    return Ok();
                case MSG_OPENDS:
                    if (_state != 3)
                    {
                        return Fail(TWCC_MAXCONNECTIONS);
                    }

                    // Keep private copies of both identities: the DS passes them as origin/destination of notifications.
                    _dsId = Marshal.AllocHGlobal(TW_IDENTITY_SIZE);
                    _appId = Marshal.AllocHGlobal(TW_IDENTITY_SIZE);
                    for (int i = 0; i < TW_IDENTITY_SIZE; i++)
                    {
                        Marshal.WriteByte(_dsId, i, Marshal.ReadByte(data, i));
                        Marshal.WriteByte(_appId, i, origin == IntPtr.Zero ? (byte)0 : Marshal.ReadByte(origin, i));
                    }

                    _settings = new Settings();
                    _state = 4;
                    return Ok();
                case MSG_CLOSEDS:
                    if (_state > 4)
                    {
                        return Fail(TWCC_SEQERROR);
                    }

                    ResetAll();
                    _state = 3;
                    return Ok();
                default:
                    return Fail(TWCC_BADPROTOCOL);
            }
        }

        // Drops everything belonging to the open session (job, image, DSM functions, identity copies).
        private static void ResetAll()
        {
            if (_job != null)
            {
                _job.Cancel();
                _job.Cleanup();
                _job = null;
            }

            if (_img != null)
            {
                _img.Dispose();
                _img = null;
            }

            _xferStarted = false;
            _xferDone = false;
            _events.Clear();
            _dsmEntry = null;
            _dsmAlloc = null;
            _dsmFree = null;
            _dsmLock = null;
            _dsmUnlock = null;
            _callback = null;
            if (_dsId != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_dsId);
                _dsId = IntPtr.Zero;
            }

            if (_appId != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_appId);
                _appId = IntPtr.Zero;
            }
        }

        // ---- capabilities

        private static double[] ToDoubles(int[] values)
        {
            double[] result = new double[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                result[i] = values[i];
            }

            return result;
        }

        // Describes one capability (allowed values, current, default) from the current settings; null if unsupported.
        private static CapDesc Describe(ushort cap)
        {
            CapDesc c = new CapDesc { Type = TWTY_UINT16 };
            switch (cap)
            {
                case CAP_XFERCOUNT:
                    c.Type = TWTY_INT16;
                    c.Items = new double[] { -1, 1 };
                    c.Cur = _settings.XferCount;
                    c.Def = -1;
                    break;
                case ICAP_COMPRESSION:
                    c.Items = new double[] { 0 };
                    c.Cur = 0;
                    c.Def = 0;
                    c.ReadOnly = true;
                    break;
                case ICAP_PIXELTYPE:
                    c.Items = new double[] { 2, 1 };
                    c.Cur = _settings.PixelType;
                    c.Def = 2;
                    break;
                case ICAP_UNITS:
                    c.Items = new double[] { 0, 1 };
                    c.Cur = _settings.Units;
                    c.Def = 0;
                    break;
                case ICAP_XFERMECH:
                    c.Items = new double[] { 0, 2 };
                    c.Cur = _settings.Mech;
                    c.Def = 0;
                    break;
                case CAP_INDICATORS:
                    c.Type = TWTY_BOOL;
                    c.Items = new double[] { 1, 0 };
                    c.Cur = _settings.Indicators ? 1 : 0;
                    c.Def = 1;
                    break;
                case CAP_UICONTROLLABLE:
                case CAP_DEVICEONLINE:
                    c.Type = TWTY_BOOL;
                    c.Items = new double[] { 1 };
                    c.Cur = 1;
                    c.Def = 1;
                    c.ReadOnly = true;
                    break;
                case ICAP_PLANARCHUNKY:
                    c.Items = new double[] { 0 };
                    c.Cur = 0;
                    c.Def = 0;
                    c.ReadOnly = true;
                    break;
                case ICAP_BITDEPTH:
                    c.Items = new double[] { 8, 16 };
                    c.Cur = _settings.Bits;
                    c.Def = 8;
                    break;
                case ICAP_XRESOLUTION:
                    c.Type = TWTY_FIX32;
                    c.Items = ToDoubles(Dpi.XList);
                    c.Def = 300;
                    c.Cur = Dpi.SnapAxis(_settings.XRes, Dpi.XList);
                    break;
                case ICAP_YRESOLUTION:
                    c.Type = TWTY_FIX32;
                    c.Items = ToDoubles(Dpi.YList);
                    c.Def = 300;
                    c.Cur = Dpi.SnapAxis(_settings.YRes, Dpi.YList);
                    break;
                case ICAP_XNATIVERESOLUTION:
                    c.Type = TWTY_FIX32;
                    c.Items = new double[] { 1200 };
                    c.Cur = 1200;
                    c.Def = 1200;
                    c.ReadOnly = true;
                    break;
                case ICAP_YNATIVERESOLUTION:
                    c.Type = TWTY_FIX32;
                    c.Items = new double[] { 2400 };
                    c.Cur = 2400;
                    c.Def = 2400;
                    c.ReadOnly = true;
                    break;
                case ICAP_PHYSICALWIDTH:
                    c.Type = TWTY_FIX32;
                    c.Items = new double[] { GlassW / _settings.UnitMm };
                    c.Cur = c.Def = c.Items[0];
                    c.ReadOnly = true;
                    break;
                case ICAP_PHYSICALHEIGHT:
                    c.Type = TWTY_FIX32;
                    c.Items = new double[] { GlassH / _settings.UnitMm };
                    c.Cur = c.Def = c.Items[0];
                    c.ReadOnly = true;
                    break;
                case ICAP_SUPPORTEDSIZES:
                    c.Items = new double[] { 0, 1, 3 };
                    c.Cur = _settings.Size;
                    c.Def = 0;
                    break;
                case CAP_SUPPORTEDCAPS:
                    c.IsArray = true;
                    c.Items = new double[SupportedCaps.Length];
                    for (int i = 0; i < SupportedCaps.Length; i++)
                    {
                        c.Items[i] = SupportedCaps[i];
                    }

                    c.ReadOnly = true;
                    break;
                default:
                    return null;
            }

            return c;
        }

        // Applies a value from MSG_SET to the settings; false if it is not one of the allowed values.
        private static bool Apply(ushort cap, double value)
        {
            int v = (int)Math.Round(value);
            CapDesc c = Describe(cap);
            if (c == null || c.ReadOnly)
            {
                return false;
            }

            if (Array.IndexOf(c.Items, (double)v) < 0)
            {
                return false;
            }

            switch (cap)
            {
                case CAP_XFERCOUNT:
                    _settings.XferCount = v;
                    break;
                case ICAP_PIXELTYPE:
                    _settings.PixelType = v;
                    break;
                case ICAP_UNITS:
                    _settings.Units = v;
                    break;
                case ICAP_XFERMECH:
                    _settings.Mech = v;
                    break;
                case CAP_INDICATORS:
                    _settings.Indicators = v != 0;
                    break;
                case ICAP_BITDEPTH:
                    _settings.Bits = v;
                    break;
                case ICAP_XRESOLUTION:
                    _settings.XRes = v;
                    break;
                case ICAP_YRESOLUTION:
                    _settings.YRes = v;
                    break;
                case ICAP_SUPPORTEDSIZES:
                    _settings.SetSize(v);
                    break;
                default:
                    return false;
            }

            return true;
        }

        // MSG_RESET: back to the default value.
        private static void ResetCap(ushort cap)
        {
            switch (cap)
            {
                case CAP_XFERCOUNT:
                    _settings.XferCount = -1;
                    break;
                case ICAP_PIXELTYPE:
                    _settings.PixelType = 2;
                    break;
                case ICAP_UNITS:
                    _settings.Units = 0;
                    break;
                case ICAP_XFERMECH:
                    _settings.Mech = 0;
                    break;
                case CAP_INDICATORS:
                    _settings.Indicators = true;
                    break;
                case ICAP_BITDEPTH:
                    _settings.Bits = 8;
                    break;
                case ICAP_XRESOLUTION:
                    _settings.XRes = 300;
                    break;
                case ICAP_YRESOLUTION:
                    _settings.YRes = 300;
                    break;
                case ICAP_SUPPORTEDSIZES:
                case ICAP_FRAMES:
                    _settings.SetSize(0);
                    break;
            }
        }

        // Builds a capability container in a new handle (owned by the application afterwards).
        // which: 0 = MSG_GET (enumeration or array), 1 = current (one value), 2 = default (one value).
        private static IntPtr BuildContainer(CapDesc c, int which, out ushort containerType)
        {
            int itemSize = ItemSize(c.Type);
            IntPtr handle;
            IntPtr p;
            if (which != 0)
            {
                // TW_ONEVALUE: ItemType(2) + Item.
                handle = Alloc(6);
                p = LockHandle(handle);
                WriteInt16(p, 0, (short)c.Type);
                Marshal.WriteInt32(p, 2, 0);
                containerType = TWON_ONEVALUE;
                WriteItem(p, 2, c.Type, which == 1 ? c.Cur : c.Def);
            }
            else if (c.IsArray)
            {
                // TW_ARRAY: ItemType(2) + NumItems(4) + ItemList.
                handle = Alloc(6 + c.Items.Length * itemSize);
                p = LockHandle(handle);
                containerType = TWON_ARRAY;
                WriteInt16(p, 0, (short)c.Type);
                Marshal.WriteInt32(p, 2, c.Items.Length);
                for (int i = 0; i < c.Items.Length; i++)
                {
                    WriteItem(p, 6 + i * itemSize, c.Type, c.Items[i]);
                }
            }
            else
            {
                // TW_ENUMERATION: ItemType(2) + NumItems(4) + CurrentIndex(4) + DefaultIndex(4) + ItemList.
                handle = Alloc(14 + c.Items.Length * itemSize);
                p = LockHandle(handle);
                containerType = TWON_ENUMERATION;
                WriteInt16(p, 0, (short)c.Type);
                Marshal.WriteInt32(p, 2, c.Items.Length);
                int currentIndex = Math.Max(0, Array.IndexOf(c.Items, c.Cur));
                int defaultIndex = Math.Max(0, Array.IndexOf(c.Items, c.Def));
                Marshal.WriteInt32(p, 6, currentIndex);
                Marshal.WriteInt32(p, 10, defaultIndex);
                for (int i = 0; i < c.Items.Length; i++)
                {
                    WriteItem(p, 14 + i * itemSize, c.Type, c.Items[i]);
                }
            }

            UnlockHandle(handle);
            return handle;
        }

        // TW_FRAME = four TW_FIX32: Left, Top, Right, Bottom (in application units).
        private static void WriteFrame(IntPtr p, int offset, double l, double t, double r, double b, double unitMm)
        {
            WriteFix(p, offset, l / unitMm);
            WriteFix(p, offset + 4, t / unitMm);
            WriteFix(p, offset + 8, r / unitMm);
            WriteFix(p, offset + 12, b / unitMm);
        }

        // ICAP_FRAMES container; which as in BuildContainer (0 = enumeration with one frame, else one value).
        private static IntPtr BuildFrame(int which, out ushort containerType)
        {
            double unitMm = _settings.UnitMm;
            Settings src = which == 2 ? new Settings() : _settings;
            IntPtr handle;
            IntPtr p;
            if (which == 0)
            {
                handle = Alloc(14 + 16);
                p = LockHandle(handle);
                containerType = TWON_ENUMERATION;
                WriteInt16(p, 0, TWTY_FRAME);
                Marshal.WriteInt32(p, 2, 1);
                Marshal.WriteInt32(p, 6, 0);
                Marshal.WriteInt32(p, 10, 0);
                WriteFrame(p, 14, src.L, src.T, src.R, src.B, unitMm);
            }
            else
            {
                handle = Alloc(2 + 16);
                p = LockHandle(handle);
                containerType = TWON_ONEVALUE;
                WriteInt16(p, 0, TWTY_FRAME);
                WriteFrame(p, 2, src.L, src.T, src.R, src.B, unitMm);
            }

            UnlockHandle(handle);
            return handle;
        }

        // Reads a TW_FRAME, converts to millimetres and clips to the glass; false if it is outside or too small.
        private static bool ReadFrame(IntPtr p, int offset, out double l, out double t, out double r, out double b)
        {
            double unitMm = _settings.UnitMm;
            l = ReadFix(p, offset) * unitMm;
            t = ReadFix(p, offset + 4) * unitMm;
            r = ReadFix(p, offset + 8) * unitMm;
            b = ReadFix(p, offset + 12) * unitMm;
            const double Tolerance = 0.01;
            if (l < -Tolerance || t < -Tolerance || r > GlassW + Tolerance || b > GlassH + Tolerance || r - l < 1 || b - t < 1)
            {
                return false;
            }

            l = Math.Max(0, l);
            t = Math.Max(0, t);
            r = Math.Min(GlassW, r);
            b = Math.Min(GlassH, b);
            return true;
        }

        // DAT_CAPABILITY (TW_CAPABILITY: Cap(2), ConType(2), hContainer(8 on x64, at offset 4)).
        private static ushort Capability(ushort msg, IntPtr data)
        {
            if (_state < 4 || _state > 7)
            {
                return Fail(TWCC_SEQERROR);
            }

            ushort cap = (ushort)Marshal.ReadInt16(data, 0);
            bool isFrame = cap == ICAP_FRAMES;
            CapDesc c = isFrame ? null : Describe(cap);
            if (c == null && !isFrame)
            {
                return Fail(TWCC_CAPUNSUPPORTED);
            }

            ushort containerType;
            switch (msg)
            {
                case MSG_GET:
                case MSG_GETCURRENT:
                case MSG_GETDEFAULT:
                {
                    int which = msg == MSG_GET ? 0 : msg == MSG_GETCURRENT ? 1 : 2;
                    IntPtr handle = isFrame ? BuildFrame(which, out containerType) : BuildContainer(c, which, out containerType);
                    WriteInt16(data, 2, (short)containerType);
                    Marshal.WriteIntPtr(data, 4, handle);
                    return Ok();
                }
                case MSG_QUERYSUPPORT:
                {
                    // Bit mask of supported operations: 0x1F = GET|SET|GETCURRENT|GETDEFAULT|RESET, 0x0D = read only (GET|GETCURRENT|GETDEFAULT).
                    IntPtr handle = Alloc(6);
                    IntPtr p = LockHandle(handle);
                    WriteInt16(p, 0, TWTY_UINT32);
                    Marshal.WriteInt32(p, 2, isFrame || !c.ReadOnly ? 0x1F : 0x0D);
                    UnlockHandle(handle);
                    WriteInt16(data, 2, TWON_ONEVALUE);
                    Marshal.WriteIntPtr(data, 4, handle);
                    return Ok();
                }
                case MSG_RESET:
                {
                    if (_state != 4)
                    {
                        return Fail(TWCC_CAPSEQERROR);
                    }

                    if (c != null && c.ReadOnly)
                    {
                        return Fail(TWCC_CAPBADOPERATION);
                    }

                    ResetCap(cap);
                    IntPtr handle = isFrame ? BuildFrame(1, out containerType) : BuildContainer(Describe(cap), 1, out containerType);
                    WriteInt16(data, 2, (short)containerType);
                    Marshal.WriteIntPtr(data, 4, handle);
                    return Ok();
                }
                case MSG_SET:
                {
                    if (_state != 4)
                    {
                        return Fail(TWCC_CAPSEQERROR);
                    }

                    if (c != null && c.ReadOnly)
                    {
                        return Fail(TWCC_CAPBADOPERATION);
                    }

                    ushort conType = (ushort)Marshal.ReadInt16(data, 2);
                    IntPtr handle = Marshal.ReadIntPtr(data, 4);
                    if (handle == IntPtr.Zero)
                    {
                        return Fail(TWCC_BADVALUE);
                    }

                    // The application owns the container handle; only lock/unlock it here.
                    IntPtr p = LockHandle(handle);
                    try
                    {
                        ushort itemType = (ushort)Marshal.ReadInt16(p, 0);
                        if (isFrame)
                        {
                            if (itemType != TWTY_FRAME)
                            {
                                return Fail(TWCC_BADVALUE);
                            }

                            // One frame: take it (ONEVALUE) or the current one of the enumeration.
                            int offset = conType == TWON_ONEVALUE
                                ? 2
                                : conType == TWON_ENUMERATION ? 14 + Marshal.ReadInt32(p, 6) * 16 : -1;
                            double l;
                            double t;
                            double r;
                            double b;
                            if (offset < 0 || !ReadFrame(p, offset, out l, out t, out r, out b))
                            {
                                return Fail(TWCC_BADVALUE);
                            }

                            _settings.L = l;
                            _settings.T = t;
                            _settings.R = r;
                            _settings.B = b;
                            _settings.Size = 0;
                            return Ok();
                        }

                        int itemSize = ItemSize(itemType);
                        double value;
                        if (conType == TWON_ONEVALUE)
                        {
                            value = ReadItem(p, 2, itemType);
                        }
                        else if (conType == TWON_ENUMERATION)
                        {
                            // Item at CurrentIndex of the list that starts after the 14 byte header.
                            value = ReadItem(p, 14 + Marshal.ReadInt32(p, 6) * itemSize, itemType);
                        }
                        else if (conType == TWON_RANGE)
                        {
                            // TW_RANGE: ItemType(2) MinValue(4) MaxValue(4) StepSize(4) DefaultValue(4) CurrentValue(4).
                            value = ReadItem(p, 18, itemType);
                        }
                        else
                        {
                            return Fail(TWCC_BADVALUE);
                        }

                        // Resolutions are snapped to the nearest supported one; the caller is told with TWRC_CHECKSTATUS.
                        bool snapped = false;
                        if (cap == ICAP_XRESOLUTION || cap == ICAP_YRESOLUTION)
                        {
                            double snappedValue = Dpi.SnapAxis(value, cap == ICAP_XRESOLUTION ? Dpi.XList : Dpi.YList);
                            snapped = snappedValue != value;
                            value = snappedValue;
                        }

                        if (!Apply(cap, value))
                        {
                            return Fail(TWCC_BADVALUE);
                        }

                        return snapped ? TWRC_CHECKSTATUS : Ok();
                    }
                    finally
                    {
                        UnlockHandle(handle);
                    }
                }
                default:
                    return Fail(TWCC_BADPROTOCOL);
            }
        }

        // DAT_IMAGELAYOUT: TW_IMAGELAYOUT = Frame(16) DocumentNumber(4) PageNumber(4) FrameNumber(4).
        private static ushort ImageLayout(ushort msg, IntPtr data)
        {
            if (_state < 4 || _state > 6)
            {
                return Fail(TWCC_SEQERROR);
            }

            switch (msg)
            {
                case MSG_RESET:
                    _settings.SetSize(0);
                    goto case MSG_GET;
                case MSG_GET:
                case MSG_GETDEFAULT:
                {
                    Settings s = msg == MSG_GETDEFAULT ? new Settings() : _settings;
                    WriteFrame(data, 0, s.L, s.T, s.R, s.B, _settings.UnitMm);
                    Marshal.WriteInt32(data, 16, 1);
                    Marshal.WriteInt32(data, 20, 1);
                    Marshal.WriteInt32(data, 24, 1);
                    return Ok();
                }
                case MSG_SET:
                {
                    if (_state != 4)
                    {
                        return Fail(TWCC_SEQERROR);
                    }

                    double l;
                    double t;
                    double r;
                    double b;
                    if (!ReadFrame(data, 0, out l, out t, out r, out b))
                    {
                        return Fail(TWCC_BADVALUE);
                    }

                    _settings.L = l;
                    _settings.T = t;
                    _settings.R = r;
                    _settings.B = b;
                    _settings.Size = 0;
                    return Ok();
                }
            }

            return Fail(TWCC_BADPROTOCOL);
        }

        // ---- user interface / events / scanning

        // DAT_USERINTERFACE. MSG_ENABLEDS(UIONLY) moves state 4 -> 5 and starts the scan session thread;
        // MSG_DISABLEDS cancels it and returns to state 4.
        private static ushort UserInterface(ushort msg, IntPtr data)
        {
            if (msg == MSG_ENABLEDS || msg == MSG_ENABLEDSUIONLY)
            {
                if (_state != 4)
                {
                    return Fail(TWCC_SEQERROR);
                }

                bool uiOnly = msg == MSG_ENABLEDSUIONLY;

                // TW_USERINTERFACE: ShowUI(2), ModalUI(2), hParent. ShowUI is on at the start.
                bool showUi = Marshal.ReadInt16(data, 0) != 0 || uiOnly;
                _xferStarted = false;
                _xferDone = false;
                _disabling = false;
                _events.Clear();
                _state = 5;
                bool indicators = _settings.Indicators;
                _uiThread = new Thread(() => RunSession(showUi, uiOnly, indicators));
                _uiThread.SetApartmentState(ApartmentState.STA);
                _uiThread.IsBackground = true;
                _uiThread.Start();
                return Ok();
            }

            if (msg == MSG_DISABLEDS)
            {
                if (_state != 5)
                {
                    return Fail(TWCC_SEQERROR);
                }

                _disabling = true;
                Job running = _job;
                if (running != null)
                {
                    running.Cancel();
                }

                UiForm form = UiForm.Current;
                if (form != null)
                {
                    form.CloseFromOutside();
                }

                if (_job != null)
                {
                    _job.Cleanup();
                    _job = null;
                }

                _state = 4;
                return Ok();
            }

            return Fail(TWCC_BADPROTOCOL);
        }

        // Runs on its own STA thread: shows the window or scans without one, then tells the application
        // (MSG_XFERREADY moves state 5 -> 6, MSG_CLOSEDSREQ asks it to disable the source).
        private static void RunSession(bool showUi, bool uiOnly, bool indicators)
        {
            int result; // 0 ok, 1 cancelled, 2 failed
            try
            {
                if (showUi || indicators)
                {
                    UiForm form = new UiForm(showUi, uiOnly);
                    System.Windows.Forms.Application.Run(form);
                    result = form.Result;
                }
                else
                {
                    Job running = StartJob();
                    while (!running.Finished && !_disabling)
                    {
                        Thread.Sleep(100);
                    }

                    result = running.Ok ? 0 : 2;
                }
            }
            catch (Exception x)
            {
                Log("session error " + x);
                result = 2;
            }

            if (_disabling)
            {
                return;
            }

            if (uiOnly)
            {
                Notify(MSG_CLOSEDSREQ);
                return;
            }

            bool ready = false;
            lock (Gate)
            {
                if (_disabling || _state != 5)
                {
                    return;
                }

                if (result == 0 && _job != null && _job.Ok)
                {
                    _state = 6;
                    ready = true;
                }
            }

            Notify(ready ? MSG_XFERREADY : MSG_CLOSEDSREQ);
        }

        // Tells the application about an event: through its registered callback or the DSM entry point when there is
        // one (TWAIN 2.x), otherwise by queueing it for DAT_EVENT / MSG_PROCESSEVENT.
        private static void Notify(ushort msg)
        {
            DsmEntryD callback;
            DsmEntryD dsm;
            IntPtr ds;
            IntPtr app;
            lock (Gate)
            {
                _events.Enqueue(msg);
                callback = _callback;
                dsm = _dsmEntry;
                ds = _dsId;
                app = _appId;
                if (callback != null || dsm != null)
                {
                    _events.Clear();
                }
            }

            Log("notify 0x" + msg.ToString("X"));
            try
            {
                if (callback != null)
                {
                    callback(ds, app, DG_CONTROL, DAT_NULL, msg, IntPtr.Zero);
                }
                else if (dsm != null)
                {
                    dsm(ds, app, DG_CONTROL, DAT_NULL, msg, IntPtr.Zero);
                }
            }
            catch (Exception x)
            {
                Log("notify failed " + x.Message);
            }
        }

        // DAT_EVENT / MSG_PROCESSEVENT (TW_EVENT: pEvent(8), TWMessage(2) at offset 8).
        private static ushort Event(ushort msg, IntPtr data)
        {
            if (msg != MSG_PROCESSEVENT)
            {
                return Fail(TWCC_BADPROTOCOL);
            }

            if (_state < 5)
            {
                return Fail(TWCC_SEQERROR);
            }

            if (_events.Count > 0)
            {
                WriteInt16(data, 8, (short)_events.Dequeue());
                return TWRC_DSEVENT;
            }

            WriteInt16(data, 8, 0);
            return TWRC_NOTDSEVENT;
        }

        // DAT_PENDINGXFERS (TW_PENDINGXFERS: Count(2), EOJ(4)). MSG_ENDXFER (state 7 -> 5) and MSG_RESET (state 6 -> 5)
        // discard the scanned image: only one image per scan.
        private static ushort Pending(ushort msg, IntPtr data)
        {
            switch (msg)
            {
                case MSG_GET:
                    if (_state < 4)
                    {
                        return Fail(TWCC_SEQERROR);
                    }

                    WriteInt16(data, 0, (short)(_state == 6 ? 1 : 0));
                    Marshal.WriteInt32(data, 2, 0);
                    return Ok();
                case MSG_ENDXFER:
                    if (_state != 6 && _state != 7)
                    {
                        return Fail(TWCC_SEQERROR);
                    }

                    EndImage();
                    _state = 5;
                    WriteInt16(data, 0, 0);
                    Marshal.WriteInt32(data, 2, 0);
                    return Ok();
                case MSG_RESET:
                    if (_state != 6)
                    {
                        return Fail(TWCC_SEQERROR);
                    }

                    EndImage();
                    _state = 5;
                    WriteInt16(data, 0, 0);
                    Marshal.WriteInt32(data, 2, 0);
                    return Ok();
            }

            return Fail(TWCC_BADPROTOCOL);
        }

        private static void EndImage()
        {
            if (_img != null)
            {
                _img.Dispose();
                _img = null;
            }

            if (_job != null)
            {
                _job.Cleanup();
                _job = null;
            }

            _xferStarted = false;
            _xferDone = false;
        }

        // ---- image transfer

        private static int OutputBits()
        {
            return _settings.Bits == 16 ? 16 : 8;
        }

        // Samples per pixel: 1 for gray, 3 for RGB.
        private static int SamplesPerPixel()
        {
            return _settings.PixelType == 1 ? 1 : 3;
        }

        private static bool LoadImage()
        {
            if (_img == null)
            {
                try
                {
                    _img = Img.Open(_job.Tmp);
                }
                catch (Exception x)
                {
                    Log("open image: " + x.Message);
                    return false;
                }
            }

            return true;
        }

        // DAT_IMAGEINFO: TW_IMAGEINFO = XRes(4) YRes(4) Width(4) Length(4) SamplesPerPixel(2) BitsPerSample[8](16)
        // BitsPerPixel(2) Planar(2) PixelType(2) Compression(2).
        private static ushort ImageInfo(ushort msg, IntPtr data)
        {
            if (msg != MSG_GET)
            {
                return Fail(TWCC_BADPROTOCOL);
            }

            if (_state != 6 && _state != 7)
            {
                return Fail(TWCC_SEQERROR);
            }

            if (!LoadImage())
            {
                return Fail(TWCC_OPERATIONERROR);
            }

            int spp = SamplesPerPixel();
            int bitsPerSample = OutputBits();
            if (_settings.Mech == 0 && spp == 1)
            {
                bitsPerSample = 8; // native DIB: gray is always 8 bit
            }

            WriteFix(data, 0, _img.XRes);
            WriteFix(data, 4, _img.YRes);
            Marshal.WriteInt32(data, 8, _img.W);
            Marshal.WriteInt32(data, 12, _img.H);
            WriteInt16(data, 16, (short)spp);
            for (int i = 0; i < 8; i++)
            {
                WriteInt16(data, 18 + 2 * i, (short)(i < spp ? bitsPerSample : 0));
            }

            WriteInt16(data, 34, (short)(spp * bitsPerSample));
            WriteInt16(data, 36, 0); // Planar = false (chunky)
            WriteInt16(data, 38, (short)(spp == 1 ? 1 : 2)); // TWPT_GRAY / TWPT_RGB
            WriteInt16(data, 40, 0); // TWCP_NONE
            return Ok();
        }

        // DAT_IMAGENATIVEXFER: returns a handle to a bottom-up DIB (BITMAPINFOHEADER + palette + pixels) in
        // TW_UINT32/HANDLE at data[0]. The application frees the handle. State 6 -> 7.
        private static ushort NativeXfer(ushort msg, IntPtr data)
        {
            if (msg != MSG_GET)
            {
                return Fail(TWCC_BADPROTOCOL);
            }

            if (_state != 6 || _settings.Mech != 0)
            {
                return Fail(TWCC_SEQERROR);
            }

            if (!LoadImage())
            {
                return Fail(TWCC_OPERATIONERROR);
            }

            int spp = SamplesPerPixel();
            int bits = OutputBits();
            if (spp == 1)
            {
                bits = 8;
            }

            int w = _img.W;
            int h = _img.H;
            int bpp = spp * bits;
            int channelSize = bits / 8;
            int rowDib = (w * bpp / 8 + 3) & ~3; // DIB rows are padded to 4 bytes
            int paletteSize = spp == 1 ? 1024 : 0;
            long total = 40L + paletteSize + (long)rowDib * h;
            if (total > int.MaxValue - 4096)
            {
                return Fail(TWCC_LOWMEMORY);
            }

            IntPtr dib = Alloc((int)total);
            if (dib == IntPtr.Zero)
            {
                return Fail(TWCC_LOWMEMORY);
            }

            IntPtr p = LockHandle(dib);
            try
            {
                // BITMAPINFOHEADER.
                Marshal.WriteInt32(p, 0, 40);
                Marshal.WriteInt32(p, 4, w);
                Marshal.WriteInt32(p, 8, h);
                WriteInt16(p, 12, 1);
                WriteInt16(p, 14, (short)bpp);
                Marshal.WriteInt32(p, 16, 0);
                Marshal.WriteInt32(p, 20, rowDib * h);
                Marshal.WriteInt32(p, 24, (int)(_img.XRes / 0.0254 + 0.5)); // dpi to pixels per metre
                Marshal.WriteInt32(p, 28, (int)(_img.YRes / 0.0254 + 0.5));
                Marshal.WriteInt32(p, 32, spp == 1 ? 256 : 0);
                Marshal.WriteInt32(p, 36, 0);
                if (spp == 1)
                {
                    for (int i = 0; i < 256; i++)
                    {
                        Marshal.WriteInt32(p, 40 + 4 * i, i | (i << 8) | (i << 16));
                    }
                }

                // Convert in chunks of about 4 MB to keep the managed buffers small.
                int chunkRows = Math.Max(1, (4 << 20) / Math.Max(1, rowDib));
                byte[] buf = new byte[(long)chunkRows * rowDib];
                byte[] converted = new byte[(long)chunkRows * rowDib];
                for (int firstRow = 0; firstRow < h; firstRow += chunkRows)
                {
                    int count = Math.Min(chunkRows, h - firstRow);
                    _img.ReadRows(firstRow, count, buf, 0, rowDib, bits);
                    for (int r = 0; r < count; r++)
                    {
                        int srcIndex = r * rowDib;
                        int dstIndex = r * rowDib;
                        if (spp == 3)
                        {
                            // The image is RGB, a DIB wants BGR.
                            for (int x = 0; x < w; x++)
                            {
                                for (int k = 0; k < channelSize; k++)
                                {
                                    int o = x * 3 * channelSize;
                                    converted[dstIndex + o + k] = buf[srcIndex + o + 2 * channelSize + k];
                                    converted[dstIndex + o + channelSize + k] = buf[srcIndex + o + channelSize + k];
                                    converted[dstIndex + o + 2 * channelSize + k] = buf[srcIndex + o + k];
                                }
                            }

                            for (int x = w * bpp / 8; x < rowDib; x++)
                            {
                                converted[dstIndex + x] = 0;
                            }
                        }
                        else
                        {
                            Buffer.BlockCopy(buf, srcIndex, converted, dstIndex, rowDib);
                        }

                        // DIB rows are bottom-up
                        Marshal.Copy(converted, dstIndex, new IntPtr(p.ToInt64() + 40 + paletteSize + (long)(h - 1 - (firstRow + r)) * rowDib), rowDib);
                    }
                }
            }
            finally
            {
                UnlockHandle(dib);
            }

            Marshal.WriteIntPtr(data, 0, dib);
            _state = 7;
            _xferStarted = true;
            _xferDone = true;
            return TWRC_XFERDONE;
        }

        // DAT_IMAGEMEMXFER: TW_IMAGEMEMXFER = Compression(2) BytesPerRow(4) Columns(4) Rows(4) XOffset(4) YOffset(4)
        // BytesWritten(4) Memory{Flags(4) Length(4) TheMem(8)}. Each call fills the application's buffer (or a DS-owned
        // handle, when TWMF_HANDLE is set) with as many whole rows as fit; the last call returns TWRC_XFERDONE.
        private static ushort MemXfer(ushort msg, IntPtr data)
        {
            if (msg != MSG_GET)
            {
                return Fail(TWCC_BADPROTOCOL);
            }

            if ((_state != 6 && _state != 7) || _settings.Mech != 2 || _xferDone)
            {
                return Fail(TWCC_SEQERROR);
            }

            if (!LoadImage())
            {
                return Fail(TWCC_OPERATIONERROR);
            }

            const uint TWMF_HANDLE = 2;
            int spp = SamplesPerPixel();
            int bits = OutputBits();
            int w = _img.W;
            int h = _img.H;
            int bytesPerRow = (w * spp * bits / 8 + 3) & ~3;
            uint flags = (uint)Marshal.ReadInt32(data, 26);
            uint length = (uint)Marshal.ReadInt32(data, 30);
            IntPtr mem = Marshal.ReadIntPtr(data, 34);
            if (length < bytesPerRow || mem == IntPtr.Zero)
            {
                return Fail(TWCC_BADVALUE);
            }

            if (!_xferStarted)
            {
                _xferStarted = true;
                _nextRow = 0;
                _state = 7;
            }

            int rows = (int)Math.Min((long)(length / bytesPerRow), h - _nextRow);
            IntPtr destination = mem;
            IntPtr handle = IntPtr.Zero;
            if ((flags & TWMF_HANDLE) != 0)
            {
                // DS owns the buffer: hand back a handle (freed by the application)
                handle = Alloc((int)length);
                destination = LockHandle(handle);
            }

            try
            {
                byte[] buf = new byte[(long)rows * bytesPerRow];
                _img.ReadRows(_nextRow, rows, buf, 0, bytesPerRow, bits);
                Marshal.Copy(buf, 0, destination, buf.Length);
            }
            finally
            {
                if (handle != IntPtr.Zero)
                {
                    UnlockHandle(handle);
                    Marshal.WriteIntPtr(data, 34, handle);
                }
            }

            WriteInt16(data, 0, 0); // TWCP_NONE
            Marshal.WriteInt32(data, 2, bytesPerRow);
            Marshal.WriteInt32(data, 6, w);
            Marshal.WriteInt32(data, 10, rows);
            Marshal.WriteInt32(data, 14, 0);
            Marshal.WriteInt32(data, 18, _nextRow);
            Marshal.WriteInt32(data, 22, rows * bytesPerRow);
            _nextRow += rows;
            if (_nextRow >= h)
            {
                _xferDone = true;
                return TWRC_XFERDONE;
            }

            return Ok();
        }
    }
}
