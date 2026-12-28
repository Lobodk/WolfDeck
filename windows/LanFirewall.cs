using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CSharp.RuntimeBinder;
using WolfDeck.Identity;
using WolfDeck.Transport;

namespace WolfDeck;

internal static class LanFirewall
{
    internal const string Command = "--authorize-lan-firewall";
    internal static string Ports => $"{PrivateEndpoint.SessionPort},{PrivateEndpoint.PairingPort}";
    private const int Tcp = 6, Inbound = 1, Allow = 1;
    internal enum Result { Ready, Cancelled, Unavailable }

    internal static bool Configured(WindowsLan.Choice choice)
    {
        try { return Apply(choice, create: false); }
        catch (Exception error) when (FirewallError(error)) { return false; }
    }

    internal static async Task<Result> Configure(WindowsLan.Choice choice)
    {
        if (Configured(choice)) return Result.Ready;
        if (!choice.Endpoint.IsAvailable) return Result.Unavailable;
        try { return Apply(choice, create: true) && Configured(choice) ? Result.Ready : Result.Unavailable; }
        catch (UnauthorizedAccessException) { }
        catch (COMException error) when ((uint)error.HResult == 0x80070005) { }
        catch (Exception error) when (FirewallError(error)) { return Result.Unavailable; }
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            foreach (string value in new[] { Command, choice.Adapter.ToString("D"), choice.Network.ToString("D"),
                choice.Endpoint.Address.ToString(), choice.Endpoint.Prefix.ToString(CultureInfo.InvariantCulture),
                choice.Public ? "public" : "private" })
                start.ArgumentList.Add(value);
            using var child = Process.Start(start);
            if (child is null) return Result.Unavailable;
            await child.WaitForExitAsync();
            return child.ExitCode == 0 && choice.Endpoint.IsAvailable && Configured(choice) ? Result.Ready : Result.Unavailable;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { return Result.Cancelled; }
        catch (Exception error) when (FirewallError(error)) { return Result.Unavailable; }
    }

    internal static int RunElevated(string[] args)
    {
        if (args is not [Command, var adapterId, var networkId, var address, var prefix, var profile] ||
            !Guid.TryParseExact(adapterId, "D", out var adapter) || !Guid.TryParseExact(networkId, "D", out var network) ||
            !IPAddress.TryParse(address, out var ip) || ip.ToString() != address ||
            !int.TryParse(prefix, NumberStyles.None, CultureInfo.InvariantCulture, out int bits) ||
            bits is < 8 or > 30 || profile is not ("public" or "private"))
            return 2;
        try
        {
            var approval = new LanApproval(adapter, network, address, bits, profile == "public");
            var choice = WindowsLan.Choices().FirstOrDefault(candidate =>
                candidate.Endpoint.Address.Equals(ip) && WindowsLan.Matches(approval, candidate));
            return choice is not null && Apply(choice, create: true) ? 0 : 1;
        }
        catch (Exception error) when (FirewallError(error)) { return 1; }
    }

    private static bool Apply(WindowsLan.Choice choice, bool create)
    {
        if (!choice.Endpoint.IsAvailable) return false;
        var executable = Environment.ProcessPath ?? throw new IOException("Missing executable path.");
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{executable.ToUpperInvariant()}|{choice.Adapter:D}|{choice.Network:D}|{choice.Public}|{choice.Endpoint.Subnet}")));
        string name = "WolfDeck LAN " + id;
        int profile = choice.Public ? 4 : 2;
        string subnet = choice.Endpoint.Subnet;
        object? policy = null, rules = null, rule = null;
        try
        {
            policy = Com("HNetCfg.FwPolicy2");
            rules = ((dynamic)policy).Rules;
            try { rule = ((dynamic)rules).Item(name); }
            catch (COMException error) when ((uint)error.HResult == 0x80070002) { }
            if (rule is not null) return Exact(rule, executable, subnet, profile, choice.Name);
            if (!create || !choice.Endpoint.IsAvailable) return false;
            rule = Com("HNetCfg.FWRule");
            dynamic entry = rule;
            entry.Name = name;
            entry.Description = "WolfDeck · Local TLS pairing and sessions";
            entry.Grouping = "WolfDeck";
            entry.ApplicationName = executable;
            entry.Protocol = Tcp;
            entry.LocalPorts = Ports;
            entry.LocalAddresses = subnet;
            entry.RemoteAddresses = subnet;
            entry.Interfaces = new object[] { choice.Name };
            entry.Profiles = profile;
            entry.Direction = Inbound;
            entry.Action = Allow;
            entry.EdgeTraversal = false;
            entry.Enabled = true;
            if (!choice.Endpoint.IsAvailable || !Exact(rule, executable, subnet, profile, choice.Name)) return false;
            ((dynamic)rules).Add(entry);
            return true;
        }
        finally
        {
            if (rule is not null) Marshal.ReleaseComObject(rule);
            if (rules is not null) Marshal.ReleaseComObject(rules);
            if (policy is not null) Marshal.ReleaseComObject(policy);
        }
    }

    private static bool Exact(object rule, string executable, string subnet, int profile, string adapter)
    {
        dynamic entry = rule;
        object interfaces = entry.Interfaces;
        return interfaces is Array { Length: 1 } values &&
            string.Equals(values.Cast<object>().Single() as string, adapter, StringComparison.OrdinalIgnoreCase) &&
            string.Equals((string)entry.ApplicationName, executable, StringComparison.OrdinalIgnoreCase) &&
            (bool)entry.Enabled && !(bool)entry.EdgeTraversal && (int)entry.Profiles == profile &&
            (int)entry.Direction == Inbound && (int)entry.Protocol == Tcp && (int)entry.Action == Allow &&
            (string)entry.LocalPorts == Ports && SameRange((string)entry.LocalAddresses, subnet) &&
            SameRange((string)entry.RemoteAddresses, subnet);
    }

    private static bool SameRange(string value, string subnet)
    {
        if (value == subnet) return true;
        string[] pair = subnet.Split('/');
        int bits = int.Parse(pair[1], CultureInfo.InvariantCulture);
        var mask = uint.MaxValue << (32 - bits);
        return value == $"{pair[0]}/{mask >> 24}.{(mask >> 16) & 255}.{(mask >> 8) & 255}.{mask & 255}";
    }

    private static object Com(string name) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(name, throwOnError: true)!)!;

    private static bool FirewallError(Exception error) => error is COMException or InvalidCastException or
        Win32Exception or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or RuntimeBinderException;
}
