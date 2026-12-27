using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace WolfDeck;

internal interface IKeySink
{
    bool IsDown(ushort key);
    bool Send(ushort key, bool up);
}

internal static class KeyChord
{
    private static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CTRL"] = 0x11, ["ALT"] = 0x12, ["SHIFT"] = 0x10, ["WIN"] = 0x5B,
        ["ENTER"] = 0x0D, ["TAB"] = 0x09, ["SPACE"] = 0x20, ["ESC"] = 0x1B,
        ["LEFT"] = 0x25, ["UP"] = 0x26, ["RIGHT"] = 0x27, ["DOWN"] = 0x28,
        ["BACKSPACE"] = 0x08, ["DELETE"] = 0x2E, ["INSERT"] = 0x2D, ["HOME"] = 0x24,
        ["END"] = 0x23, ["PAGEUP"] = 0x21, ["PAGEDOWN"] = 0x22
    };

    internal static ushort Code(string key)
    {
        string value = key.ToUpperInvariant();
        if (value.Length == 1 && char.IsAsciiLetterOrDigit(value[0])) return value[0];
        if (value.StartsWith('F') && int.TryParse(value.AsSpan(1), out var f) && f is >= 1 and <= 24)
            return (ushort)(0x6F + f);
        return Named.GetValueOrDefault(value);
    }

    internal static string? Name(int code)
    {
        if (code is >= '0' and <= '9' or >= 'A' and <= 'Z') return ((char)code).ToString();
        if (code is >= 0x70 and <= 0x87) return "F" + (code - 0x6F);
        return Named.FirstOrDefault(entry => entry.Value == code).Key;
    }

    internal static bool Pulse(IKeySink sink, IReadOnlyList<ushort> keys, CancellationToken token)
    {
        if (keys.Count is < 1 or > 5 || keys.Distinct().Count() != keys.Count || keys.Any(sink.IsDown))
            return false;
        var pressed = new Stack<ushort>();
        bool ok = true;
        try
        {
            foreach (ushort key in keys)
            {
                token.ThrowIfCancellationRequested();
                if (!sink.Send(key, false)) { ok = false; break; }
                pressed.Push(key);
            }
        }
        finally
        {
            while (pressed.TryPop(out ushort key))
            {
                if (!sink.Send(key, true) && !sink.Send(key, true)) ok = false;
            }
        }
        return ok;
    }
}

