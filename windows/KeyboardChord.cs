using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WolfDeck;

internal readonly record struct KeyboardKey(ushort VirtualKey, byte Scan = 0, bool Extended = false)
{
    internal static KeyboardKey FromMessage(int virtualKey, nint parameter)
    {
        var details = (uint)(long)parameter;
        var scan = (byte)(details >> 16);
        bool extended = (details & 0x01000000) != 0;
        ushort key = (ushort)virtualKey;
        if (key == 0x10 && scan != 0) // WM_KEYDOWN reports generic Shift.
        {
            uint side = KeyboardNative.MapVirtualKeyEx(scan, 3, KeyboardNative.GetKeyboardLayout(0));
            if (side is 0xA0 or 0xA1) key = (ushort)side;
        }
        else if (key == 0x11) key = extended ? (ushort)0xA3 : (ushort)0xA2;
        else if (key == 0x12) key = extended ? (ushort)0xA5 : (ushort)0xA4;
        return new(key, scan, extended);
    }

    // Pause uses an E1 sequence that KEYEVENTF_EXTENDEDKEY cannot represent.
    // Print Screen and scanless keys use Windows' virtual-key path.
    internal bool UseScan => Scan != 0 && VirtualKey is not (0x13 or 0x2C);

    internal bool Valid => VirtualKey is 0x03 or >= 0x08 and < 0xFF and not 0xE7; // VK_PACKET carries text, not a key.
}

internal readonly record struct KeyTransition(KeyboardKey Key, bool Up = false);

internal interface IKeySink
{
    bool IsDown(KeyboardKey key);
    bool Send(KeyboardKey key, bool up);
}

internal static class KeyChord
{
    private const string Prefix = "keys1:";
    // Bounds one local value within the existing 2 MiB profile budget.
    internal const int MaxTargetLength = 16_384;
    internal const int MaxTransitions = (MaxTargetLength - 6) / 4;
    private static readonly object Gate = new();
    private static bool recording;
    private static HeldKeys? momentary;
    private sealed record HeldKeys(Guid Device, Guid Touch, IKeySink Sink, KeyboardKey[] Keys,
        CancellationToken Session, Timer Watchdog)
    {
        internal long Until { get; set; }
    }

    internal static bool CanHold(IReadOnlyList<KeyTransition> steps) =>
        steps.Count is >= 2 and <= 10 && Valid(steps) &&
        steps.Take(steps.Count / 2).All(step => !step.Up) &&
        steps.Skip(steps.Count / 2).All(step => step.Up);

    internal static bool StartHold(Guid device, Guid touch, IKeySink sink,
        IReadOnlyList<KeyTransition> steps, CancellationToken session)
    {
        lock (Gate)
        {
            if (recording || momentary is not null || session.IsCancellationRequested || !CanHold(steps)) return false;
            var keys = steps.Take(steps.Count / 2).Select(step => step.Key).ToArray();
            if (keys.Any(sink.IsDown)) return false;
            int pressed = 0;
            try
            {
                for (; pressed < keys.Length; pressed++)
                    if (session.IsCancellationRequested || !sink.Send(keys[pressed], false)) return false;
                var watchdog = new Timer(CheckHold);
                momentary = new(device, touch, sink, keys, session, watchdog) { Until = Environment.TickCount64 + 1200 };
                watchdog.Change(50, 50);
                return true;
            }
            finally
            {
                if (momentary is null)
                    for (int i = pressed - 1; i >= 0; i--) ReleaseKey(sink, keys[i]);
            }
        }
    }

    internal static bool RenewHold(Guid device, Guid touch)
    {
        lock (Gate)
        {
            if (momentary is not { } held || held.Device != device || held.Touch != touch) return false;
            if (held.Session.IsCancellationRequested || Environment.TickCount64 >= held.Until)
            {
                ReleaseHold(held);
                return false;
            }
            held.Until = Environment.TickCount64 + 1200;
            return true;
        }
    }

    internal static void EndHold(Guid device, Guid touch)
    {
        lock (Gate)
            if (momentary is { } held && held.Device == device && held.Touch == touch) ReleaseHold(held);
    }

    internal static void ReleaseActiveHold()
    {
        lock (Gate)
            if (momentary is { } held) ReleaseHold(held);
    }

    private static void CheckHold(object? _)
    {
        lock (Gate)
            if (momentary is { } held && (held.Session.IsCancellationRequested || Environment.TickCount64 >= held.Until))
                ReleaseHold(held);
    }

    private static void ReleaseHold(HeldKeys held)
    {
        held.Watchdog.Dispose();
        momentary = null;
        for (int i = held.Keys.Length - 1; i >= 0; i--) ReleaseKey(held.Sink, held.Keys[i]);
    }

