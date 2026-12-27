using System;
using System.IO;
using System.Resources;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using WolfDeck.Identity;
using WolfDeck.Transport;

namespace WolfDeck;

public partial class PairingWindow : Window
{
    private readonly ResourceManager strings = new("WolfDeck.Strings", typeof(PairingWindow).Assembly);
    private readonly CancellationTokenSource closed = new();
    private PairingSession? pairing;
    private Guid attempt;
    private readonly PrivateEndpoint? endpoint;
    private readonly PairedDeviceStore deviceStore;
    private readonly TlsIdentityStore identityStore;

    public PairingWindow(PrivateEndpoint? endpoint = null, PairedDeviceStore? deviceStore = null,
        TlsIdentityStore? identityStore = null)
    {
        this.endpoint = endpoint;
        this.deviceStore = deviceStore ?? PairedDeviceStore.ForCurrentUser();
        this.identityStore = identityStore ?? TlsIdentityStore.ForCurrentUser();
        InitializeComponent();
        Title = Text(endpoint is null ? "PairDiagnostic" : "Pair");
        ApproveButton.Content = Text("PairApprove");
        RejectButton.Content = Text("PairReject");
        QrFormatButton.Content = Text("PairLegacyQr");
        CloseButton.Content = Text("PairClose");
        StatusText.Text = Text("PairStarting");
        Loaded += Start;
        Closed += (_, _) => { closed.Cancel(); pairing?.Dispose(); };
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        Loaded -= Start;
        try
        {
            using var identity = identityStore.LoadOrCreate();
            using var session = new PairingSession(deviceStore.Register);
            pairing = session;
            session.ConfirmationRequested += prompt => Dispatcher.InvokeAsync(() => ShowPrompt(prompt));
            await using var host = LoopbackPairing.Create(identity.Server, session, endpoint);
            await host.StartAsync(closed.Token);
            if (closed.IsCancellationRequested)
                return;
            RenderQr(false);
            if (endpoint is not null)
            {
                QrFormatButton.Visibility = Visibility.Visible;
                QrFormatButton.Click += (_, _) =>
                {
                    if (session.Completion.IsCompleted) return;
                    try { RenderQr(true); }
                    catch (InvalidOperationException) { }
                    QrFormatButton.Visibility = Visibility.Collapsed;
                };
            }
            void RenderQr(bool legacy)
            {
            var qr = session.CreateQr(identity.ServerName, LoopbackPairing.Port(host), identity.Authority.RawData, endpoint, legacy);
            // Four DIPs per module including the quiet zone keep integer
            // module sizes at the standard Windows scaling increments.
            QrImage.Width = QrImage.Height = (qr.Modules + 8) * 4;
            using (var stream = new MemoryStream(qr.Png))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                QrImage.Source = image;
            }
            QrImage.Visibility = Visibility.Visible;
            }
            StatusText.Text = Text(endpoint is null ? "PairScan" : "LanScan");
            var remaining = session.Remaining;
            try { await session.Completion.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, closed.Token); }
            catch (TimeoutException) { session.Expire(); }
            if (!closed.IsCancellationRequested)
            {
                var result = await session.Completion;
                ClearPrompt();
                StatusText.Text = Text(result.Status switch
                {
                    "approved" => "PairDone",
                    "rejected" => "PairDenied",
                    "expired" => "PairExpired",
                    _ => "PairFailed"
                });
            }
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await host.StopAsync(shutdown.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or CryptographicException or JsonException or InvalidOperationException)
        {
            if (!closed.IsCancellationRequested)
            {
                ClearPrompt();
                StatusText.Text = Text("PairFailed");
            }
        }
        finally { pairing = null; }
    }

    private void ShowPrompt(PairingPrompt prompt)
    {
        if (closed.IsCancellationRequested || pairing is not { Completion.IsCompleted: false })
            return;
        ClearPrompt();
        attempt = prompt.AttemptId;
        CodeText.Text = prompt.Code;
        StatusText.Text = Text("PairCompare");
        ApproveButton.Visibility = RejectButton.Visibility = Visibility.Visible;
    }

    private void ClearPrompt()
    {
        QrImage.Source = null;
        QrImage.Visibility = ApproveButton.Visibility = RejectButton.Visibility = QrFormatButton.Visibility = Visibility.Collapsed;
        CodeText.Text = "";
    }

    private void Approve(object sender, RoutedEventArgs e)
    {
        if (endpoint is { IsAvailable: false })
        {
            pairing?.Dispose();
            return;
        }
        pairing?.Decide(attempt, true);
    }
    private void Reject(object sender, RoutedEventArgs e) => pairing?.Decide(attempt, false);
    private string Text(string key) => strings.GetString(key)!;
}
