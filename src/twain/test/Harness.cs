// Test harness: LoadLibrary the .ds, call DS_Entry directly like a TWAIN DSM would.
// Usage: twain-harness [caps|scan24|scan48|scangray|ui] [dpi|XxY] [path-to.ds]
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// Drives the TWAIN data source through its DS_Entry export, playing the part of the application and the DSM,
/// and prints one "ok"/"FAIL" line per check.
/// </summary>
internal static class Harness
{
    // TWAIN data groups.
    private const uint DG_CONTROL = 1;
    private const uint DG_IMAGE = 2;

    // TWAIN data argument types.
    private const ushort DAT_CAPABILITY = 1;
    private const ushort DAT_IDENTITY = 3;
    private const ushort DAT_PENDINGXFERS = 5;
    private const ushort DAT_SETUPMEMXFER = 6;
    private const ushort DAT_STATUS = 8;
    private const ushort DAT_USERINTERFACE = 9;
    private const ushort DAT_ENTRYPOINT = 0x403;
    private const ushort DAT_IMAGEINFO = 0x101;
    private const ushort DAT_IMAGELAYOUT = 0x102;
    private const ushort DAT_IMAGEMEMXFER = 0x103;
    private const ushort DAT_IMAGENATIVEXFER = 0x104;

    // TWAIN messages.
    private const ushort MSG_GET = 1;
    private const ushort MSG_GETCURRENT = 2;
    private const ushort MSG_SET = 6;
    private const ushort MSG_OPENDS = 0x401;
    private const ushort MSG_CLOSEDS = 0x402;
    private const ushort MSG_DISABLEDS = 0x501;
    private const ushort MSG_ENABLEDS = 0x502;
    private const ushort MSG_ENABLEDSUIONLY = 0x503;
    private const ushort MSG_XFERREADY = 0x101;
    private const ushort MSG_CLOSEDSREQ = 0x102;
    private const ushort MSG_ENDXFER = 0x701;

    // TWAIN return codes and condition codes.
    private const ushort TWRC_SUCCESS = 0;
    private const ushort TWRC_CHECKSTATUS = 2;
    private const ushort TWRC_XFERDONE = 6;
    private const ushort TWCC_SEQERROR = 11;
    private const ushort TWCC_CAPUNSUPPORTED = 13;

    // TWAIN item types and container types.
    private const ushort TWTY_INT16 = 1;
    private const ushort TWTY_UINT16 = 4;
    private const ushort TWTY_BOOL = 6;
    private const ushort TWTY_FIX32 = 7;
    private const ushort TWON_ARRAY = 3;
    private const ushort TWON_ENUMERATION = 4;
    private const ushort TWON_ONEVALUE = 5;

    // TWAIN capabilities.
    private const ushort CAP_SUPPORTEDCAPS = 0x1005;
    private const ushort CAP_INDICATORS = 0x100B;
    private const ushort ICAP_PIXELTYPE = 0x0101;
    private const ushort ICAP_UNITS = 0x0102;
    private const ushort ICAP_XFERMECH = 0x0103;
    private const ushort ICAP_FRAMES = 0x1114;
    private const ushort ICAP_XRESOLUTION = 0x1118;
    private const ushort ICAP_YRESOLUTION = 0x1119;
    private const ushort ICAP_BITDEPTH = 0x112B;
    private const ushort ICAP_BRIGHTNESS = 0x1101; // a capability the source does not support
    private const ushort UnknownCapability = 0x7777;

    // Capability values used by the tests.
    private const int TWPT_GRAY = 1;
    private const int TWPT_RGB = 2;
    private const int TWUN_CENTIMETERS = 1;
    private const int TWSX_NATIVE = 0;
    private const int TWSX_MEMORY = 2;

    // Win32 values.
    private const uint GMEM_MOVEABLE_ZEROINIT = 0x42; // GMEM_MOVEABLE | GMEM_ZEROINIT
    private const uint MEM_COMMIT_RESERVE = 0x3000; // MEM_COMMIT | MEM_RESERVE
    private const uint PAGE_EXECUTE_READWRITE = 0x40;
    private const short JmpIndirectOpcode = 0x25FF; // bytes FF 25: jmp qword ptr [rip+disp32]
    private const int ThunkSize = 16;

    // Structure sizes and field offsets (packed TWAIN layouts, 64-bit pointers).
    private const int IdentitySize = 156;
    private const int IdentityIdOffset = 0;
    private const int IdentityProtocolMajorOffset = 46;
    private const int IdentityProtocolMinorOffset = 48;
    private const int IdentitySupportedGroupsOffset = 50;
    private const int IdentityProductNameOffset = 122;
    private const int ApplicationId = 77;
    private const int ApplicationProtocolMajor = 2;
    private const int ApplicationProtocolMinor = 4;
    private const int ApplicationSupportedGroups = 0x10000003; // DG_CONTROL | DG_IMAGE | DF_APP2

    private const int StatusSize = 4;
    private const int CapabilitySize = 12;
    private const int CapabilityConTypeOffset = 2;
    private const int CapabilityHandleOffset = 4;
    private const int OneValueSize = 8;
    private const int ValueOffset = 2;

