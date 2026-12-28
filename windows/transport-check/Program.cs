using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using WolfDeck.Transport;
using WolfDeck;

if (args is ["--reload", ..])
{
    IdentityChecks.Reload(args);
    return;
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
if (args is ["--lan-profile-check", ("public" or "private") and var profile, .. var java])
{
    using var fixture = IdentityChecks.Create();
    await LanProfileChecks.Run(profile == "public", fixture, java, CreateHttp, timeout.Token);
    return;
}
if (args is ["--phase4-check"])
{
    using var fixture = IdentityChecks.Create();
    await IntegrationChecks.Run(fixture.BoardDirectory, timeout.Token);
    return;
}
if (args is ["--board-check"])
{
    using var fixture = IdentityChecks.Create();
    await BoardChecks.Run(fixture.BoardDirectory, timeout.Token);
    return;
}
if (args is [("--emulator-fixture" or "--emulator-board" or "--emulator-actions" or "--emulator-monitor" or "--emulator-design" or "--emulator-adaptive" or "--emulator-premium"), var emulatorOutput, ..])
{
    using var fixture = IdentityChecks.Create();
    var store = new WolfDeck.Identity.PairedDeviceStore(fixture.DeviceDirectory);
    using var pair = new PairingSession(store.Register);
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
    using var browser = new TcpListener(IPAddress.Loopback, 0);
    using var integrations = args[0] is "--emulator-monitor" or "--emulator-design" or "--emulator-premium"
        ? new IntegrationHub(new WolfDeck.Identity.IntegrationCredentials(Path.Combine(fixture.BoardDirectory, "integrations"))) : null;
    Task? browserCheck = null;
    BoardRuntime? board = args[0] == "--emulator-board"
        ? BoardChecks.CreateEmulatorBoard(fixture.BoardDirectory, Path.GetDirectoryName(emulatorOutput)!) : null;
    if (args[0] == "--emulator-actions")
    {
        browser.Start();
        browserCheck = ObserveBrowser(browser, deadline.Token);
        board = BoardChecks.CreateEmulatorActions(fixture.BoardDirectory, ((IPEndPoint)browser.LocalEndpoint).Port,
            args.Length == 3 ? args[2] : null);
    }
    if (args is ["--emulator-premium", _, var showcaseMedia])
        board = new(AdaptiveFixture.CreateShowcase(fixture.BoardDirectory, showcaseMedia),
            new BoardAssets(Path.Combine(fixture.BoardDirectory, "media")), integrations);
    else if (integrations is not null) board = BoardChecks.CreateDenseBoard(fixture.BoardDirectory, integrations, args[0] == "--emulator-design");
    if (args[0] == "--emulator-adaptive")
        board = new(AdaptiveFixture.Create(fixture.BoardDirectory), new BoardAssets(Path.Combine(fixture.BoardDirectory, "media")));
    pair.ConfirmationRequested += prompt =>
    {
        Console.WriteLine($"Test confirmation: {prompt.Code}");
        _ = Task.Run(() =>
        {
            if (Console.ReadLine() == prompt.Code) pair.Decide(prompt.AttemptId, true);
        });
    };
    var sessions = new DeviceSessions((id, bearer) =>
    {
        bool valid = store.Authenticate(id, bearer);
        if (valid) Console.WriteLine("Emulator credential accepted");
        return valid;
    }, store.Active, board: board is null ? null : board.Handle, resource: board is null ? null : board.Find);
    await using var pairingHost = LoopbackProbe.CreateHost(fixture.Renewed.Server, port: PrivateEndpoint.PairingPort);
    await using var sessionHost = LoopbackProbe.CreateHost(fixture.Renewed.Server, port: PrivateEndpoint.SessionPort);
    if (args[0] == "--emulator-premium")
        sessionHost.Use(async (context, next) =>
        {
            if (context.Request.Path == "/v1/session" && context.WebSockets.IsWebSocketRequest)
                Console.WriteLine("Emulator WebSocket requested");
            await next(context);
        });
    LoopbackPairing.Map(pairingHost, pair);
    sessions.Map(sessionHost, context => IPAddress.IsLoopback(context.Connection.RemoteIpAddress!));
    await pairingHost.StartAsync();
    await sessionHost.StartAsync();
    var emulator = new PrivateEndpoint(IPAddress.Parse("10.0.2.2"), 24, () => true);
    File.WriteAllBytes(emulatorOutput, pair.CreateQr(fixture.Renewed.ServerName, 47440,
        fixture.Renewed.Authority.RawData, emulator).Png);
    try { await Task.Delay(Timeout.InfiniteTimeSpan, deadline.Token); }
    catch (OperationCanceledException) { }
    if (browserCheck is not null) await browserCheck;
    return;
}
static async Task ObserveBrowser(TcpListener listener, CancellationToken token)
{
    try
    {
        while (!token.IsCancellationRequested)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            await using var stream = client.GetStream();
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(4));
            var data = new byte[4096];
            int total = 0;
            try
            {
                while (total < data.Length)
                {
                    int count = await stream.ReadAsync(data.AsMemory(total), requestTimeout.Token);
                    if (count == 0) break;
                    total += count;
                    if (data.AsSpan(0, total).IndexOf("\r\n\r\n"u8) >= 0) break;
                }
                if (!data.AsSpan(0, total).StartsWith("GET /wolfdeck-test HTTP/"u8)) continue;
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 13\r\nConnection: close\r\n\r\nWolfDeck test"u8.ToArray(), token);
                Console.WriteLine("PASS default browser reached the local URL after Android action");
                return;
            }
            catch (Exception error) when (error is IOException or OperationCanceledException) { }
        }
    }
    catch (OperationCanceledException) { }
}
if (args is ["--scanner-fixture", var output])
{
    using var fixture = IdentityChecks.Create();
    using var pairing = new PairingSession((_, _) => throw new InvalidOperationException("Fixture only"));
    var png = pairing.CreateQr(fixture.Renewed.ServerName, 47440, fixture.Renewed.Authority.RawData);
    File.WriteAllBytes(output, png.Png);
    var lan = new PrivateEndpoint(IPAddress.Parse("192.168.10.3"), 24, () => true);
    File.WriteAllBytes(Path.ChangeExtension(output, ".lan.png"),
        pairing.CreateQr(fixture.Renewed.ServerName, 47440, fixture.Renewed.Authority.RawData, lan).Png);
    return;
}
var token = timeout.Token;
using var identities = IdentityChecks.Create();
await BoardChecks.Run(identities.BoardDirectory, token);
await identities.CheckRestartAndFailures(token);
await SessionChecks.Run(identities.Renewed, identities.DeviceDirectory, CreateHttp, args, token);

