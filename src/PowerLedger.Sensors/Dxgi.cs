using System.Runtime.InteropServices;

namespace PowerLedger.Sensors;

/// <summary>One graphics adapter as DXGI describes it.</summary>
/// <param name="Description">The adapter's name, e.g. "AMD Radeon RX 7800 XT".</param>
/// <param name="VendorId">The PCI vendor: 0x1002 is AMD, 0x8086 Intel, 0x10DE NVIDIA.</param>
/// <param name="DedicatedBytes">Memory of its own. Processor graphics report a small carve-out of system memory.</param>
/// <param name="LuidLow">The low half of the adapter's LUID, which names it in the GPU Engine counters until its driver restarts.</param>
/// <param name="LuidHigh">The high half of the LUID.</param>
/// <param name="Software">A software rasteriser, such as the Microsoft Basic Render Driver.</param>
/// <param name="DeviceId">The PCI device id, e.g. 0x06D8 for a Quadro 6000, which tells one maker's cards apart; 0 when unknown.</param>
public sealed record GpuAdapter(string Description, uint VendorId, ulong DedicatedBytes, uint LuidLow, int LuidHigh, bool Software, uint DeviceId = 0)
{
    /// <summary>How the GPU Engine counter instances name this adapter, e.g. "luid_0x00000000_0x0000D1A4".</summary>
    public string CounterLuid => FormattableString.Invariant($"luid_0x{LuidHigh:X8}_0x{LuidLow:X8}");
}

/// <summary>
/// The graphics adapters Windows lists, through DXGI. Taking the list wakes a switched-off discrete GPU for most of a
/// second, as measured on the development laptop, while asking whether a list is still current wakes nothing; so the
/// list is kept, and taken again only when a driver has restarted or an adapter has come or gone. DXGI's interfaces are
/// called through their vtables, at the slots dxgi.h declares their methods in: the service is compiled ahead of time
/// (Plan AG), which has no built-in COM. Single-threaded: the sampling loop owns it.
/// </summary>
internal sealed unsafe class DxgiAdapters : IDisposable
{
    /// <summary>DXGI_ERROR_NOT_FOUND: there is no adapter at this index, so the list is complete.</summary>
    private const int NotFound = unchecked((int)0x887A0002);

    /// <summary>DXGI_ADAPTER_FLAG_SOFTWARE.</summary>
    private const uint SoftwareFlag = 2;

    /// <summary>IDXGIFactory1's slots after IUnknown's three, IDXGIObject's four and IDXGIFactory's five.</summary>
    private const int EnumAdapters1Slot = 12;
    private const int IsCurrentSlot = 13;

    /// <summary>IDXGIAdapter1's GetDesc1, after IUnknown's three, IDXGIObject's four and IDXGIAdapter's three.</summary>
    private const int GetDesc1Slot = 10;

    private const int ReleaseSlot = 2;

    private static readonly Guid FactoryInterface = new("770aae78-f26f-4dba-a829-253c83d1b387");

    /// <summary>The IDXGIFactory1 the list came from, which says whether it is still current.</summary>
    private IntPtr _factory;
    private IReadOnlyList<GpuAdapter> _adapters = [];

    /// <summary>The adapters as Windows lists them now. Throws when DXGI will not answer.</summary>
    public IReadOnlyList<GpuAdapter> Current()
    {
        if (_factory != IntPtr.Zero && IsCurrent(_factory)) return _adapters;
        Release();
        var id = FactoryInterface;
        IntPtr factory;
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(&id, &factory));
        _factory = factory;
        _adapters = List(factory);
        return _adapters;
    }

    public void Dispose() => Release();

    private static List<GpuAdapter> List(IntPtr factory)
    {
        var adapters = new List<GpuAdapter>();
        for (uint index = 0; ; index++)
        {
            IntPtr adapter;
            var result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(factory, EnumAdapters1Slot))(factory, index, &adapter);
            if (result == NotFound) return adapters;
            Marshal.ThrowExceptionForHR(result);
            try
            {
                AdapterDesc1 desc;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)Slot(adapter, GetDesc1Slot))(adapter, &desc));
                adapters.Add(new GpuAdapter(
                    new string(desc.Description), desc.VendorId, desc.DedicatedVideoMemory,
                    desc.LuidLowPart, desc.LuidHighPart, (desc.Flags & SoftwareFlag) != 0, desc.DeviceId));
            }
            finally
            {
                ReleaseInterface(adapter);
            }
        }
    }

    private static bool IsCurrent(IntPtr factory) => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(factory, IsCurrentSlot))(factory) != 0;

    private void Release()
    {
        if (_factory == IntPtr.Zero) return;
        ReleaseInterface(_factory);
        _factory = IntPtr.Zero;
    }

    private static void ReleaseInterface(IntPtr unknown) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(unknown, ReleaseSlot))(unknown);

    private static IntPtr Slot(IntPtr instance, int slot) => (*(IntPtr**)instance)[slot];

    [DllImport("dxgi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDXGIFactory1(Guid* iid, IntPtr* factory);

    /// <summary>DXGI_ADAPTER_DESC1, as dxgi.h lays it out.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LuidLowPart;
        public int LuidHighPart;
        public uint Flags;
    }
}