    private const int EntryPointSize = 44;
    private const int EntryPointDsmEntryOffset = 4;
    private const int EntryPointAllocOffset = 12;
    private const int EntryPointFreeOffset = 20;
    private const int EntryPointLockOffset = 28;
    private const int EntryPointUnlockOffset = 36;

    private const int ImageLayoutSize = 28;
    private const int SetupMemXferSize = 12;
    private const int SetupMemXferPreferredOffset = 8;
    private const int UserInterfaceSize = 12;
    private const int UserInterfaceShowUiOffset = 0;
    private const int UserInterfaceModalOffset = 2;
    private const int UserInterfaceParentOffset = 4;
    private const int PendingXfersSize = 8;
    private const int ImageInfoProbeSize = 64;

    private const int ImageInfoSize = 48;
    private const int ImageInfoXResolutionOffset = 0;
    private const int ImageInfoWidthOffset = 8;
    private const int ImageInfoLengthOffset = 12;
    private const int ImageInfoSamplesOffset = 16;
    private const int ImageInfoBitsOffset = 18;

    private const int MemXferSize = 42;
    private const int MemXferBytesPerRowOffset = 2;
    private const int MemXferRowsOffset = 10;
    private const int MemXferFlagsOffset = 26;
    private const int MemXferLengthOffset = 30;
    private const int MemXferMemoryOffset = 34;
    private const int MemXferFlagsAppOwnsMemory = 1; // TWMF_APPOWNS
    private const int MemXferBufferLength = 262144;

    private const int DibHeaderSizeOffset = 0;
    private const int DibWidthOffset = 4;
    private const int DibHeightOffset = 8;
    private const int DibBitCountOffset = 14;
    private const int DibHeaderSize = 40;
    private const int DibPaletteSize = 1024; // 256 RGBQUAD entries of an 8-bit DIB
    private const int BitmapFileHeaderSize = 14;

    private const int Fix32Scale = 65536;
    private const double SixteenBitToByte = 257.0; // 65535 / 255
    private const double InchMm = 25.4;
    private const double ExpectedFrameMm = 30.0;
    private const int SizeToleranceInPixels = 4;

    private const int MaxResolution = 1200;
    private const string ExpectedProductName = "HP Scanjet 3770 (hpscan)";
    private const string DefaultDsFileName = "HpScan3770.ds";

    private static readonly ManualResetEvent _ready = new ManualResetEvent(false);

    // The delegates behind the native thunks must stay reachable for as long as the source may call them.
    private static DsmEntryDelegate _dsmCallback;
    private static DsmAllocDelegate _dsmAlloc;
    private static DsmFreeDelegate _dsmFree;
    private static DsmLockDelegate _dsmLock;
    private static DsmUnlockDelegate _dsmUnlock;

