using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using WolfDeck.Identity;
using WolfDeck.Transport;

namespace WolfDeck;

internal static class WindowsLan
{
    private sealed record Profile(Guid Id, string Name, bool Public);

    internal sealed record Choice(string Name, string Label, Guid Adapter, Guid Network, bool Public, bool Gateway, PrivateEndpoint Endpoint)
    {
        internal LanApproval Approval => new(Adapter, Network, Endpoint.Address.ToString(), Endpoint.Prefix, Public);
    }

    internal static bool Matches(LanApproval approval, Choice choice) =>
        approval.Adapter == choice.Adapter && approval.Network == choice.Network && approval.Public == choice.Public &&
        IPAddress.TryParse(approval.Address, out var address) &&
        choice.Endpoint.SameSubnet(new PrivateEndpoint(address, approval.Prefix, () => false));

    internal static IReadOnlyList<Choice> Choices()
    {
        var choices = new List<Choice>();
        var profiles = Profiles();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(IsPhysicalCandidate))
        {
            if (!Guid.TryParse(adapter.Id, out var adapterId) || !profiles.TryGetValue(adapterId, out var network))
                continue;
            foreach (var address in adapter.GetIPProperties().UnicastAddresses
                .Where(x => x.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
            {
                var ip = address.Address;
                var prefix = address.PrefixLength;
                try
                {
                    bool gateway = adapter.GetIPProperties().GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                    choices.Add(new Choice(adapter.Name, network.Name, adapterId, network.Id, network.Public, gateway, new PrivateEndpoint(ip, prefix, () =>
                        Profiles().TryGetValue(adapterId, out var current) && current.Id == network.Id &&
                        current.Public == network.Public &&
                        NetworkInterface.GetAllNetworkInterfaces().Where(IsPhysicalCandidate).Any(candidate =>
                            candidate.Id == adapter.Id && candidate.GetIPProperties().UnicastAddresses.Any(entry =>
                                entry.Address.Equals(ip) && entry.PrefixLength == prefix)))));
                }
                catch (ArgumentException) { }
            }
        }
        return choices.OrderByDescending(c => c.Gateway).ThenBy(c => c.Public).ThenBy(c => c.Name).ToArray();
    }

    private static bool IsPhysicalCandidate(NetworkInterface adapter) =>
        adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType is
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet;

    private static Dictionary<Guid, Profile> Profiles()
    {
        var profiles = new Dictionary<Guid, Profile>();
        var denied = new HashSet<Guid>();
        object? manager = null;
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(
                new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), throwOnError: true)!);
            foreach (object raw in ((dynamic)manager!).GetNetworkConnections())
            {
                try
                {
                    var connection = (NetworkConnection)raw;
                    if (!connection.IsConnected()) continue;
                    Guid adapter = connection.GetAdapterId();
                    var network = connection.GetNetwork();
                    try
                    {
                        int category = network.GetCategory();
                        Guid id = network.GetNetworkId();
                        if (category is not (0 or 1) || id == Guid.Empty || profiles.ContainsKey(adapter))
                            denied.Add(adapter);
                        else
                            profiles.Add(adapter, new(id, network.GetName(), category == 0));
                    }
                    finally { Marshal.ReleaseComObject(network); }
                }
                finally { Marshal.ReleaseComObject(raw); }
            }
            foreach (var adapter in denied) profiles.Remove(adapter);
            return profiles;
        }
        catch (Exception error) when (error is COMException or InvalidCastException or
            Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return new();
        }
        finally
        {
            if (manager is not null) Marshal.ReleaseComObject(manager);
        }
    }

    // SDK netlistmgr.h: preserve the dual-interface vtable order. GUID results
    // cannot be marshalled via late-bound IDispatch on this Windows version.
    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface NetworkConnection
    {
        Network GetNetwork();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
        int GetConnectivity();
        Guid GetConnectionId();
        Guid GetAdapterId();
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface Network
    {
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string value);
        [return: MarshalAs(UnmanagedType.BStr)] string GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.BStr)] string value);
        Guid GetNetworkId();
        int GetDomainType();
        [return: MarshalAs(UnmanagedType.Interface)] object GetNetworkConnections();
        void GetTimeCreatedAndConnected(out uint a, out uint b, out uint c, out uint d);
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
        int GetConnectivity();
        int GetCategory();
    }
}
