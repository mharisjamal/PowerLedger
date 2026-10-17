using System.Runtime.InteropServices;

namespace PowerLedger.Updates;

/// <summary>Whether the connection this PC uses charges for what it carries.</summary>
internal interface IConnectionCost
{
    /// <summary>True when Windows says the connection is metered. A cost Windows won't give counts as unmetered, which is
    /// how PowerLedger behaved before it asked at all.</summary>
    bool Metered { get; }
}

/// <summary>
/// Windows' network list (spec §13): the cost of the connection the machine uses now. Everything but "unrestricted" and
/// "unknown" counts as metered — a fixed allowance, paying by the byte, roaming, or near or over the limit — because
/// Windows itself treats those as data the user pays for. Congestion alone is not about money.
/// </summary>
internal sealed unsafe class ConnectionCost : IConnectionCost
{
    private const uint Fixed = 0x2;
    private const uint Variable = 0x4;
    private const uint OverDataLimit = 0x10000;
    private const uint Roaming = 0x40000;
    private const uint ApproachingDataLimit = 0x80000;

    /// <summary>netlistmgr.h's NetworkListManager and its INetworkCostManager, whose GetCost follows IUnknown's three.</summary>
    private static readonly Guid NetworkListManager = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");
    private static readonly Guid NetworkCostManager = new("DCB00008-570F-4A9B-8D69-199FDBA5723B");
    private const int GetCostSlot = 3;
    private const int ReleaseSlot = 2;

    /// <summary>CLSCTX_SERVER and COINIT_MULTITHREADED.</summary>
    private const int AnyServer = 0x15;
    private const int MultiThreaded = 0;

    /// <summary>Asked through the interface's vtable, as the service, compiled ahead of time (Plan AG), has no built-in COM,
    /// in COM's multithreaded apartment, joined for the call and left after it; a thread already in an apartment asks from
    /// there.</summary>
    public bool Metered
    {
        get
        {
            var joined = CoInitializeEx(IntPtr.Zero, MultiThreaded) >= 0;
            var manager = IntPtr.Zero;
            try
            {
                var classId = NetworkListManager;
                var interfaceId = NetworkCostManager;
                if (CoCreateInstance(&classId, IntPtr.Zero, AnyServer, &interfaceId, &manager) < 0) return false;
                uint cost;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr, int>)Slot(manager, GetCostSlot))(manager, &cost, IntPtr.Zero) < 0) return false;
                return IsMetered(cost);
            }
            finally
            {
                // No answer above is false: a connection nobody pays by the byte for.
                if (manager != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(manager, ReleaseSlot))(manager);
                if (joined) CoUninitialize();
            }
        }
    }

    /// <summary>NLM_CONNECTION_COST's flags, as money rather than speed.</summary>
    internal static bool IsMetered(uint cost) => (cost & (Fixed | Variable | OverDataLimit | Roaming | ApproachingDataLimit)) != 0;

    private static IntPtr Slot(IntPtr instance, int slot) => (*(IntPtr**)instance)[slot];

    [DllImport("ole32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoCreateInstance(Guid* classId, IntPtr outer, int context, Guid* interfaceId, IntPtr* instance);

    [DllImport("ole32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoInitializeEx(IntPtr reserved, int coInit);

    [DllImport("ole32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CoUninitialize();
}
