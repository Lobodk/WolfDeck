using System;
using System.IO;
using System.Resources;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using WolfDeck.Identity;
using WolfDeck.Updates;

namespace WolfDeck;

public partial class App : Application
{
    private DesktopInstance? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0 && e.Args[0] == LanFirewall.Command)
        {
            Shutdown(LanFirewall.RunElevated(e.Args));
            return;
        }
        var layout = InstallLayout.User();
        Guid health = default;
        bool check = layout.IsInstalledProcess && e.Args is ["--health", var healthId] &&
            Guid.TryParseExact(healthId, "N", out health);
        bool startInTray = !check && Array.IndexOf(e.Args, "--tray") >= 0;
        instance = new DesktopInstance();
        if (!instance.IsPrimary)
        {
            if (!check && !startInTray) instance.RequestShow();
            Shutdown(check ? 1 : 0);
            return;
        }
        try
        {
            using var identity = new TlsIdentityStore(Path.Combine(WolfDeck.MainWindow.UserDataDirectory(), "TlsIdentity")).LoadOrCreate();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or CryptographicException or JsonException)
        {
            if (check) { Shutdown(1); return; }
            var resources = new ResourceManager("WolfDeck.Strings", typeof(App).Assembly);
            MessageBox.Show(resources.GetString("TlsIdentityUnavailable")!,
                resources.GetString("AppName")!, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        var main = new MainWindow();
        MainWindow = main;
        if (check)
        {
            void Ready(object? sender, EventArgs args)
            {
                main.ContentRendered -= Ready;
                try
                {
                    using var ready = new FileStream(layout.Health(health), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    ready.Flush(flushToDisk: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Shutdown(1); }
            }
            main.ContentRendered += Ready;
        }
        instance.Listen(Dispatcher, main.ShowFromTray);
        main.Start(startInTray);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