    private static void ReleaseKey(IKeySink sink, KeyboardKey key)
    {
        if (!sink.Send(key, true)) sink.Send(key, true);
    }
    private static readonly Dictionary<string, ushort> Legacy = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CTRL"] = 0x11, ["ALT"] = 0x12, ["SHIFT"] = 0x10, ["WIN"] = 0x5B,
        ["ENTER"] = 0x0D, ["TAB"] = 0x09, ["SPACE"] = 0x20, ["ESC"] = 0x1B,
        ["LEFT"] = 0x25, ["UP"] = 0x26, ["RIGHT"] = 0x27, ["DOWN"] = 0x28,
        ["BACKSPACE"] = 0x08, ["DELETE"] = 0x2E, ["INSERT"] = 0x2D, ["HOME"] = 0x24,
        ["END"] = 0x23, ["PAGEUP"] = 0x21, ["PAGEDOWN"] = 0x22
    };

    internal static bool BeginRecording()
    {
        if (!Monitor.TryEnter(Gate)) return false;
        try
        {
            if (recording || momentary is not null) return false;
            recording = true;
            return true;
        }
        finally { Monitor.Exit(Gate); }
    }

    internal static void EndRecording()
    {
        lock (Gate) recording = false;
    }

    internal static ushort Code(string key)
    {
        string value = key.ToUpperInvariant();
        if (value.Length == 1 && char.IsAsciiLetterOrDigit(value[0])) return value[0];
        if (value.StartsWith('F') && int.TryParse(value.AsSpan(1), NumberStyles.None,
            CultureInfo.InvariantCulture, out var function) && function is >= 1 and <= 24)
            return (ushort)(0x6F + function);
        return Legacy.GetValueOrDefault(value);
    }

    internal static KeyTransition[] FromVirtualKeys(IEnumerable<ushort> codes)
    {
        var keys = codes.Select(code => new KeyboardKey(code, Extended: KeyboardNative.VirtualExtended(code))).ToArray();
        return keys.Select(key => new KeyTransition(key)).Concat(keys.Reverse().Select(key => new KeyTransition(key, true))).ToArray();
    }

    internal static string Encode(IReadOnlyList<KeyTransition> transitions)
    {
        // Three bytes per transition yield four Base64 characters, without padding.
        var bytes = new byte[transitions.Count * 3];
        for (int i = 0; i < transitions.Count; i++)
        {
            var transition = transitions[i];
            bytes[i * 3] = (byte)transition.Key.VirtualKey;
            bytes[i * 3 + 1] = transition.Key.Scan;
            bytes[i * 3 + 2] = (byte)((transition.Key.Extended ? 1 : 0) | (transition.Up ? 2 : 0));
        }
        return Prefix + Convert.ToBase64String(bytes);
    }

    internal static bool TryParse(string value, out KeyTransition[] transitions)
    {
        transitions = [];
        if (value.Length > MaxTargetLength || value.Length == 0) return false;
        if (value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            var encoded = value.AsSpan(Prefix.Length);
            if (encoded.Length % 4 != 0) return false;
            var bytes = new byte[encoded.Length / 4 * 3];
            if (!Convert.TryFromBase64Chars(encoded, bytes, out int length) || length != bytes.Length)
                return false;
            var decoded = new KeyTransition[length / 3];
            for (int i = 0; i < decoded.Length; i++)
            {
                byte flags = bytes[i * 3 + 2];
                if (flags > 3) return false;
                decoded[i] = new(new(bytes[i * 3], bytes[i * 3 + 1], (flags & 1) != 0), (flags & 2) != 0);
            }
            if (!Valid(decoded) || !string.Equals(Encode(decoded), value, StringComparison.Ordinal)) return false;
            transitions = decoded;
            return true;
        }
        var legacy = FromVirtualKeys(value.Split('+', StringSplitOptions.TrimEntries).Select(Code));
        if (!Valid(legacy)) return false;
        transitions = legacy;
        return true;
    }

    private static bool Valid(IReadOnlyList<KeyTransition> transitions)
    {
        if (transitions.Count == 0) return false;
        var held = new HashSet<KeyboardKey>();
        for (int i = 0; i < transitions.Count; i++)
        {
            var transition = transitions[i];
            if (!transition.Key.Valid || !(transition.Up ? held.Remove(transition.Key) : held.Add(transition.Key)))
                return false;
            if (held.Count == 0 && i < transitions.Count - 1) return false;
        }
        return held.Count == 0;
    }

    internal static bool Pulse(IKeySink sink, IReadOnlyList<KeyTransition> transitions, CancellationToken token)
    {
        lock (Gate)
        {
            if (recording || momentary is not null || !Valid(transitions) || transitions.Any(step => !step.Up && sink.IsDown(step.Key)))
                return false;
            var held = new List<KeyboardKey>();
            bool success = true;
            try
            {
                foreach (var transition in transitions)
                {
                    token.ThrowIfCancellationRequested();
                    if (!sink.Send(transition.Key, transition.Up))
                    {
                        success = false;
                        break;
                    }
                    if (transition.Up) held.Remove(transition.Key);
                    else held.Add(transition.Key);
                }
            }
            finally
            {
                for (int i = held.Count - 1; i >= 0; i--)
                    if (!sink.Send(held[i], true) && !sink.Send(held[i], true)) success = false;
            }
            return success;
        }
    }

    internal static string Display(KeyboardKey key, Func<string, string> resource)
    {
        if (key.VirtualKey is >= 0x70 and <= 0x87) return "F" + (key.VirtualKey - 0x6F);
        if (key.VirtualKey is >= 0x60 and <= 0x69) return resource("KeyNumpad") + " " + (key.VirtualKey - 0x60);
        if (key.VirtualKey is >= 0x6A and <= 0x6F)
            return resource("KeyNumpad") + " " + "*+,−./"[key.VirtualKey - 0x6A];
        if (!key.Extended && key.Scan is >= 0x47 and <= 0x53 && key.VirtualKey is >= 0x21 and <= 0x2E or 0x0C)
        {
            // Shift or Num Lock can report keypad positions as navigation VKs.
            char position = "789-456+1230."[key.Scan - 0x47];
            return resource("KeyNumpad") + " " + position;
        }
        string? name = key.VirtualKey switch
        {
            0x10 => "Shift", 0x11 => "Ctrl", 0x12 => "Alt", 0xA0 => "LeftShift", 0xA1 => "RightShift",
            0xA2 => "LeftCtrl", 0xA3 => "RightCtrl", 0xA4 => "LeftAlt", 0xA5 => "RightAlt",
            0x5B => "LeftWin", 0x5C => "RightWin", 0x5D => "Menu", 0x0D when key.Extended => "NumpadEnter",
            0x08 => "Backspace", 0x09 => "Tab", 0x0D => "Enter", 0x13 => "Pause", 0x14 => "CapsLock",
            0x1B => "Escape", 0x20 => "Space", 0x21 => "PageUp", 0x22 => "PageDown", 0x23 => "End",
            0x24 => "Home", 0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down", 0x2C => "Print",
            0x2D => "Insert", 0x2E => "Delete", 0x90 => "NumLock", 0x91 => "ScrollLock",
            0xAD => "Mute", 0xAE => "VolumeDown", 0xAF => "VolumeUp", 0xB0 => "Next", 0xB1 => "Previous",
            0xB2 => "StopMedia", 0xB3 => "PlayMedia", _ => null
        };
        if (name is not null) return resource("Key" + name);
        var layout = KeyboardNative.GetKeyboardLayout(0);
        uint character = KeyboardNative.MapVirtualKeyEx(key.VirtualKey, 2, layout) & 0xFFFF;
        if (character >= 32 && !char.IsControl((char)character)) return char.ToUpperInvariant((char)character).ToString();
        uint scan = key.Scan == 0 ? KeyboardNative.MapVirtualKeyEx(key.VirtualKey, 4, layout) : key.Scan;
        var label = new StringBuilder(128);
        int info = (int)((scan & 0xFF) << 16);
        if (key.Extended || (scan >> 8) == 0xE0) info |= 1 << 24;
        if (scan != 0 && KeyboardNative.GetKeyNameText(info, label, label.Capacity) > 0) return label.ToString();
        return resource("KeyUnknown") + " " + key.VirtualKey.ToString("X2", CultureInfo.InvariantCulture);
    }
}

