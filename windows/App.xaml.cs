using System;
using System.IO;
using System.Resources;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using WolfDeck.Identity;

namespace WolfDeck;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            using var identity = TlsIdentityStore.ForCurrentUser().LoadOrCreate();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or CryptographicException or JsonException)
        {
            var resources = new ResourceManager("WolfDeck.Strings", typeof(App).Assembly);
            MessageBox.Show(resources.GetString("TlsIdentityUnavailable")!,
                resources.GetString("AppName")!, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
