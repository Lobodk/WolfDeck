using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace WolfDeck;

internal static class AudioMixer
{
    internal sealed record Session(string Path, float Level, bool Muted)
    {
        internal string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    }

    internal static Session[] Read()
    {
        var sessions = new List<Session>();
        Visit((path, volume) =>
        {
            volume.GetMasterVolume(out float level);
            volume.GetMute(out bool muted);
            sessions.Add(new(path, level, muted));
        });
        return sessions.GroupBy(s => s.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Session(g.Key, g.Max(s => s.Level), g.All(s => s.Muted)))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static bool Execute(string kind, string target)
    {
        if (!Path.IsPathFullyQualified(target)) return false;
        var sessions = Read();
        var app = sessions.FirstOrDefault(s => s.Path.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (app is null) return false;
        Guid context = Guid.Empty;
        bool applied = false;
        Visit((path, volume) =>
        {
            if (!path.Equals(target, StringComparison.OrdinalIgnoreCase)) return;
            if (kind == "mix_mute") volume.SetMute(!app.Muted, ref context);
            else
            {
                volume.GetMasterVolume(out float current);
                volume.SetMasterVolume(Math.Clamp(current + (kind == "mix_up" ? .05f : -.05f), 0, 1), ref context);
            }
            applied = true;
        });
        return applied;
    }

    private static void Visit(Action<string, ISimpleAudioVolume> visit)
    {
        object? enumerator = null, manager = null;
        IMMDevice? device = null;
        IAudioSessionEnumerator? list = null;
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(
                new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), true)!);
            ((IMMDeviceEnumerator)enumerator!).GetDefaultAudioEndpoint(0, 1, out device);
            var id = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref id, 23, 0, out manager);
            ((IAudioSessionManager2)manager).GetSessionEnumerator(out list);
            list.GetCount(out int count);
            for (int i = 0; i < Math.Min(count, 256); i++)
            {
                object? session = null;
                try
                {
                    list.GetSession(i, out session);
                    if (session is not IAudioSessionControl2 control || session is not ISimpleAudioVolume volume) continue;
                    control.GetState(out int state);
                    if (state == 2 || control.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                    if (ProcessPath(pid) is { } path) visit(path, volume);
                }
                catch (COMException) { }
                finally { Release(session); }
            }
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException) { }
        finally { Release(list); Release(manager); Release(device); Release(enumerator); }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    private static string? ProcessPath(uint pid)
    {
        nint handle = OpenProcess(0x1000, false, pid);
        if (handle == 0) return null;
        try
        {
            var text = new StringBuilder(1024);
            uint size = (uint)text.Capacity;
            return QueryFullProcessImageName(handle, 0, text, ref size) == 0 ? null : text.ToString();
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int QueryFullProcessImageName(nint handle, uint flags, StringBuilder name, ref uint length);
    [DllImport("kernel32.dll")] private static extern int CloseHandle(nint handle);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void Enumerate();
        void GetDefaultAudioEndpoint(int direction, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, uint clsCtx, nint activation, [MarshalAs(UnmanagedType.IUnknown)] out object value);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl();
        void GetSimpleAudioVolume();
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName();
        void SetDisplayName();
        void GetIconPath();
        void SetIconPath();
        void GetGroupingParam();
        void SetGroupingParam();
        void RegisterAudioSessionNotification();
        void UnregisterAudioSessionNotification();
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint id);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