internal sealed class ChordCapture
{
    private readonly Dictionary<(int Position, bool Extended), KeyboardKey> held = [];
    internal List<KeyTransition> Transitions { get; } = [];

    internal bool Record(KeyboardKey key, bool up)
    {
        if (!key.Valid) return false;
        // VK can change before key-up when the layout or Num Lock state changes.
        var position = (key.Scan != 0 ? key.Scan : 256 + key.VirtualKey, key.Extended);
        if (!up)
        {
            if (!held.TryAdd(position, key)) return false;
            Transitions.Add(new(key));
            if (key.VirtualKey != 0x13) return false;
            // Some keyboards deliver Pause as a make-only event.
            up = true;
        }
        if (up && held.Remove(position, out var original)) Transitions.Add(new(original, true));
        else if (key.VirtualKey == 0x2C && Transitions.Count == 0)
        {
            // Windows can deliver Print Screen to the focused control only on release.
            Transitions.Add(new(key));
            Transitions.Add(new(key, true));
        }
        return Transitions.Count != 0 && held.Count == 0;
    }
}

internal static class KeyboardNative
{
    internal static bool VirtualExtended(ushort key) => key is 0x21 or 0x22 or 0x23 or 0x24 or
        >= 0x25 and <= 0x28 or 0x2C or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or
        0x90 or 0xA3 or 0xA5 or >= 0xA6 and <= 0xB7;

    [DllImport("user32.dll")] internal static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint MapVirtualKeyEx(uint code, uint kind, nint layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetKeyNameText(int parameter, StringBuilder name, int maximum);
}
