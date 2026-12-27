using System;
using System.Drawing;
using Microsoft.Win32;
using System.Windows.Forms;
using WolfDeck.Updates;

namespace WolfDeck;

internal sealed class DesktopTray : IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string Entry => InstallLayout.User().IsInstalledProcess ? "WolfDeckInstalled" : "WolfDeck";
    private static string Launch
    {
        get
        {
            var layout = InstallLayout.User();
            return layout.IsInstalledProcess ? $"\"{layout.Maintenance}\" --launch --tray" : $"\"{Environment.ProcessPath}\" --tray";
        }
    }
    private readonly Icon icon;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu;

    internal DesktopTray(string open, string exit, Action show, Action close)
    {
        icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (Icon)SystemIcons.Application.Clone();
        menu = new ContextMenuStrip();
        menu.Items.Add(open, null, (_, _) => show());
        menu.Items.Add(exit, null, (_, _) => close());
        tray = new NotifyIcon { Text = "WolfDeck", Icon = icon, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => show();
    }

    internal static bool StartsWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Entry) is string command && command == Launch;
    }

    internal static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (enabled) key.SetValue(Entry, Launch, RegistryValueKind.String);
        else key.DeleteValue(Entry, throwOnMissingValue: false);
    }

    public void Dispose()
    {
        tray.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}
