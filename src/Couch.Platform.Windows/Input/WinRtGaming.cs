using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.System.WinRT;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// Windows.Gaming.Input's RawGameController, called through its COM interfaces directly, read
/// only. The .NET projection of WinRT needs a Windows-specific target framework for this project
/// and everything that references it (the shell, the tests, the tools, their output folders), so
/// the few calls the pad status needs are made by hand instead. The interface IDs and the order
/// of their methods are Windows' own (Windows.Gaming.winmd, Windows.Devices.winmd and
/// Windows.Foundation.winmd in System32\WinMetadata); <c>tests</c> cannot reach them, so
/// <c>maru-agent check pads</c> is the check on a real PC. Nothing here writes to a pad: no
/// rumble, no haptics, no light bar.
/// </summary>
internal static unsafe class WinRtGaming
{
    public static readonly Guid IRawGameControllerStatics = new("EB8D0792-E95A-4B19-AFC7-0A59F8BF759E");
    public static readonly Guid IRawGameController = new("7CAD6D91-A7E1-4F71-9A78-33E9C5DFEA62");
    public static readonly Guid IRawGameController2 = new("43C0C035-BB73-4756-A787-3ED6BEA617BD");
    public static readonly Guid IGameController = new("1BAF6522-5F64-42C5-8267-B9FE2215BFBD");
    public static readonly Guid IGameControllerBatteryInfo = new("DCECC681-3963-4DA6-955D-553F3B6F6161");

    private const string RawGameControllerClass = "Windows.Gaming.Input.RawGameController";

    // Slots in each interface's table: IUnknown (3) and IInspectable (3) come first.
    private const int QueryInterfaceSlot = 0, ReleaseSlot = 2;
    private const int StaticsRawGameControllers = 10;
    private const int VectorGetAt = 6, VectorSize = 7;
    private const int RawAxisCount = 6, RawButtonCount = 7, RawProductId = 9, RawVendorId = 10, RawSwitchCount = 11, RawGetButtonLabel = 12, RawGetCurrentReading = 13;
    private const int Raw2NonRoamableId = 7;
    private const int GameControllerIsWireless = 13;
    private const int BatteryInfoTryGetReport = 6;
    private const int ReportFullCharge = 8, ReportRemaining = 9, ReportStatus = 10;
    private const int ReferenceValue = 6;

    // CsWin32 gives this one an object out parameter (a runtime callable wrapper); the raw pointer is wanted here.
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(HSTRING activatableClassId, Guid* iid, nint* factory);

    private static void** Table(nint p) => *(void***)p;

    public static void Release(nint p)
    {
        if (p != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Table(p)[ReleaseSlot])(p);
    }