internal sealed class WindowsActions(IntegrationHub? integrations = null)
{
    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".pdf", ".jpg", ".jpeg", ".png", ".webp", ".gif", ".mp4", ".webm", ".mp3", ".wav",
        ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".csv", ".md", ".json", ".zip"
    };
    private readonly SemaphoreSlim running = new(1, 1);
    private readonly NativeKeys keys = new();
    private const int MaxMacroDelay = 3000;

    internal async Task<bool> Run(BoardAction[] actions, Action<BoardAction> navigate, CancellationToken token)
    {
        if (!await running.WaitAsync(0, token).ConfigureAwait(false)) return false;
        try
        {
            int delay = 0;
            foreach (var action in actions)
            {
                token.ThrowIfCancellationRequested();
                if (action.Kind == "delay")
                {
                    if (!int.TryParse(action.Target, NumberStyles.None, CultureInfo.InvariantCulture, out int ms) ||
                        ms > 1000 || (delay += ms) > MaxMacroDelay) return false;
                    await Task.Delay(ms, token).ConfigureAwait(false);
                }
                else if (action.Kind is "page" or "profile") navigate(action);
                else if (IntegrationSpec.IsDisplay(action.Kind)) continue;
                else if (IntegrationSpec.Supports(action.Kind))
                {
                    if (!AllowedUser() || integrations is null ||
                        !await integrations.Execute(action, token).ConfigureAwait(false)) return false;
                }
                else if (!Execute(action, token)) return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        {
            return false;
        }
        finally { running.Release(); }
    }

    private bool Execute(BoardAction action, CancellationToken token)
    {
        if (!AllowedUser()) return false;
        switch (action.Kind)
        {
            case "app" or "file" or "folder":
                if (!Path.IsPathFullyQualified(action.Target) || action.Target.Length < 3 ||
                    !char.IsAsciiLetter(action.Target[0]) || action.Target[1] != ':' ||
                    action.Target[2] is not ('\\' or '/')) return false;
                string path = Path.GetFullPath(action.Target);
                if (path[2..].Contains(':') ||
                    new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
                if (action.Kind == "folder")
                {
                    if (!Directory.Exists(path)) return false;
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
                    return true;
                }
                if (!File.Exists(path)) return false;
                var extension = Path.GetExtension(path);
                if (action.Kind == "app" ? !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) :
                    !Documents.Contains(extension)) return false;
                // Start approved executables directly without arguments, shell verbs or elevation.
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = action.Kind == "file" })?.Dispose();
                return true;
            case "web":
                if (!WebTarget.TryParse(action.Target, out var url)) return false;
                Process.Start(new ProcessStartInfo(url!.AbsoluteUri) { UseShellExecute = true, Verb = "open" })?.Dispose();
                return true;
            case "key":
                var chord = action.Target.Split('+', StringSplitOptions.TrimEntries).Select(KeyChord.Code).ToArray();
                return chord.All(k => k != 0) && KeyChord.Pulse(keys, chord, token);
            case "media" or "volume":
                ushort media = (action.Kind, action.Target.Trim().ToLowerInvariant()) switch
                {
                    ("media", "play") => 0xB3, ("media", "stop") => 0xB2,
                    ("media", "next") => 0xB0, ("media", "previous") => 0xB1,
                    ("volume", "up") => 0xAF, ("volume", "down") => 0xAE, ("volume", "mute") => 0xAD,
                    _ => 0
                };
                return media != 0 && KeyChord.Pulse(keys, [media], token);
            default: return false;
        }
    }

    private static bool AllowedUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return !identity.IsSystem && !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static string ForegroundApp()
    {
        _ = GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        try { using var process = Process.GetProcessById((int)id); return process.ProcessName; }
        catch (ArgumentException) { return ""; }
        catch (InvalidOperationException) { return ""; }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint id);

    private sealed class NativeKeys : IKeySink
    {
        public bool IsDown(ushort key) => (GetAsyncKeyState(key) & 0x8000) != 0;

        public bool Send(ushort key, bool up)
        {
            uint flags = up ? 2u : 0u;
            if (key is 0x5B or >= 0x25 and <= 0x28 or 0x2E or >= 0xAD and <= 0xB3) flags |= 1;
            var input = new Input { Type = 1, Union = new InputUnion { Keyboard = new Keyboard { Key = key, Flags = flags } } };
            return SendInput(1, ref input, Marshal.SizeOf<Input>()) == 1;
        }

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, ref Input input, int size);

        [StructLayout(LayoutKind.Sequential)] private struct Input { internal uint Type; internal InputUnion Union; }
        [StructLayout(LayoutKind.Explicit)] private struct InputUnion
        {
            [FieldOffset(0)] internal Keyboard Keyboard;
            [FieldOffset(0)] internal Mouse Mouse;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Keyboard
        {
            internal ushort Key, Scan;
            internal uint Flags, Time;
            internal nuint Extra;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Mouse
        {
            internal int X, Y;
            internal uint Data, Flags, Time;
            internal nuint Extra;
        }
    }
}

internal static class WebTarget
{
    internal static bool TryParse(string input, out Uri? address)
    {
        address = null;
        var value = input.Trim();
        if (value.Length is 0 or > 300 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            value.Contains('\\') || value.StartsWith('/')) return false;
        if (!value.Contains("://", StringComparison.Ordinal))
        {
            string host = value.Split('/', '?', '#')[0];
            if (!host.Contains('.') || host.Contains(':') || host.Contains('@')) return false;
            value = "https://" + value;
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("https" or "http") ||
            parsed.UserInfo.Length != 0 || parsed.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic ||
            parsed.AbsoluteUri.Length > 300) return false;
        address = parsed;
        return true;
    }
}