    private static DsEntryDelegate _dsEntry;
    private static int _failures;
    private static int _passes;
    private static IntPtr _appIdentity;
    private static IntPtr _dsIdentity;
    private static ushort _lastMessage;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate ushort DsEntryDelegate(IntPtr origin, uint dataGroup, ushort dataArgType, ushort message, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate ushort DsmEntryDelegate(IntPtr origin, IntPtr destination, uint dataGroup, ushort dataArgType, ushort message, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr DsmAllocDelegate(uint size);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void DsmFreeDelegate(IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr DsmLockDelegate(IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void DsmUnlockDelegate(IntPtr handle);

    /// <summary>Win32 imports used to load the source and to mimic DSM memory services.</summary>
    private static class NativeMethods
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr LoadLibrary(string fileName);

        [DllImport("kernel32")]
        internal static extern IntPtr GetProcAddress(IntPtr module, string procName);

        [DllImport("kernel32")]
        internal static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

        [DllImport("kernel32")]
        internal static extern IntPtr GlobalLock(IntPtr handle);

        [DllImport("kernel32")]
        internal static extern bool GlobalUnlock(IntPtr handle);

        [DllImport("kernel32")]
        internal static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint allocationType, uint protect);

        [DllImport("kernel32")]
        internal static extern IntPtr GlobalFree(IntPtr handle);
    }

    /// <summary>
    /// Runs the selected scenario against the data source.
    /// </summary>
    /// <param name="args">Mode (caps, scan24, scan48, scangray or ui), resolution (dpi or XxY) and the path of the .ds file.</param>
    /// <returns>0 when all checks pass, 1 when a check failed, 2 when the source could not be loaded.</returns>
    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "caps";
        int dpi = 300;
        int yDpi = 300;
        if (args.Length > 1)
        {
            string[] parts = args[1].Split('x');
            dpi = int.Parse(parts[0]);
            yDpi = parts.Length > 1 ? int.Parse(parts[1]) : dpi;
        }

        string dsPath = args.Length > 2 ? args[2] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DefaultDsFileName);
        if (mode == "ui")
        {
            // The source's UI self-test reads these and drives Preview and the selection itself.
            string dataDir = Path.Combine(Path.GetTempPath(), "hpscan-ui-test-" + Environment.TickCount);
            Directory.CreateDirectory(dataDir);
            Environment.SetEnvironmentVariable("HPSCAN_DATA_DIR", dataDir);
            Environment.SetEnvironmentVariable("HPSCAN_UI_TEST", "preview");
        }

        IntPtr module = NativeMethods.LoadLibrary(dsPath);
        Check(module != IntPtr.Zero, "LoadLibrary " + dsPath + " err=" + Marshal.GetLastWin32Error());
        if (module == IntPtr.Zero)
        {
            return 2;
        }

        IntPtr entryPoint = NativeMethods.GetProcAddress(module, "DS_Entry");
        Check(entryPoint != IntPtr.Zero, "DS_Entry exported");
        if (entryPoint == IntPtr.Zero)
        {
            return 2;
        }

        _dsEntry = (DsEntryDelegate)Marshal.GetDelegateForFunctionPointer(entryPoint, typeof(DsEntryDelegate));

        CheckIdentityAndOpen();
        SetDsmEntryPoint();
        CheckCapabilities();

        bool realScan = mode != "caps";
        bool gray = mode == "scangray";
        int bits = mode == "scan48" ? 16 : 8;
        Check(SetOne(ICAP_XRESOLUTION, TWTY_FIX32, dpi) == TWRC_SUCCESS && SetOne(ICAP_YRESOLUTION, TWTY_FIX32, yDpi) == TWRC_SUCCESS, "set resolution " + dpi + "x" + yDpi);

        // Pair snap at scan time: 2400 dpi vertically is only possible together with X = 1200.
        int effectiveYDpi = (yDpi > MaxResolution && dpi == MaxResolution) ? yDpi : dpi;
        Check(CurOne(ICAP_XRESOLUTION) == dpi, "XRESOLUTION reads back");
        Check(SetOne(ICAP_PIXELTYPE, TWTY_UINT16, gray ? TWPT_GRAY : TWPT_RGB) == TWRC_SUCCESS, "PIXELTYPE");
        Check(SetOne(ICAP_BITDEPTH, TWTY_UINT16, bits) == TWRC_SUCCESS, "BITDEPTH " + bits);
        Check(SetOne(ICAP_XFERMECH, TWTY_UINT16, bits == 16 ? TWSX_MEMORY : TWSX_NATIVE) == TWRC_SUCCESS, "XFERMECH " + (bits == 16 ? "memory" : "native"));
        if (Environment.GetEnvironmentVariable("HARNESS_IND") == null)
        {
            Check(SetOne(CAP_INDICATORS, TWTY_BOOL, 0) == TWRC_SUCCESS, "INDICATORS off");
        }

        Check(SetOne(ICAP_UNITS, TWTY_UINT16, TWUN_CENTIMETERS) == TWRC_SUCCESS, "UNITS cm");

        // 30x30 mm frame at (10,10) mm, in cm
        IntPtr layout = Marshal.AllocHGlobal(ImageLayoutSize);
        PutFix(layout, 0, 1.0);
        PutFix(layout, 4, 1.0);
        PutFix(layout, 8, 4.0);
        PutFix(layout, 12, 4.0);
        Check(Call(DG_IMAGE, DAT_IMAGELAYOUT, MSG_SET, layout) == TWRC_SUCCESS, "IMAGELAYOUT SET 30x30 mm");
        Check(Call(DG_IMAGE, DAT_IMAGELAYOUT, MSG_GET, layout) == TWRC_SUCCESS && Math.Abs(GetFix(layout, 8) - 4.0) < 0.01, "IMAGELAYOUT GET reads back");

        IntPtr setupMem = Marshal.AllocHGlobal(SetupMemXferSize);
        Check(Call(DG_CONTROL, DAT_SETUPMEMXFER, MSG_GET, setupMem) == TWRC_SUCCESS && Marshal.ReadInt32(setupMem, SetupMemXferPreferredOffset) > 0, "SETUPMEMXFER");
        Check(Call(DG_IMAGE, DAT_IMAGEINFO, MSG_GET, Marshal.AllocHGlobal(ImageInfoProbeSize)) != TWRC_SUCCESS && ReadConditionCode() == TWCC_SEQERROR, "IMAGEINFO in state 4 -> SEQERROR");

        IntPtr userInterface = Marshal.AllocHGlobal(UserInterfaceSize);
        Marshal.WriteInt16(userInterface, UserInterfaceShowUiOffset, 0);
        Marshal.WriteInt16(userInterface, UserInterfaceModalOffset, 0);
        Marshal.WriteIntPtr(userInterface, UserInterfaceParentOffset, IntPtr.Zero);

        if (mode == "ui")
        {
            return RunUiScenario(userInterface, layout);
        }

        if (!realScan)
        {
            Check(Call(DG_CONTROL, DAT_IDENTITY, MSG_CLOSEDS, _dsIdentity) == TWRC_SUCCESS, "CLOSEDS");
            return Summary();
        }

        return RunScanScenario(userInterface, dpi, effectiveYDpi, gray, bits, mode);
    }

    /// <summary>Records one check result and prints it.</summary>
    private static void Check(bool ok, string what)
    {
        if (ok)
        {
            _passes++;
            Console.WriteLine("  ok   " + what);
        }
        else
        {
            _failures++;
            Console.WriteLine("  FAIL " + what);
        }
    }

