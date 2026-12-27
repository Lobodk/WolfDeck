using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using WolfDeck.Updates;

namespace WolfDeck.Setup;

[SupportedOSPlatform("windows")]
internal static class Program
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WolfDeck.Installed";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly bool Spanish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es";
    private static string Text(string es, string en) => Spanish ? es : en;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var layout = InstallLayout.User();
            var install = new InstallTransaction(layout);
            switch (args)
            {
                case ["--launch"]:
                case ["--launch", "--tray"]:
                    using (install.Lock())
                    {
                        if (!Running(layout)) { install.Recover(); Launch(layout.Executable, args.Skip(1).ToArray()).Dispose(); }
                    }
                    break;
                case ["--apply", var id, var pid, var ticks] when
                    Guid.TryParseExact(id, "N", out var job) && int.TryParse(pid, out int processId) &&
                    long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out long started):
                    ApplyUpdate(layout, install, job, processId, started);
                    break;
                case ["--uninstall"]:
                    PrepareUninstall(layout);
                    break;
                case ["--uninstall-worker", var preserve, var parent] when
                    preserve is "keep" or "remove" && int.TryParse(parent, out int parentId):
                    Uninstall(layout, install, preserve == "keep", parentId);
                    break;
                case ["--verify-installer"]:
                    using (var payload = InstallerPayload.Open(Environment.ProcessPath!, Trust()))
                        payload.VerifyPackage(Stream.Null);
                    break;
                case ["--verify-distribution", var directory]:
                    VerifyDistribution(Path.GetFullPath(directory));
                    break;
                case []:
                    SetUp(layout, install);
                    break;
                default: return 2;
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or
            System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or COMException)
        {
            Message(Text("WolfDeck no pudo completar la operación. Cierra WolfDeck y comprueba que el paquete esté completo y autorizado.",
                "WolfDeck could not complete the operation. Close WolfDeck and check that the package is complete and authorized."), 0x10);
            return 1;
        }
    }

    private static UpdateTrust Trust() => new(UpdateTrust.EmbeddedPublicKey ?? "");

    private static void VerifyDistribution(string directory)
    {
        var update = Trust().Verify(
            InstallLayout.ReadSmall(Path.Combine(directory, UpdateTrust.ManifestFile), UpdateTrust.ManifestLimit),
            InstallLayout.ReadSmall(Path.Combine(directory, UpdateTrust.SignatureFile), 64),
            null, null, DateTimeOffset.UtcNow);
        foreach (var asset in update.Manifest.Assets)
            using (InstallTransaction.OpenVerifiedPackage(Path.Combine(directory, asset.Name), asset)) { }
    }

    private static void SetUp(InstallLayout layout, InstallTransaction install)
    {
        using var payload = InstallerPayload.Open(Environment.ProcessPath!, Trust());
        var version = UpdateVersion.Parse(payload.Authorization.Version);
        using var gate = install.Lock();
        if (Running(layout)) throw new IOException("WolfDeck is running.");
        install.Recover();
        if (File.Exists(layout.Executable))
        {
            Message(Text("WolfDeck ya está instalado. Usa Ajustes para actualizarlo.",
                "WolfDeck is already installed. Use Settings to update it."), 0x40);
            return;
        }
        int answer = Message(Text("Se instalará WolfDeck para tu usuario. ¿Quieres un acceso directo en el escritorio? Sí o No instalan el programa.",
            "WolfDeck will be installed for your user. Create a desktop shortcut? Yes or No installs the app."), 0x23);
        if (answer is not (6 or 7)) return;
        bool desktop = answer == 6;

        string work = layout.Download(Guid.NewGuid());
        InstallLayout.RefuseLinks(work);
        Directory.CreateDirectory(work);
        try
        {
            string packagePath = Path.Combine(work, UpdateTrust.PackageFile);
            payload.WriteVerifiedPackage(packagePath);
            using var package = InstallTransaction.OpenVerifiedPackage(packagePath, payload.Authorization.Package);
            string stub = Path.Combine(work, InstallLayout.MaintenanceName);
            payload.WriteMaintenance(stub);
            File.Move(stub, layout.Maintenance, overwrite: true);
            try
            {
                install.Apply(package, version, executable =>
                {
                    Register(layout, version, desktop);
                    return StartAndCheck(layout, executable);
                });
            }
            catch
            {
                if (!File.Exists(layout.Executable))
                {
                    RemoveRegistration(layout);
                    File.Delete(layout.Maintenance);
                }
                throw;
            }
        }
        finally { CleanWork(work); }
    }

    private static void ApplyUpdate(InstallLayout layout, InstallTransaction install, Guid job, int processId, long started)
    {
        if (!SamePath(Environment.ProcessPath, layout.Maintenance)) throw new InvalidDataException("Incorrect maintenance executable.");
        string work = layout.Download(job);
        InstallLayout.RefuseLinks(work);
        using var gate = install.Lock();
        try
        {
            string delegation = Path.Combine(work, UpdateTrust.DelegationFile);
            string delegationSignature = Path.Combine(work, UpdateTrust.DelegationSignatureFile);
            var release = Trust().Verify(
                InstallLayout.ReadSmall(Path.Combine(work, UpdateTrust.ManifestFile), UpdateTrust.ManifestLimit),
                InstallLayout.ReadSmall(Path.Combine(work, UpdateTrust.SignatureFile), 64),
                File.Exists(delegation) ? InstallLayout.ReadSmall(delegation, UpdateTrust.DelegationLimit) : null,
                File.Exists(delegationSignature) ? InstallLayout.ReadSmall(delegationSignature, 64) : null,
                DateTimeOffset.UtcNow);
            using var package = InstallTransaction.OpenVerifiedPackage(Path.Combine(work, UpdateTrust.PackageFile), release.Package);
            WaitForExit(layout.Executable, processId, started);
            if (Running(layout)) throw new IOException("Another WolfDeck process is running.");
            install.Recover();
            layout.Observe(release, UpdateVersion.FromFile(layout.Executable));
            install.Apply(package, release.Version, executable => StartAndCheck(layout, executable));
            using var registry = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
            registry?.SetValue("DisplayVersion", release.Version.ToString());
        }
        catch
        {
            if (File.Exists(layout.Executable) && !Running(layout)) Launch(layout.Executable).Dispose();
            throw;
        }
        finally { CleanWork(work); }
    }

    private static bool StartAndCheck(InstallLayout layout, string path)
    {
        Guid id = Guid.NewGuid();
        string ready = layout.Health(id);
        using var process = Launch(path, "--health", id.ToString("N"));
        try
        {
            var until = Stopwatch.StartNew();
            while (until.Elapsed < TimeSpan.FromSeconds(25) && !process.HasExited)
            {
                if (File.Exists(ready)) return true;
                Thread.Sleep(125);
            }
            if (!process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(3000))
                {
                    process.Kill();
                    process.WaitForExit(5000);
                }
            }
            return false;
        }
        finally { File.Delete(ready); }
    }

    private static Process Launch(string path, params string[] args)
    {
        InstallLayout.RefuseLinks(path);
        var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException("Could not start WolfDeck.");
    }

    private static bool SamePath(string? first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static bool Running(InstallLayout layout)
    {
        foreach (var process in Process.GetProcessesByName("WolfDeck"))
            using (process)
            {
                try { if (SamePath(process.MainModule?.FileName, layout.Executable)) return true; }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        return false;
    }

    private static void WaitForExit(string path, int id, long started)
    {
        Process process;
        try { process = Process.GetProcessById(id); }
        catch (ArgumentException) { return; }
        using (process)
        {
            try
            {
                if (process.StartTime.ToUniversalTime().Ticks != started) return;
                if (!SamePath(process.MainModule?.FileName, path)) throw new InvalidDataException("Incorrect update parent process.");
                if (!process.WaitForExit(30000)) throw new IOException("WolfDeck did not exit.");
            }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
    }

    private static void Register(InstallLayout layout, UpdateVersion version, bool desktop)
    {
        using var entry = Registry.CurrentUser.CreateSubKey(UninstallKey);
        entry.SetValue("DisplayName", "WolfDeck");
        entry.SetValue("DisplayVersion", version.ToString());
        entry.SetValue("InstallLocation", layout.ProgramRoot);
        entry.SetValue("DisplayIcon", layout.Executable);
        entry.SetValue("UninstallString", $"\"{layout.Maintenance}\" --uninstall");
        entry.SetValue("NoModify", 1, RegistryValueKind.DWord);
        entry.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        foreach (var shortcut in Shortcuts().Take(desktop ? 2 : 1))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(shortcut)!);
            WithShortcut(shortcut, (dynamic link) =>
            {
                if (File.Exists(shortcut) && !SamePath((string)link.TargetPath, layout.Maintenance))
                    throw new IOException("A different shortcut uses the WolfDeck name.");
                link.TargetPath = layout.Maintenance;
                link.Arguments = "--launch";
                link.IconLocation = layout.Executable + ",0";
                link.WorkingDirectory = layout.ProgramRoot;
                link.Save();
            });
        }
    }

    private static string[] Shortcuts() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "WolfDeck", "WolfDeck.lnk"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WolfDeck (Installed).lnk")
    ];

    private static void WithShortcut(string path, Action<dynamic> action)
    {
        InstallLayout.RefuseLinks(path);
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        try
        {
            object shortcut = ((dynamic)shell).CreateShortcut(path);
            try { action(shortcut); }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void RemoveRegistration(InstallLayout layout)
    {
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
            if (run?.GetValue("WolfDeckInstalled") is string value &&
                value == $"\"{layout.Maintenance}\" --launch --tray")
                run.DeleteValue("WolfDeckInstalled", throwOnMissingValue: false);
        foreach (var shortcut in Shortcuts().Where(File.Exists))
            WithShortcut(shortcut, (dynamic link) =>
            {
                if (SamePath((string)link.TargetPath, layout.Maintenance)) File.Delete(shortcut);
            });
    }

    private static void PrepareUninstall(InstallLayout layout)
    {
        if (!SamePath(Environment.ProcessPath, layout.Maintenance) || Running(layout)) throw new IOException("Close WolfDeck first.");
        int choice = Message(Text("¿Conservar los perfiles, vínculos y demás datos de WolfDeck? Pulsa No para borrarlos o Cancelar para salir.",
            "Keep WolfDeck profiles, pairings, and other data? Select No to delete them or Cancel to exit."), 0x23);
        if (choice is not (6 or 7)) return;
        string job = Path.Combine(Path.GetTempPath(), $"WolfDeck-Uninstall-{Guid.NewGuid():N}.exe");
        File.Copy(layout.Maintenance, job);
        Launch(job, "--uninstall-worker", choice == 6 ? "keep" : "remove", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)).Dispose();
    }

    private static void Uninstall(InstallLayout layout, InstallTransaction install, bool keep, int parentId)
    {
        using (install.Lock())
        {
            try
            {
                using var parent = Process.GetProcessById(parentId);
                if (SamePath(parent.MainModule?.FileName, layout.Maintenance) && !parent.WaitForExit(15000))
                    throw new IOException("Could not close the uninstaller launcher.");
            }
            catch (ArgumentException) { }
            if (Running(layout)) throw new IOException("WolfDeck is running.");
            install.RemoveProgram();
            RemoveRegistration(layout);
            File.Delete(layout.Maintenance);
            if (!keep) InstallTransaction.DeleteTree(layout.DataRoot);
        }
        Message(Text("WolfDeck se ha desinstalado.", "WolfDeck has been uninstalled."), 0x40);
    }

    private static void CleanWork(string path)
    {
        try { InstallTransaction.DeleteTree(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static int Message(string text, uint flags) => MessageBox(0, text, "WolfDeck", flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBox(nint window, string text, string caption, uint flags);
}
