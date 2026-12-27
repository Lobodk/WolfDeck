using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WolfDeck.Identity;
using WolfDeck.Transport;

namespace WolfDeck;

internal sealed class LanService(BoardRuntime board, PairedDeviceStore devices, string directory, TlsIdentityStore identityStore) : IDisposable
{
    private readonly LanApprovalStore approvals = new(directory);
    private readonly DeviceSessions sessions = new(devices.Authenticate, devices.Active, board: board.Handle, resource: board.Find);
    private readonly CancellationTokenSource closed = new();
    private Task? worker;
    private CancellationTokenSource? activeRun;
    private TaskCompletionSource<PrivateEndpoint?>? starting;
    private PrivateEndpoint? endpoint;

    internal PrivateEndpoint? Endpoint => Volatile.Read(ref endpoint);
    internal TlsIdentityStore Identity => identityStore;
    internal bool IsConnected(Guid id) => sessions.IsConnected(id);
    internal bool Revoke(Guid id) => sessions.Revoke(id, devices.Revoke);
    internal bool HasApproval => approvals.Load() is not null;

    internal async Task<PrivateEndpoint?> StartAsync(WindowsLan.Choice? choice = null)
    {
        if (closed.IsCancellationRequested) return null;
        if (choice is not null)
        {
            if (!choice.Endpoint.IsAvailable) return null;
            approvals.Save(new(choice.Adapter, choice.Network, choice.Endpoint.Address.ToString(), choice.Endpoint.Prefix));
            activeRun?.Cancel();
            if (worker is not null) await worker;
        }
        if (worker is not { IsCompleted: false })
        {
            var approval = approvals.Load();
            if (approval is null) return null;
            var ready = new TaskCompletionSource<PrivateEndpoint?>(TaskCreationOptions.RunContinuationsAsynchronously);
            starting = ready;
            activeRun?.Dispose();
            var run = activeRun = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            worker = Task.Run(() => Serve(approval, ready, run.Token));
        }
        return Endpoint ?? await starting!.Task;
    }

    private async Task Serve(LanApproval approval, TaskCompletionSource<PrivateEndpoint?> ready, CancellationToken token)
    {
        try
        {
            if (!IPAddress.TryParse(approval.Address, out var address)) return;
            var approved = new PrivateEndpoint(address, approval.Prefix, () => false);
            while (!token.IsCancellationRequested)
            {
                var choice = WindowsLan.Choices().FirstOrDefault(candidate =>
                    candidate.Adapter == approval.Adapter && candidate.Network == approval.Network &&
                    candidate.Endpoint.SameSubnet(approved) && candidate.Endpoint.IsAvailable);
                if (choice is null)
                {
                    ready.TrySetResult(null);
                    await Task.Delay(TimeSpan.FromSeconds(4), token);
                    continue;
                }

                using var identity = identityStore.LoadOrCreate();
                await using var host = sessions.Create(identity.Server, choice.Endpoint);
                await host.StartAsync(token);
                Volatile.Write(ref endpoint, choice.Endpoint);
                ready.TrySetResult(choice.Endpoint);
                try { await Announce(identity.ServerName, choice.Endpoint, token); }
                finally
                {
                    Volatile.Write(ref endpoint, null);
                    using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    await host.StopAsync(shutdown.Token);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or SocketException or InvalidOperationException
            or ArgumentException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            Volatile.Write(ref endpoint, null);
        }
        finally { ready.TrySetResult(null); }
    }

    private static async Task Announce(string name, PrivateEndpoint endpoint, CancellationToken token)
    {
        using var udp = TryMulticast(endpoint);
        var multicast = new IPEndPoint(IPAddress.Parse("239.255.47.41"), PrivateEndpoint.DiscoveryPort);
        var hint = Encoding.ASCII.GetBytes($"WD-LAN1 {name}");
        while (endpoint.IsAvailable)
        {
            try { if (udp is not null) await udp.SendAsync(hint, multicast, token); }
            catch (SocketException) { }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }

    private static UdpClient? TryMulticast(PrivateEndpoint endpoint)
    {
        UdpClient? udp = null;
        try
        {
            udp = new(new IPEndPoint(endpoint.Address, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, endpoint.Address.GetAddressBytes());
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
            return udp;
        }
        catch (SocketException)
        {
            udp?.Dispose();
            return null;
        }
    }

    public void Dispose() => closed.Cancel();
}