    /// <summary>Prints the totals line.</summary>
    /// <returns>0 when nothing failed, otherwise 1.</returns>
    private static int Summary()
    {
        Console.WriteLine("passed " + _passes + ", failed " + _failures);
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>Calls the source's DS_Entry with the application identity as origin.</summary>
    private static ushort Call(uint dataGroup, ushort dataArgType, ushort message, IntPtr data)
    {
        return _dsEntry(_appIdentity, dataGroup, dataArgType, message, data);
    }

    /// <summary>Reads the condition code of the last failed call via DAT_STATUS.</summary>
    private static ushort ReadConditionCode()
    {
        IntPtr status = Marshal.AllocHGlobal(StatusSize);
        Call(DG_CONTROL, DAT_STATUS, MSG_GET, status);
        ushort conditionCode = (ushort)Marshal.ReadInt16(status);
        Marshal.FreeHGlobal(status);
        return conditionCode;
    }

    /// <summary>Writes a TW_FIX32 (16.16 fixed point, rounded) at the given offset.</summary>
    private static void PutFix(IntPtr pointer, int offset, double value)
    {
        int fixedValue = (int)Math.Floor(value * Fix32Scale + 0.5);
        Marshal.WriteInt16(pointer, offset, (short)(fixedValue >> 16));
        Marshal.WriteInt16(pointer, offset + 2, (short)(fixedValue & 0xFFFF));
    }

    /// <summary>Reads a TW_FIX32 at the given offset.</summary>
    private static double GetFix(IntPtr pointer, int offset)
    {
        return Marshal.ReadInt16(pointer, offset) + (ushort)Marshal.ReadInt16(pointer, offset + 2) / (double)Fix32Scale;
    }

    /// <summary>Sets a capability to a single value (a OneValue container) via MSG_SET.</summary>
    /// <returns>The TWRC code of the call.</returns>
    private static ushort SetOne(ushort capability, ushort itemType, double value)
    {
        IntPtr handle = NativeMethods.GlobalAlloc(GMEM_MOVEABLE_ZEROINIT, (UIntPtr)OneValueSize);
        IntPtr oneValue = NativeMethods.GlobalLock(handle);
        Marshal.WriteInt16(oneValue, 0, (short)itemType);
        if (itemType == TWTY_FIX32)
        {
            PutFix(oneValue, ValueOffset, value);
        }
        else if (itemType == TWTY_INT16 || itemType == TWTY_UINT16 || itemType == TWTY_BOOL)
        {
            Marshal.WriteInt16(oneValue, ValueOffset, (short)(int)value);
        }
        else
        {
            Marshal.WriteInt32(oneValue, ValueOffset, (int)value);
        }

        NativeMethods.GlobalUnlock(handle);

        IntPtr capabilityStruct = Marshal.AllocHGlobal(CapabilitySize);
        Marshal.WriteInt16(capabilityStruct, 0, (short)capability);
        Marshal.WriteInt16(capabilityStruct, CapabilityConTypeOffset, (short)TWON_ONEVALUE);
        Marshal.WriteIntPtr(capabilityStruct, CapabilityHandleOffset, handle);
        ushort returnCode = Call(DG_CONTROL, DAT_CAPABILITY, MSG_SET, capabilityStruct);
        NativeMethods.GlobalFree(handle);
        Marshal.FreeHGlobal(capabilityStruct);
        return returnCode;
    }

    /// <summary>Fetches a capability container; the caller must unlock and free <paramref name="handle"/> when non-zero.</summary>
    /// <returns>The TWRC code of the call.</returns>
    private static ushort GetCap(ushort capability, ushort message, out ushort containerType, out IntPtr pointer, out IntPtr handle)
    {
        IntPtr capabilityStruct = Marshal.AllocHGlobal(CapabilitySize);
        Marshal.WriteInt16(capabilityStruct, 0, (short)capability);
        Marshal.WriteInt16(capabilityStruct, CapabilityConTypeOffset, 0);
        Marshal.WriteIntPtr(capabilityStruct, CapabilityHandleOffset, IntPtr.Zero);
        ushort returnCode = Call(DG_CONTROL, DAT_CAPABILITY, message, capabilityStruct);
        containerType = (ushort)Marshal.ReadInt16(capabilityStruct, CapabilityConTypeOffset);
        handle = Marshal.ReadIntPtr(capabilityStruct, CapabilityHandleOffset);
        pointer = handle == IntPtr.Zero ? IntPtr.Zero : NativeMethods.GlobalLock(handle);
        Marshal.FreeHGlobal(capabilityStruct);
        return returnCode;
    }

    /// <summary>Reads the current value of a OneValue capability.</summary>
    /// <returns>The value, or NaN when the call failed or the container is not a OneValue.</returns>
    private static double CurOne(ushort capability)
    {
        ushort containerType;
        IntPtr pointer;
        IntPtr handle;
        ushort returnCode = GetCap(capability, MSG_GETCURRENT, out containerType, out pointer, out handle);
        if (returnCode != TWRC_SUCCESS || containerType != TWON_ONEVALUE)
        {
            return double.NaN;
        }

        ushort itemType = (ushort)Marshal.ReadInt16(pointer, 0);
        double value;
        if (itemType == TWTY_FIX32)
        {
            value = GetFix(pointer, ValueOffset);
        }
        else if (itemType == TWTY_INT16)
        {
            value = (int)Marshal.ReadInt16(pointer, ValueOffset);
        }
        else if (itemType == TWTY_UINT16 || itemType == TWTY_BOOL)
        {
            value = (int)(ushort)Marshal.ReadInt16(pointer, ValueOffset);
        }
        else
        {
            value = Marshal.ReadInt32(pointer, ValueOffset);
        }

        NativeMethods.GlobalUnlock(handle);
        NativeMethods.GlobalFree(handle);
        return value;
    }

    /// <summary>Unlocks and frees a capability container returned by <see cref="GetCap"/>.</summary>
    private static void ReleaseCap(IntPtr handle)
    {
        if (handle != IntPtr.Zero)
        {
            NativeMethods.GlobalUnlock(handle);
            NativeMethods.GlobalFree(handle);
        }
    }

    /// <summary>
    /// Builds a native jmp thunk so the source sees a plain native pointer (as from a real DSM),
    /// not a managed delegate pointer.
    /// </summary>
    private static IntPtr Thunk(Delegate target)
    {
        IntPtr targetPointer = Marshal.GetFunctionPointerForDelegate(target);
        IntPtr memory = NativeMethods.VirtualAlloc(IntPtr.Zero, (UIntPtr)ThunkSize, MEM_COMMIT_RESERVE, PAGE_EXECUTE_READWRITE);
        Marshal.WriteInt16(memory, 0, unchecked(JmpIndirectOpcode));
        Marshal.WriteInt32(memory, 2, 0); // disp32 = 0: the pointer follows the 6-byte instruction
        Marshal.WriteIntPtr(memory, 6, targetPointer);
        return memory;
    }

    /// <summary>DSM callback given to the source; records the message and wakes the test when a transfer or close is requested.</summary>
    private static ushort OnDsmCallback(IntPtr origin, IntPtr destination, uint dataGroup, ushort dataArgType, ushort message, IntPtr data)
    {
        _lastMessage = message;
        Console.WriteLine("  DSM callback msg=0x" + message.ToString("X"));
        if (message == MSG_XFERREADY || message == MSG_CLOSEDSREQ)
        {
            _ready.Set();
        }

        return TWRC_SUCCESS;
    }

    /// <summary>DSM memory service: allocate a movable, zeroed global block.</summary>
    private static IntPtr OnDsmAlloc(uint size)
    {
        return NativeMethods.GlobalAlloc(GMEM_MOVEABLE_ZEROINIT, (UIntPtr)size);
    }

    /// <summary>DSM memory service: free a block.</summary>
    private static void OnDsmFree(IntPtr handle)
    {
        NativeMethods.GlobalFree(handle);
    }

    /// <summary>DSM memory service: lock a block.</summary>
    private static IntPtr OnDsmLock(IntPtr handle)
    {
        return NativeMethods.GlobalLock(handle);
    }

    /// <summary>DSM memory service: unlock a block.</summary>
    private static void OnDsmUnlock(IntPtr handle)
    {
        NativeMethods.GlobalUnlock(handle);
    }

    /// <summary>Allocates a zeroed TW_IDENTITY.</summary>
    private static IntPtr AllocIdentity()
    {
        IntPtr identity = Marshal.AllocHGlobal(IdentitySize);
        for (int i = 0; i < IdentitySize; i++)
        {
            Marshal.WriteByte(identity, i, 0);
        }

        return identity;
    }

    /// <summary>Sets up the application identity, gets the source identity and opens the source.</summary>
    private static void CheckIdentityAndOpen()
    {
        _appIdentity = AllocIdentity();
        Marshal.WriteInt32(_appIdentity, IdentityIdOffset, ApplicationId);
        Marshal.WriteInt16(_appIdentity, IdentityProtocolMajorOffset, ApplicationProtocolMajor);
        Marshal.WriteInt16(_appIdentity, IdentityProtocolMinorOffset, ApplicationProtocolMinor);
        Marshal.WriteInt32(_appIdentity, IdentitySupportedGroupsOffset, ApplicationSupportedGroups);
        _dsIdentity = AllocIdentity();

        Check(Call(DG_CONTROL, DAT_IDENTITY, MSG_GET, _dsIdentity) == TWRC_SUCCESS, "IDENTITY GET");
        string name = Marshal.PtrToStringAnsi(new IntPtr(_dsIdentity.ToInt64() + IdentityProductNameOffset));
        Check(name == ExpectedProductName, "product name '" + name + "'");
        Check(Call(DG_CONTROL, DAT_CAPABILITY, MSG_GET, _dsIdentity) != TWRC_SUCCESS && ReadConditionCode() == TWCC_SEQERROR, "capability in state 3 -> SEQERROR");
        Check(Call(DG_CONTROL, DAT_IDENTITY, MSG_OPENDS, _dsIdentity) == TWRC_SUCCESS, "OPENDS");
        Check(Call(DG_CONTROL, DAT_IDENTITY, MSG_OPENDS, _dsIdentity) != TWRC_SUCCESS, "second OPENDS fails");
    }

    /// <summary>Hands the source a DSM entry point structure (callback and memory services), as a DSM 2.x would.</summary>
    private static void SetDsmEntryPoint()
    {
        _dsmAlloc = OnDsmAlloc;
        _dsmFree = OnDsmFree;
        _dsmLock = OnDsmLock;
        _dsmUnlock = OnDsmUnlock;
        _dsmCallback = OnDsmCallback;

        IntPtr entry = Marshal.AllocHGlobal(EntryPointSize);
        Marshal.WriteInt32(entry, 0, EntryPointSize);
        Marshal.WriteIntPtr(entry, EntryPointDsmEntryOffset, Thunk(_dsmCallback));
        Marshal.WriteIntPtr(entry, EntryPointAllocOffset, Thunk(_dsmAlloc));
        Marshal.WriteIntPtr(entry, EntryPointFreeOffset, Thunk(_dsmFree));
        Marshal.WriteIntPtr(entry, EntryPointLockOffset, Thunk(_dsmLock));
        Marshal.WriteIntPtr(entry, EntryPointUnlockOffset, Thunk(_dsmUnlock));
        Check(Call(DG_CONTROL, DAT_ENTRYPOINT, MSG_SET, entry) == TWRC_SUCCESS, "ENTRYPOINT SET");
    }

    /// <summary>Checks capability containers, unknown capabilities and resolution snapping.</summary>
    private static void CheckCapabilities()
    {
        ushort containerType;
        IntPtr pointer;
        IntPtr handle;
        Check(GetCap(CAP_SUPPORTEDCAPS, MSG_GET, out containerType, out pointer, out handle) == TWRC_SUCCESS && containerType == TWON_ARRAY, "CAP_SUPPORTEDCAPS array");
        ReleaseCap(handle);
        Check(GetCap(ICAP_XRESOLUTION, MSG_GET, out containerType, out pointer, out handle) == TWRC_SUCCESS && containerType == TWON_ENUMERATION, "ICAP_XRESOLUTION enum {100..1200}");
        ReleaseCap(handle);
        Check(GetCap(ICAP_FRAMES, MSG_GET, out containerType, out pointer, out handle) == TWRC_SUCCESS && containerType == TWON_ENUMERATION, "ICAP_FRAMES enum");
        ReleaseCap(handle);
        Check(GetCap(UnknownCapability, MSG_GET, out containerType, out pointer, out handle) != TWRC_SUCCESS && ReadConditionCode() == TWCC_CAPUNSUPPORTED, "unknown cap -> CAPUNSUPPORTED");

        // Out-of-list resolutions are rounded up to the next supported step and reported as CHECKSTATUS;
        // Y accepts 2400 because the pair snap happens at scan time.
        Check(SetOne(ICAP_XRESOLUTION, TWTY_FIX32, 150) == TWRC_CHECKSTATUS && CurOne(ICAP_XRESOLUTION) == 200, "XRESOLUTION 150 snaps up to 200 (CHECKSTATUS)");
        Check(SetOne(ICAP_YRESOLUTION, TWTY_FIX32, 150) == TWRC_CHECKSTATUS && CurOne(ICAP_YRESOLUTION) == 200, "YRESOLUTION 150 snaps up to 200 (CHECKSTATUS)");
        Check(SetOne(ICAP_XRESOLUTION, TWTY_FIX32, 2400) == TWRC_CHECKSTATUS && CurOne(ICAP_XRESOLUTION) == 1200, "XRESOLUTION 2400 snaps to 1200 (CHECKSTATUS)");
        Check(SetOne(ICAP_YRESOLUTION, TWTY_FIX32, 2400) == TWRC_SUCCESS && CurOne(ICAP_YRESOLUTION) == 2400, "YRESOLUTION 2400 accepted");
        Check(SetOne(ICAP_XRESOLUTION, TWTY_FIX32, 900) == TWRC_CHECKSTATUS && CurOne(ICAP_XRESOLUTION) == 1200, "XRESOLUTION 900 snaps to 1200 (CHECKSTATUS)");
        Check(SetOne(ICAP_BRIGHTNESS, TWTY_UINT16, 1) != TWRC_SUCCESS, "unsupported cap set fails");
    }

    /// <summary>Enables the source with its UI (self-test mode) and checks the selected area reaches ICAP_FRAMES.</summary>
    private static int RunUiScenario(IntPtr userInterface, IntPtr layout)
    {
        Marshal.WriteInt16(userInterface, UserInterfaceShowUiOffset, 1);
        Check(Call(DG_CONTROL, DAT_USERINTERFACE, MSG_ENABLEDSUIONLY, userInterface) == TWRC_SUCCESS, "ENABLEDSUIONLY with UI (self-test drives Preview and the selection)");
        Check(_ready.WaitOne(TimeSpan.FromMinutes(2)) && _lastMessage == MSG_CLOSEDSREQ, "CLOSEDSREQ after OK");

        string dataDir = Environment.GetEnvironmentVariable("HPSCAN_DATA_DIR");
        string previewPath = Path.Combine(dataDir, "preview.png");
        Check(File.Exists(previewPath) && new FileInfo(previewPath).Length > 1000, "preview.png cached");
        Check(File.Exists(Path.Combine(dataDir, "twain-settings")), "twain-settings saved");
        Check(Call(DG_IMAGE, DAT_IMAGELAYOUT, MSG_GET, layout) == TWRC_SUCCESS, "IMAGELAYOUT GET");
        Console.WriteLine("  frame (cm) " + GetFix(layout, 0).ToString("F2") + "," + GetFix(layout, 4).ToString("F2") + " - " + GetFix(layout, 8).ToString("F2") + "," + GetFix(layout, 12).ToString("F2"));

        // The self-test selects (30,35)-(100,115) mm; the frame is in cm.
        bool areaMatches = Math.Abs(GetFix(layout, 0) - 3.0) < 0.2
            && Math.Abs(GetFix(layout, 4) - 3.5) < 0.2
            && Math.Abs(GetFix(layout, 8) - 10.0) < 0.2
            && Math.Abs(GetFix(layout, 12) - 11.5) < 0.2;
        Check(areaMatches, "selected area (30,35)-(100,115) mm reached ICAP_FRAMES");
        Check(Call(DG_CONTROL, DAT_USERINTERFACE, MSG_DISABLEDS, userInterface) == TWRC_SUCCESS, "DISABLEDS");
        Check(Call(DG_CONTROL, DAT_IDENTITY, MSG_CLOSEDS, _dsIdentity) == TWRC_SUCCESS, "CLOSEDS");
        return Summary();
    }

    /// <summary>Scans the 30x30 mm frame without UI, transfers it natively or by memory and checks size, format and brightness.</summary>
    private static int RunScanScenario(IntPtr userInterface, int dpi, int effectiveYDpi, bool gray, int bits, string mode)
    {
        Check(Call(DG_CONTROL, DAT_USERINTERFACE, MSG_ENABLEDS, userInterface) == TWRC_SUCCESS, "ENABLEDS (no UI)");
        Check(_ready.WaitOne(TimeSpan.FromMinutes(6)) && _lastMessage == MSG_XFERREADY, "XFERREADY received");
        if (_lastMessage != MSG_XFERREADY)
        {
            Call(DG_CONTROL, DAT_USERINTERFACE, MSG_DISABLEDS, userInterface);
            Call(DG_CONTROL, DAT_IDENTITY, MSG_CLOSEDS, _dsIdentity);
            Console.WriteLine("passed " + _passes + ", failed " + _failures);
            return 1;
        }

        IntPtr imageInfo = Marshal.AllocHGlobal(ImageInfoSize);
        Check(Call(DG_IMAGE, DAT_IMAGEINFO, MSG_GET, imageInfo) == TWRC_SUCCESS, "IMAGEINFO");
        int imageWidth = Marshal.ReadInt32(imageInfo, ImageInfoWidthOffset);
        int imageHeight = Marshal.ReadInt32(imageInfo, ImageInfoLengthOffset);
        int samplesPerPixel = Marshal.ReadInt16(imageInfo, ImageInfoSamplesOffset);
        int bitsPerSample = Marshal.ReadInt16(imageInfo, ImageInfoBitsOffset);
        Console.WriteLine("  image " + imageWidth + "x" + imageHeight + " spp=" + samplesPerPixel + " bps=" + bitsPerSample + " res=" + GetFix(imageInfo, ImageInfoXResolutionOffset));

        double expectedWidth = ExpectedFrameMm / InchMm * dpi;
        double expectedHeight = ExpectedFrameMm / InchMm * effectiveYDpi;
        Check(Math.Abs(imageWidth - expectedWidth) < SizeToleranceInPixels && Math.Abs(imageHeight - expectedHeight) < SizeToleranceInPixels, "size matches 30 mm at " + dpi + "x" + effectiveYDpi + " dpi (~" + (int)expectedWidth + "x" + (int)expectedHeight + ")");
        Check(samplesPerPixel == (gray ? 1 : 3) && bitsPerSample == bits, "samples/bits as negotiated");

        double mean;
        if (bits == 8)
        {
            mean = TransferNative(mode, gray, imageWidth, imageHeight);
        }
        else
        {
            mean = TransferMemory(imageWidth, imageHeight, samplesPerPixel);
        }

        Console.WriteLine("  mean brightness (0..255) = " + mean.ToString("F1"));
        Check(mean > 5 && mean < 250, "image is neither black nor white");
        Check(Call(DG_CONTROL, DAT_USERINTERFACE, MSG_DISABLEDS, userInterface) == TWRC_SUCCESS, "DISABLEDS");
        Check(Call(DG_CONTROL, DAT_IDENTITY, MSG_CLOSEDS, _dsIdentity) == TWRC_SUCCESS, "CLOSEDS");
        return Summary();
    }

    /// <summary>Native (DIB) transfer: checks the header, saves the DIB as a .bmp and computes the mean brightness.</summary>
    private static double TransferNative(string mode, bool gray, int imageWidth, int imageHeight)
    {
        string outputPath = Path.Combine(Path.GetTempPath(), "hpscan-twain-" + mode + ".bmp");
        IntPtr handleHolder = Marshal.AllocHGlobal(PendingXfersSize);
        Marshal.WriteIntPtr(handleHolder, 0, IntPtr.Zero);
        ushort returnCode = Call(DG_IMAGE, DAT_IMAGENATIVEXFER, MSG_GET, handleHolder);
        Check(returnCode == TWRC_XFERDONE, "NATIVE xfer -> XFERDONE");

        IntPtr dib = NativeMethods.GlobalLock(Marshal.ReadIntPtr(handleHolder, 0));
        int headerSize = Marshal.ReadInt32(dib, DibHeaderSizeOffset);
        int dibWidth = Marshal.ReadInt32(dib, DibWidthOffset);
        int dibHeight = Marshal.ReadInt32(dib, DibHeightOffset);
        int bitCount = Marshal.ReadInt16(dib, DibBitCountOffset);
        Check(headerSize == DibHeaderSize && dibWidth == imageWidth && dibHeight == imageHeight && bitCount == (gray ? 8 : 24), "DIB header " + dibWidth + "x" + dibHeight + " " + bitCount + "bpp");

        // An 8-bit DIB carries a 256-entry palette before the pixels; rows are padded to 4 bytes.
        int pixelOffset = DibHeaderSize + (bitCount == 8 ? DibPaletteSize : 0);
        int rowBytes = (dibWidth * bitCount / 8 + 3) & ~3;
        long sum = 0;
        for (int y = 0; y < dibHeight; y++)
        {
            for (int x = 0; x < dibWidth * bitCount / 8; x++)
            {
                sum += Marshal.ReadByte(dib, pixelOffset + y * rowBytes + x);
            }
        }

        double mean = sum / (double)(dibWidth * dibHeight * (bitCount / 8));
        byte[] all = new byte[pixelOffset + rowBytes * dibHeight];
        Marshal.Copy(dib, all, 0, all.Length);
        using (FileStream file = File.Create(outputPath))
        {
            BinaryWriter writer = new BinaryWriter(file);
            writer.Write((byte)'B');
            writer.Write((byte)'M');
            writer.Write(BitmapFileHeaderSize + all.Length);
            writer.Write(0);
            writer.Write(BitmapFileHeaderSize + pixelOffset);
            writer.Write(all);
        }

        Console.WriteLine("  saved " + outputPath);
        Check(Call(DG_CONTROL, DAT_PENDINGXFERS, MSG_ENDXFER, Marshal.AllocHGlobal(PendingXfersSize)) == TWRC_SUCCESS, "ENDXFER");
        return mean;
    }

    /// <summary>Memory transfer of 16-bit samples: reads buffers until XFERDONE and computes the mean brightness (0..255).</summary>
    private static double TransferMemory(int imageWidth, int imageHeight, int samplesPerPixel)
    {
        IntPtr memXfer = Marshal.AllocHGlobal(MemXferSize);
        IntPtr buffer = Marshal.AllocHGlobal(MemXferBufferLength);
        long sum = 0;
        long count = 0;
        ushort returnCode;
        int rows = 0;
        do
        {
            for (int i = 0; i < MemXferSize; i++)
            {
                Marshal.WriteByte(memXfer, i, 0);
            }

            Marshal.WriteInt32(memXfer, MemXferFlagsOffset, MemXferFlagsAppOwnsMemory);
            Marshal.WriteInt32(memXfer, MemXferLengthOffset, MemXferBufferLength);
            Marshal.WriteIntPtr(memXfer, MemXferMemoryOffset, buffer);
            returnCode = Call(DG_IMAGE, DAT_IMAGEMEMXFER, MSG_GET, memXfer);
            if (returnCode != TWRC_SUCCESS && returnCode != TWRC_XFERDONE)
            {
                Check(false, "MEMXFER rc=" + returnCode + " cc=" + ReadConditionCode());
                break;
            }

            int chunkRows = Marshal.ReadInt32(memXfer, MemXferRowsOffset);
            int bytesPerRow = Marshal.ReadInt32(memXfer, MemXferBytesPerRowOffset);
            rows += chunkRows;
            for (int y = 0; y < chunkRows; y++)
            {
                for (int k = 0; k < imageWidth * samplesPerPixel; k++)
                {
                    sum += (ushort)Marshal.ReadInt16(buffer, y * bytesPerRow + 2 * k);
                    count++;
                }
            }
        }
        while (returnCode == TWRC_SUCCESS);

        Check(returnCode == TWRC_XFERDONE && rows == imageHeight, "MEMXFER delivered " + rows + " rows, XFERDONE");
        double mean = count > 0 ? sum / (double)count / SixteenBitToByte : 0; // scale to 0..255
        Check(Call(DG_CONTROL, DAT_PENDINGXFERS, MSG_ENDXFER, Marshal.AllocHGlobal(PendingXfersSize)) == TWRC_SUCCESS, "ENDXFER");
        return mean;
    }
}
