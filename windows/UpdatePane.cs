using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using WolfDeck.Updates;

namespace WolfDeck;

internal sealed class UpdatePane : StackPanel, IDisposable
{
    private readonly InstallLayout layout = InstallLayout.User();
    private readonly Func<string, string> text;
    private readonly Action<string> announce;
    private readonly Action close;
    private readonly Action<bool> indicate;
    private readonly string preferences;
    private readonly UpdateVersion installed = UpdateVersion.FromFile(Environment.ProcessPath!);
    private readonly ComboBox channel;
    private readonly CheckBox automatic;
    private readonly Button check, download, cancel, install;
    private readonly TextBlock latest = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox notes = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 160,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly ProgressBar progress = new() { Height = 8, Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
    private CancellationTokenSource? active;
    private ReleaseEnvelope? release;
    private Guid? staged;
    private bool handingOff, disposed;

    internal UpdatePane(string data, Func<string, string> text, Action<string> announce, Action close, Action<bool> indicate)
    {
        this.text = text;
        this.announce = announce;
        this.close = close;
        this.indicate = indicate;
        preferences = Path.Combine(data, "update-preferences.json");
        var saved = LoadPreferences();
        Margin = new Thickness(0, 12, 0, 12);
        progress.SetResourceReference(StyleProperty, "UpdateProgressStyle");
        Children.Add(new TextBlock { Text = Format("UpdateInstalled", installed) });
        Children.Add(latest);
        Children.Add(status);
        status.Margin = new Thickness(0, 6, 0, 10);
        Children.Add(new TextBlock { Text = text("UpdateChannel"), Margin = new Thickness(0, 0, 0, 4) });
        channel = new ComboBox { ItemsSource = new[] { text("UpdateStable"), text("UpdateBeta") },
            SelectedIndex = saved.Beta ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 160 };
        Children.Add(channel);
        automatic = new CheckBox { Content = text("UpdateAutomatic"), IsChecked = saved.Automatic, Margin = new Thickness(0, 5, 0, 5) };
        automatic.SetResourceReference(StyleProperty, "SettingsSwitch");
        Children.Add(automatic);
        Children.Add(notes);
        Children.Add(progress);
        var buttons = new WrapPanel();
        check = Button("UpdateCheck", async () => await Check(false));
        download = Button(layout.IsInstalledProcess ? "UpdateDownload" : "UpdateOpenRelease", DownloadOrOpen);
        cancel = Button("UpdateCancel", () => { active?.Cancel(); return Task.CompletedTask; });
        install = Button("UpdateInstall", () => { Install(); return Task.CompletedTask; });
        foreach (var button in new[] { check, download, cancel, install }) buttons.Children.Add(button);
        Children.Add(buttons);
        channel.SelectionChanged += (_, _) => { Reset(); SavePreferences(); };
        automatic.Click += (_, _) => SavePreferences();
        Reset();
    }

    internal void CheckAtStartup()
    {
        if (automatic.IsChecked == true) _ = Check(true);
    }

    private Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = text(label), Margin = new Thickness(0, 5, 5, 0) };
        button.Click += async (_, _) => await action();
        return button;
    }

    private string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, text(key), values);

    private void Reset()
    {
        RemoveStaged();
        release = null;
        indicate(false);
        notes.Visibility = Visibility.Collapsed;
        progress.Visibility = Visibility.Collapsed;
        latest.Text = Format("UpdateLatest", "—");
        status.Text = text(string.IsNullOrEmpty(UpdateTrust.EmbeddedPublicKey) ? "UpdateNoTrust" : "UpdateNotChecked");
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        bool idle = active is null;
        check.IsEnabled = idle && !string.IsNullOrEmpty(UpdateTrust.EmbeddedPublicKey);
        download.IsEnabled = idle && release is not null && staged is null;
        install.IsEnabled = idle && staged is not null && layout.IsInstalledProcess;
        cancel.IsEnabled = !idle;
        channel.IsEnabled = idle;
    }

    private async Task Check(bool startup)
    {
        if (disposed || active is not null || string.IsNullOrEmpty(UpdateTrust.EmbeddedPublicKey)) return;
        Reset();
        var run = active = new CancellationTokenSource();
        RefreshButtons();
        status.Text = text("UpdateChecking");
        try
        {
            using var client = new ReleaseClient(new UpdateTrust(UpdateTrust.EmbeddedPublicKey!));
            var available = await client.Check(channel.SelectedIndex == 1 ? "beta" : "stable", installed, run.Token);
            if (disposed) return;
            if (available is null)
            {
                latest.Text = Format("UpdateLatest", installed);
                status.Text = text("UpdateCurrent");
                return;
            }
            if (layout.IsInstalledProcess) layout.Observe(available.Update, installed);
            release = available;
            indicate(true);
            latest.Text = Format("UpdateLatest", available.Update.Version);
            notes.Text = available.Update.Manifest.Notes;
            notes.Visibility = Visibility.Visible;
            status.Text = text("UpdateAvailable");
            if (startup) announce(status.Text);
        }
        catch (OperationCanceledException) { if (!disposed) status.Text = text(run.IsCancellationRequested ? "UpdateCancelled" : "UpdateFailed"); }
        catch (ReleaseRateLimitedException) { if (!disposed) status.Text = text("UpdateRateLimited"); }
        catch (Exception error) when (ExpectedFailure(error)) { if (!disposed) status.Text = text("UpdateFailed"); }
        finally
        {
            active = null;
            run.Dispose();
            if (!disposed) RefreshButtons();
        }
    }

    private async Task DownloadOrOpen()
    {
        if (release is not { } available || active is not null) return;
        if (!layout.IsInstalledProcess)
        {
            try { Process.Start(new ProcessStartInfo($"https://github.com/{UpdateTrust.Repository}/releases/tag/{available.Tag}")
                { UseShellExecute = true })?.Dispose(); }
            catch (Exception error) when (ExpectedFailure(error)) { status.Text = text("UpdateFailed"); }
            return;
        }
        var id = Guid.NewGuid();
        var run = active = new CancellationTokenSource();
        RefreshButtons();
        SetProgress(0, false);
        progress.Visibility = Visibility.Visible;
        status.Text = text("UpdateDownloading");
        try
        {
            using var client = new ReleaseClient(new UpdateTrust(UpdateTrust.EmbeddedPublicKey!));
            string path = layout.Download(id);
            InstallLayout.RefuseLinks(path);
            await client.Download(available, path, new Progress<DownloadProgress>(report =>
            {
                if (active != run || disposed) return;
                double percent = 100d * report.Bytes / report.Total;
                SetProgress(percent, true);
                status.Text = report.Bytes == report.Total ? text("UpdateVerifying") :
                    Format("UpdateTransfer", percent, report.Bytes / 1048576d,
                        report.Total / 1048576d, report.BytesPerSecond / 1048576d);
            }), run.Token);
            if (disposed) return;
            staged = id;
            SetProgress(100, false);
            status.Text = text("UpdateReady");
        }
        catch (OperationCanceledException) { if (!disposed) status.Text = text(run.IsCancellationRequested ? "UpdateCancelled" : "UpdateFailed"); }
        catch (Exception error) when (ExpectedFailure(error)) { if (!disposed) status.Text = text("UpdateFailed"); }
        finally
        {
            if (staged != id)
            {
                Clean(id);
                progress.Visibility = Visibility.Collapsed;
            }
            active = null;
            run.Dispose();
            if (!disposed) RefreshButtons();
        }
    }

    private void SetProgress(double value, bool animate)
    {
        double previous = progress.Value;
        progress.BeginAnimation(ProgressBar.ValueProperty, null);
        progress.Value = value;
        if (animate && SystemParameters.ClientAreaAnimation)
            progress.BeginAnimation(ProgressBar.ValueProperty,
                new DoubleAnimation(previous, value, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
    }

    private void Install()
    {
        if (staged is not Guid job || !layout.IsInstalledProcess) return;
        try
        {
            status.Text = text("UpdateInstalling");
            InstallLayout.RefuseLinks(layout.Maintenance);
            using var owner = Process.GetCurrentProcess();
            var helper = new ProcessStartInfo(layout.Maintenance) { UseShellExecute = false, WorkingDirectory = layout.ProgramRoot };
            foreach (string value in new[] { "--apply", job.ToString("N"), owner.Id.ToString(CultureInfo.InvariantCulture),
                owner.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) })
                helper.ArgumentList.Add(value);
            using var started = Process.Start(helper) ?? throw new IOException("Cannot start update helper.");
            handingOff = true;
            close();
        }
        catch (Exception error) when (ExpectedFailure(error)) { status.Text = text("UpdateFailed"); }
    }

    private sealed record Preferences(bool Beta, bool Automatic);

    private Preferences LoadPreferences()
    {
        try
        {
            if (File.Exists(preferences))
                return JsonSerializer.Deserialize<Preferences>(InstallLayout.ReadSmall(preferences, 1024)) ?? new(true, false);
        }
        catch (Exception error) when (ExpectedFailure(error)) { }
        return new(installed.Beta.HasValue, false);
    }

    private void SavePreferences()
    {
        try
        {
            InstallLayout.RefuseLinks(preferences);
            Directory.CreateDirectory(Path.GetDirectoryName(preferences)!);
            InstallLayout.WriteAtomic(preferences, JsonSerializer.SerializeToUtf8Bytes(
                new Preferences(channel.SelectedIndex == 1, automatic.IsChecked == true)));
        }
        catch (Exception error) when (ExpectedFailure(error)) { status.Text = text("UpdateFailed"); }
    }

    private static bool ExpectedFailure(Exception error) => error is IOException or InvalidDataException or HttpRequestException or
        JsonException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or FormatException;

    private void RemoveStaged()
    {
        if (!handingOff && staged is Guid id) Clean(id);
        staged = null;
    }

    private void Clean(Guid id)
    {
        try { InstallTransaction.DeleteTree(layout.Download(id)); }
        catch (Exception error) when (ExpectedFailure(error)) { }
    }

    public void Dispose()
    {
        disposed = true;
        active?.Cancel();
        RemoveStaged();
    }
}
