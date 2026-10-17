using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using PowerLedger.Contracts;
using PowerLedger.Service.Households;
using Shouldly;

namespace PowerLedger.Service.Tests;

/// <summary>Windows' own DNS-SD on this PC's network: it announces a test instance, finds it by browsing and resolves it.</summary>
[Trait("Category", "Hardware")]
public sealed class WindowsDiscoveryTests
{
    [Fact]
    public async Task An_announced_instance_is_found_and_resolved_with_its_port_and_text()
    {
        var instance = "t" + Guid.NewGuid().ToString("N")[..15];
        using var discovery = new WindowsDiscovery(NullLogger.Instance);
        discovery.Register(instance, 50999, new Dictionary<string, string> { ["v"] = "1", ["name"] = "Test PC", ["tag"] = "0011223344556677" });
        try
        {
            FoundService? found = null;
            for (var attempt = 0; attempt < 5 && found is null; attempt++)
            {
                found = (await discovery.BrowseAsync(TimeSpan.FromSeconds(3))).FirstOrDefault(service => service.Instance == instance);
            }

            found.ShouldNotBeNull();
            found.Port.ShouldBe(50999);
            found.Address.ShouldNotBeNull();
            found.Txt["name"].ShouldBe("Test PC");
            found.Txt["tag"].ShouldBe("0011223344556677");
        }
        finally
        {
            discovery.Unregister();
        }
    }

    /// <summary>The category the service reads through the Network List Manager's vtables, held to what .NET's built-in COM
    /// reads, which the service used until it was compiled ahead of time (Plan AG).</summary>
    [Fact]
    public void The_network_category_is_the_one_the_network_list_manager_gives()
    {
        using var category = new WindowsNetworkCategory(NullLogger.Instance);

        var kind = Should.NotThrow(() => category.Kind);
        kind.ShouldBe(Reference());
    }

    /// <summary>The category as the service read it through .NET's built-in COM: Public wins, then Private.</summary>
    private static NetworkCategory Reference()
    {
        var manager = (INetworkListManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), throwOnError: true)!)!;
        var categories = new List<int>();
        try
        {
            var networks = manager.GetNetworks(1);
            while (networks.Next(1, out var network, out var fetched) == 0 && fetched == 1)
            {
                categories.Add(network.GetCategory());
                Marshal.ReleaseComObject(network);
            }
            Marshal.ReleaseComObject(networks);
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
        return categories.Contains(0) ? NetworkCategory.Public : categories.Contains(1) ? NetworkCategory.Private : NetworkCategory.None;
    }

    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        IEnumNetworks GetNetworks(int flags);
    }

    [ComImport, Guid("DCB00003-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IEnumNetworks
    {
        [DispId(-4)]
        object NewEnum { [return: MarshalAs(UnmanagedType.Interface)] get; }

        [PreserveSig]
        int Next(uint count, out INetwork network, out uint fetched);
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        string GetName();

        void SetName([MarshalAs(UnmanagedType.BStr)] string name);

        [return: MarshalAs(UnmanagedType.BStr)]
        string GetDescription();

        void SetDescription([MarshalAs(UnmanagedType.BStr)] string description);

        Guid GetNetworkId();

        int GetDomainType();

        [return: MarshalAs(UnmanagedType.Interface)]
        object GetNetworkConnections();

        void GetTimeCreatedAndConnected(out uint createdLow, out uint createdHigh, out uint connectedLow, out uint connectedHigh);

        bool IsConnectedToInternet { [return: MarshalAs(UnmanagedType.VariantBool)] get; }

        bool IsConnected { [return: MarshalAs(UnmanagedType.VariantBool)] get; }

        int GetConnectivity();

        int GetCategory();
    }
}
