using System.Security.AccessControl;
using System.Security.Principal;

namespace WolfDeck.Identity;

internal sealed class IdentityFiles
{
    private const int MaxFileBytes = 32 * 1024;
    private readonly string directory;
    private readonly SecurityIdentifier user;

    internal IdentityFiles(string path)
    {
        directory = Path.GetFullPath(path);
        using var identity = WindowsIdentity.GetCurrent();
        user = identity.User ?? throw new UnauthorizedAccessException("The Windows user has no SID.");

        var security = new DirectorySecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
            AccessControlType.Allow));
        DirectoryInfo info = security.CreateDirectory(directory);
        RequirePrivate(info, info.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner));
    }

    internal FileStream Lock(out bool firstOpen)
    {
        var path = Child("identity.lock");
        try
        {
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            firstOpen = true;
            return stream;
        }
        catch (IOException) when (File.Exists(path))
        {
            RequirePrivateFile(path);
            firstOpen = false;
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    internal byte[]? Read(string name)
    {
        var path = Child(name);
        try
        {
            RequirePrivateFile(path);
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > MaxFileBytes)
                throw new InvalidDataException("A TLS identity file has an invalid size.");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    internal void Write(string name, byte[] bytes, bool replace = false)
    {
        var temporary = Child($"{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, Child(name), overwrite: replace);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string Child(string name) => Path.Combine(directory, name);

    private void RequirePrivateFile(string path)
    {
        var file = new FileInfo(path);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new UnauthorizedAccessException("Invalid TLS identity file type.");
        RequirePrivate(file, file.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner));
    }

    private void RequirePrivate(FileSystemInfo item, FileSystemSecurity security)
    {
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0 ||
            security.GetOwner(typeof(SecurityIdentifier)) != user ||
            security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().Any(rule => rule.IdentityReference != user))
            throw new UnauthorizedAccessException("The TLS identity storage is not private to the Windows user.");
    }
}