var firstAddress = IPAddress.Loopback;
var secondAddress = IPAddress.Parse("127.0.0.2");
const string ping = """{"v":1,"type":"probe.ping","id":"975f0114-5c45-4dfb-8603-49bc6b809fc1","payload":{}}""";
const int windowsLimit = 16 * 1024;

await using var server = LoopbackProbe.Create(identities.Original.Server, firstAddress);
await server.StartAsync(token);
var name = identities.Original.ServerName;
var endpoint = Address(server.Services, name, firstAddress);
using var trustedHttp = CreateHttp(identities.Original.Authority, firstAddress);
using var untrustedHttp = CreateHttp(identities.OtherInstallation.Authority, firstAddress);
var wrongName = identities.OtherInstallation.ServerName;

using (var client = CreateSocket())
{
    await client.ConnectAsync(endpoint, trustedHttp, token);
    var exact = Encoding.UTF8.GetBytes(ping.PadRight(windowsLimit));
    await client.SendAsync(exact.AsMemory(0, 8_192), WebSocketMessageType.Text, false, token);
    await client.SendAsync(exact.AsMemory(8_192), WebSocketMessageType.Text, true, token);
    await Expect(client, "probe.pong");
    Console.WriteLine("PASS DNS SAN and exact 16 KiB fragmented JSON");

    foreach (var (bad, expected) in new[]
    {
        ("{", "invalid_message"),
        (ping.Replace("\"v\":1", "\"v\":1,\"v\":1"), "invalid_message"),
        (ping.Replace("\"v\":1", "\"v\":2"), "unsupported_version"),
        (ping.Replace("probe.ping", "action.run"), "unsupported_type")
    })
    {
        await client.SendAsync(Encoding.UTF8.GetBytes(bad).AsMemory(), WebSocketMessageType.Text, true, token);
        await Expect(client, "error", expected);
    }
    Console.WriteLine("PASS malformed JSON, duplicate fields, version and type");

    await client.SendAsync(exact.AsMemory(0, 8_192), WebSocketMessageType.Text, false, token);
    await client.SendAsync(exact.AsMemory(8_192), WebSocketMessageType.Text, false, token);
    await client.SendAsync(new byte[] { 32 }.AsMemory(), WebSocketMessageType.Text, false, token);
    var closed = await client.ReceiveAsync(new byte[256].AsMemory(), token);
    Require(closed.MessageType == WebSocketMessageType.Close &&
            client.CloseStatus == WebSocketCloseStatus.MessageTooBig, "Expected close 1009 before final fragment");
    Console.WriteLine("PASS Windows rejects 16 KiB + 1 byte before FIN");
}
await RejectCertificate(endpoint, untrustedHttp, "untrusted CA");
var mismatched = new UriBuilder(endpoint) { Host = wrongName }.Uri;
await RejectCertificate(mismatched, trustedHttp, "wrong DNS SAN");
if (args.Length == 3)
{
    await CheckJvm(endpoint, firstAddress, identities.Original.Authority, true);
    await CheckJvm(endpoint, firstAddress, identities.OtherInstallation.Authority, false);
    await CheckJvm(mismatched, firstAddress, identities.Original.Authority, false);
}
await server.StopAsync(token);