    public static nint Query(nint p, Guid iid)
    {
        nint result = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Table(p)[QueryInterfaceSlot])(p, &iid, &result);
        return hr < 0 ? 0 : result;
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"Windows.Gaming.Input: {what} failed", hr);
    }

    /// <summary>The RawGameController class's statics (IRawGameControllerStatics); the caller releases it.</summary>
    public static nint Statics()
    {
        // RO_INIT_MULTITHREADED; an apartment the thread already has is fine (S_FALSE, RPC_E_CHANGED_MODE).
        PInvoke.RoInitialize(RO_INIT_TYPE.RO_INIT_MULTITHREADED);
        HSTRING name = default;
        fixed (char* chars = RawGameControllerClass)
            Check(PInvoke.WindowsCreateString(chars, (uint)RawGameControllerClass.Length, &name), "WindowsCreateString");
        try
        {
            Guid iid = IRawGameControllerStatics;
            nint factory;
            Check(RoGetActivationFactory(name, &iid, &factory), "RoGetActivationFactory");
            return factory;
        }
        finally
        {
            PInvoke.WindowsDeleteString(name);
        }
    }

    /// <summary>Every raw game controller Windows knows now (IRawGameController each, AddRef'd: the caller releases them).</summary>
    public static List<nint> Controllers(nint statics)
    {
        nint vector = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Table(statics)[StaticsRawGameControllers])(statics, &vector), "RawGameControllers");
        var list = new List<nint>();
        try
        {
            uint size = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Table(vector)[VectorSize])(vector, &size), "Size");
            for (uint i = 0; i < size; i++)
            {
                nint item = 0;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Table(vector)[VectorGetAt])(vector, i, &item) >= 0 && item != 0) list.Add(item);
            }
        }
        finally
        {
            Release(vector);
        }
        return list;
    }

    public static ushort VendorId(nint raw) => GetUShort(raw, RawVendorId);

    public static ushort ProductId(nint raw) => GetUShort(raw, RawProductId);

    public static int ButtonCount(nint raw) => GetInt(raw, RawButtonCount);

    public static int SwitchCount(nint raw) => GetInt(raw, RawSwitchCount);

    public static int AxisCount(nint raw) => GetInt(raw, RawAxisCount);

    public static int ButtonLabel(nint raw, int index)
    {
        int label = 0;
        return ((delegate* unmanaged[Stdcall]<nint, int, int*, int>)Table(raw)[RawGetButtonLabel])(raw, index, &label) < 0 ? 0 : label;
    }

    /// <summary>The current reading into the given arrays (WinRT's boolean is one byte); false when Windows refused.</summary>
    public static bool Reading(nint raw, byte[] buttons, int[] switches, double[] axes)
    {
        ulong timestamp;
        fixed (byte* b = buttons)
        fixed (int* s = switches)
        fixed (double* a = axes)
        {
            return ((delegate* unmanaged[Stdcall]<nint, uint, byte*, uint, int*, uint, double*, ulong*, int>)Table(raw)[RawGetCurrentReading])(
                raw, (uint)buttons.Length, b, (uint)switches.Length, s, (uint)axes.Length, a, &timestamp) >= 0;
        }
    }

    /// <summary>The controller's id that stays the same while it is connected (IRawGameController2.NonRoamableId), or null.</summary>
    public static string? NonRoamableId(nint raw) => String2(raw, Raw2NonRoamableId);

    /// <summary>Wireless (true), wired (false), or null when Windows would not say.</summary>
    public static bool? IsWireless(nint raw)
    {
        nint gc = Query(raw, IGameController);
        if (gc == 0) return null;
        try
        {
            byte value = 0;
            return ((delegate* unmanaged[Stdcall]<nint, byte*, int>)Table(gc)[GameControllerIsWireless])(gc, &value) < 0 ? null : value != 0;
        }
        finally
        {
            Release(gc);
        }
    }

    /// <summary>The battery report: remaining and full charge in mWh (either may be missing) and BatteryStatus; null with no report.</summary>
    public static (int? Remaining, int? Full, int Status)? Battery(nint raw)
    {
        nint info = Query(raw, IGameControllerBatteryInfo);
        if (info == 0) return null;
        nint report = 0;
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Table(info)[BatteryInfoTryGetReport])(info, &report) < 0 || report == 0) return null;
            int status = 0;
            ((delegate* unmanaged[Stdcall]<nint, int*, int>)Table(report)[ReportStatus])(report, &status);
            return (Reference(report, ReportRemaining), Reference(report, ReportFullCharge), status);
        }
        finally
        {
            Release(report);
            Release(info);
        }
    }

    private static int? Reference(nint report, int slot)
    {
        nint reference = 0;
        if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Table(report)[slot])(report, &reference) < 0 || reference == 0) return null;
        try
        {
            int value = 0;
            return ((delegate* unmanaged[Stdcall]<nint, int*, int>)Table(reference)[ReferenceValue])(reference, &value) < 0 ? null : value;
        }
        finally
        {
            Release(reference);
        }
    }

    private static ushort GetUShort(nint p, int slot)
    {
        ushort value = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, ushort*, int>)Table(p)[slot])(p, &value), "a property");
        return value;
    }

    private static int GetInt(nint p, int slot)
    {
        int value = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Table(p)[slot])(p, &value), "a property");
        return value;
    }

    private static string? String2(nint raw, int slot)
    {
        nint r2 = Query(raw, IRawGameController2);
        if (r2 == 0) return null;
        try
        {
            HSTRING s = default;
            if (((delegate* unmanaged[Stdcall]<nint, HSTRING*, int>)Table(r2)[slot])(r2, &s) < 0) return null;
            try
            {
                uint length = 0;
                var chars = PInvoke.WindowsGetStringRawBuffer(s, &length);
                return chars.Value is null ? "" : new string(chars.Value, 0, (int)length);
            }
            finally
            {
                PInvoke.WindowsDeleteString(s);
            }
        }
        finally
        {
            Release(r2);
        }
    }
}
