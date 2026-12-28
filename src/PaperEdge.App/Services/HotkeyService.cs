using System;
using System.Collections.Generic;
using System.Windows.Interop;
using PaperEdge.App.Infrastructure;

namespace PaperEdge.App.Services;

public sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 0xE701;
    private const int ProbeId = 0xE702;

    private readonly IntPtr _handle;
    private readonly HwndSource? _source;
    private bool _registered;
    private bool _disposed;

    public HotkeyService(IntPtr handle)
    {
        _handle = handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);
    }

    public event EventHandler? Pressed;

    public bool IsRegistered => _registered;
    public int Modifiers { get; private set; }
    public int VirtualKey { get; private set; }

    /// <summary>Registers (mods, vk) as the active hotkey, unregistering any previous one first.</summary>
    public bool TryRegister(int modifiers, int virtualKey)
    {
        Unregister();
        if (modifiers == 0 || virtualKey == 0) return false;
        if (!NativeMethods.RegisterHotKey(_handle, HotkeyId, (uint)modifiers | NativeMethods.MOD_NOREPEAT, (uint)virtualKey))
        {
            return false;
        }

        Modifiers = modifiers;
        VirtualKey = virtualKey;
        _registered = true;
        return true;
    }

    /// <summary>Checks whether a combination is free without disturbing the active hotkey.</summary>
    public bool Probe(int modifiers, int virtualKey)
    {
        if (modifiers == 0 || virtualKey == 0 || _handle == IntPtr.Zero) return false;
        if (modifiers == Modifiers && virtualKey == VirtualKey && _registered) return false;
        if (!NativeMethods.RegisterHotKey(_handle, ProbeId, (uint)modifiers | NativeMethods.MOD_NOREPEAT, (uint)virtualKey))
        {
            return false;
        }
        NativeMethods.UnregisterHotKey(_handle, ProbeId);
        return true;
    }

    public void Unregister()
    {
        if (!_registered) return;
        NativeMethods.UnregisterHotKey(_handle, HotkeyId);
        _registered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
        _source?.RemoveHook(WndProc);
    }
}

public static class HotkeyFormatter
{
    private static readonly Dictionary<int, string> KeyNames = new()
    {
        [0x08] = "Backspace",
        [0x09] = "Tab",
        [0x0D] = "Enter",
        [0x13] = "Pause",
        [0x14] = "CapsLock",
        [0x1B] = "Esc",
        [0x20] = "Space",
        [0x21] = "PageUp",
        [0x22] = "PageDown",
        [0x23] = "End",
        [0x24] = "Home",
        [0x25] = "←",
        [0x26] = "↑",
        [0x27] = "→",
        [0x28] = "↓",
        [0x2C] = "PrintScreen",
        [0x2D] = "Insert",
        [0x2E] = "Delete",
        [0x90] = "NumLock",
        [0x91] = "ScrollLock",
        [0xBA] = ";",
        [0xBB] = "=",
        [0xBC] = ",",
        [0xBD] = "-",
        [0xBE] = ".",
        [0xBF] = "/",
        [0xC0] = "`",
        [0xDB] = "[",
        [0xDC] = "\\",
        [0xDD] = "]",
        [0xDE] = "'",
    };

    public static string Format(int modifiers, int virtualKey)
    {
        var parts = new List<string>();
        if ((modifiers & (int)NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & (int)NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & (int)NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & (int)NativeMethods.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(KeyName(virtualKey));
        return string.Join(" + ", parts);
    }

    public static string KeyName(int virtualKey)
    {
        if (virtualKey >= 0x41 && virtualKey <= 0x5A) return ((char)virtualKey).ToString();
        if (virtualKey >= 0x30 && virtualKey <= 0x39) return ((char)virtualKey).ToString();
        if (virtualKey >= 0x60 && virtualKey <= 0x69) return "Num" + (virtualKey - 0x60);
        if (virtualKey >= 0x70 && virtualKey <= 0x87) return "F" + (virtualKey - 0x6F);
        if (KeyNames.TryGetValue(virtualKey, out var name)) return name;
        return "Key" + virtualKey;
    }

    public static bool IsModifierKey(int virtualKey)
    {
        return virtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;
    }
}