await using var renewedServer = LoopbackProbe.Create(identities.Renewed.Server, secondAddress);
await renewedServer.StartAsync(token);
var renewedEndpoint = Address(renewedServer.Services, name, secondAddress);
using var pinnedHttp = CreateHttp(identities.Original.Authority, secondAddress);
using (var client = CreateSocket())
{
    await client.ConnectAsync(renewedEndpoint, pinnedHttp, token);
    await client.SendAsync(Encoding.UTF8.GetBytes(ping).AsMemory(), WebSocketMessageType.Text, true, token);
    await Expect(client, "probe.pong");
    Console.WriteLine("PASS renewed leaf at a different loopback IP with the same SAN and CA");
}
if (args.Length == 3)
{
    await CheckJvm(renewedEndpoint, secondAddress, identities.Original.Authority, true);
    await PairingChecks.Run(identities, args, CreateHttp, token);
}

async Task CheckJvm(Uri uri, IPAddress address, X509Certificate2 ca, bool shouldConnect)
{
    var start = new ProcessStartInfo(args[0]) { UseShellExecute = false };
    foreach (var arg in new[]
    {
        "-cp", args[1], args[2], uri.Host, address.ToString(), uri.Port.ToString(),
        Convert.ToBase64String(ca.RawData), shouldConnect.ToString()
    })
        start.ArgumentList.Add(arg);
    using var java = Process.Start(start) ?? throw new InvalidOperationException("Java did not start");
    await java.WaitForExitAsync(token);
    Require(java.ExitCode == 0, "JVM probe failed");
}

async Task Expect(ClientWebSocket socket, string type, string? code = null)
{
    var response = new byte[1024];
    var received = await socket.ReceiveAsync(response.AsMemory(), token);
    Require(received.EndOfMessage && received.MessageType == WebSocketMessageType.Text, "Expected JSON reply");
    using var json = JsonDocument.Parse(response.AsMemory(0, received.Count));
    Require(json.RootElement.GetProperty("type").GetString() == type, "Wrong reply type");
    if (code is not null)
        Require(json.RootElement.GetProperty("payload").GetProperty("code").GetString() == code, "Wrong error code");
}

async Task RejectCertificate(Uri uri, HttpMessageInvoker http, string label)
{
    using var socket = CreateSocket();
    try
    {
        await socket.ConnectAsync(uri, http, token);
    }
    catch (WebSocketException error) when (error.InnerException?.GetBaseException() is AuthenticationException)
    {
        Console.WriteLine($"PASS rejected {label}");
        return;
    }
    throw new InvalidOperationException($"TLS unexpectedly accepted {label}");
}

static Uri Address(IServiceProvider services, string name, IPAddress address)
{
    var addresses = services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
    var uri = new Uri(addresses.Addresses.Single());
    Require(uri.Scheme == "https" && uri.Host == address.ToString() && IPAddress.IsLoopback(address),
        "Expected IPv4 loopback HTTPS only");
    return new UriBuilder(uri) { Scheme = "wss", Host = name, Path = "/v1/probe" }.Uri;
}

static ClientWebSocket CreateSocket()
{
    var socket = new ClientWebSocket();
    socket.Options.AddSubProtocol("wolfdeck.v1");
    return socket;
}

static HttpMessageInvoker CreateHttp(X509Certificate2 root, IPAddress address)
{
    var chain = new X509ChainPolicy
    {
        TrustMode = X509ChainTrustMode.CustomRootTrust,
        DisableCertificateDownloads = true,
        RevocationMode = X509RevocationMode.NoCheck
    };
    chain.CustomTrustStore.Add(root);
    chain.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
    return new HttpMessageInvoker(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        SslOptions = { CertificateChainPolicy = chain },
        ConnectCallback = async (context, cancellation) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellation);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    });
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
