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
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var layout = InstallLayout.User();
        Guid health = default;
        bool check = layout.IsInstalledProcess && e.Args is ["--health", var healthId] &&
            Guid.TryParseExact(healthId, "N", out health);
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
        main.Show();
    }
}
