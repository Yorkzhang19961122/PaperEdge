using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using PaperEdge.Core;

namespace PaperEdge.App.Infrastructure;

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public sealed record MonitorArea(string DeviceName, PixelRect Bounds, PixelRect Work, bool IsPrimary);

/// <summary>
/// Win32-pixel positioning for edge-docked windows. Layout sizes stay in WPF DIPs, so
/// mixed-DPI setups are handled by always positioning with physical pixels and re-aligning
/// after DPI / display changes.
/// </summary>
public static class WindowLayout
{
    public const double CapsuleMargin = 0;  // compact capsule tab sits flush on the screen edge
    public const double FlyoutMargin = 10;  // transparent shadow margin inside flyout windows

    public static void ApplyToolWindow(Window window, bool noActivate)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        var exStyle = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;
        if (noActivate) exStyle |= NativeMethods.WS_EX_NOACTIVATE;
        else exStyle &= ~NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public static MonitorArea GetMonitorForDevice(string? deviceName)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var screen = screens.FirstOrDefault(s => deviceName is not null && string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                     ?? screens.FirstOrDefault(s => s.Primary)
                     ?? screens.FirstOrDefault();
        if (screen is null)
        {
            return new MonitorArea("", new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), true);
        }

        return FromScreen(screen);
    }

    public static MonitorArea GetMonitorForPoint(int x, int y)
    {
        var handle = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = x, Y = y }, NativeMethods.MONITOR_DEFAULTTONEAREST);
        return FromMonitorHandle(handle);
    }

    public static MonitorArea GetMonitorForWindow(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return GetMonitorForDevice(null);
        return FromMonitorHandle(NativeMethods.MonitorFromWindow(handle, NativeMethods.MONITOR_DEFAULTTONEAREST));
    }

    private static MonitorArea FromMonitorHandle(IntPtr monitorHandle)
    {
        var info = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (monitorHandle != IntPtr.Zero && NativeMethods.GetMonitorInfo(monitorHandle, ref info))
        {
            var bounds = new PixelRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
            var work = new PixelRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
            var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s =>
                s.Bounds.Left == bounds.Left && s.Bounds.Top == bounds.Top &&
                s.Bounds.Right == bounds.Right && s.Bounds.Bottom == bounds.Bottom);
            return new MonitorArea(screen?.DeviceName ?? string.Empty, bounds, work, screen?.Primary ?? false);
        }

        return GetMonitorForDevice(null);
    }

    private static MonitorArea FromScreen(System.Windows.Forms.Screen screen)
    {
        var b = screen.Bounds;
        var w = screen.WorkingArea;
        return new MonitorArea(
            screen.DeviceName,
            new PixelRect(b.Left, b.Top, b.Right, b.Bottom),
            new PixelRect(w.Left, w.Top, w.Right, w.Bottom),
            screen.Primary);
    }

    public static void AlignCapsule(Window capsule, MonitorArea monitor, DockSide side, double anchorRatio)
    {
        var handle = new WindowInteropHelper(capsule).Handle;
        if (handle == IntPtr.Zero) return;
        if (!NativeMethods.GetWindowRect(handle, out var rect)) return;

        var work = monitor.Work;
        var x = side == DockSide.Right ? work.Right - rect.Width : work.Left;
        var centerY = work.Top + (int)Math.Round(anchorRatio * work.Height);
        var maxY = Math.Max(work.Top, work.Bottom - rect.Height);
        var y = Math.Clamp(centerY - rect.Height / 2, work.Top, maxY);
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Places a flyout window right beside the visible capsule card, vertically centered on
    /// the capsule and clamped to the work area. The flyout's transparent shadow margin
    /// provides the visual gap, so the two window rectangles never overlap.
    /// When <paramref name="preferredTop"/> is supplied the flyout keeps that top edge (clamped
    /// to the work area) instead of being re-centered, so height changes inside the panel do not
    /// make it jump up and down.
    /// </summary>
    public static void AlignFlyout(Window flyout, Window capsule, MonitorArea monitor, DockSide side, int? preferredTop = null)
    {
        var flyoutHandle = new WindowInteropHelper(flyout).Handle;
        var capsuleHandle = new WindowInteropHelper(capsule).Handle;
        if (flyoutHandle == IntPtr.Zero || capsuleHandle == IntPtr.Zero) return;
        if (!NativeMethods.GetWindowRect(flyoutHandle, out var flyRect)) return;
        if (!NativeMethods.GetWindowRect(capsuleHandle, out var capRect)) return;

        var scale = GetScale(capsuleHandle);
        var capsuleMarginPx = (int)Math.Round(CapsuleMargin * scale);
        var visibleCapsuleLeft = capRect.Left + capsuleMarginPx;
        var visibleCapsuleRight = capRect.Right - capsuleMarginPx;

        var work = monitor.Work;
        var x = side == DockSide.Right ? visibleCapsuleLeft - flyRect.Width : visibleCapsuleRight;
        var maxX = Math.Max(work.Left, work.Right - flyRect.Width);
        x = Math.Clamp(x, work.Left, maxX);

        var maxY = Math.Max(work.Top, work.Bottom - flyRect.Height);
        int y;
        if (preferredTop is int top)
        {
            y = Math.Clamp(top, work.Top, maxY);
        }
        else
        {
            var centerY = (capRect.Top + capRect.Bottom) / 2;
            y = Math.Clamp(centerY - flyRect.Height / 2, work.Top, maxY);
        }

        NativeMethods.SetWindowPos(flyoutHandle, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    public static void AlignReminder(Window reminder, MonitorArea monitor, int marginDip = 4)
    {
        var handle = new WindowInteropHelper(reminder).Handle;
        if (handle == IntPtr.Zero) return;
        if (!NativeMethods.GetWindowRect(handle, out var rect)) return;

        var scale = GetScale(handle);
        var margin = (int)Math.Round(marginDip * scale);
        var work = monitor.Work;
        var x = Math.Max(work.Left, work.Right - rect.Width - margin);
        var y = Math.Max(work.Top, work.Bottom - rect.Height - margin);
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>Places a flyout at (x,y) in physical pixels and clamps it to the monitor's work area.</summary>
    public static void AlignAt(Window window, MonitorArea monitor, int preferredX, int preferredY)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        if (!NativeMethods.GetWindowRect(handle, out var rect)) return;

        var work = monitor.Work;
        var x = Math.Clamp(preferredX, work.Left, Math.Max(work.Left, work.Right - rect.Width));
        var y = Math.Clamp(preferredY, work.Top, Math.Max(work.Top, work.Bottom - rect.Height));
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    public static void MoveWindow(Window window, int x, int y)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    public static double GetScale(IntPtr handle)
    {
        var dpi = NativeMethods.GetDpiForWindow(handle);
        return dpi <= 0 ? 1.0 : dpi / 96.0;
    }

    public static PixelRect GetWindowRect(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero && NativeMethods.GetWindowRect(handle, out var rect))
        {
            return new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
        return new PixelRect(0, 0, 0, 0);
    }
}

/// <summary>Detects a foreground full-screen window that should make the capsule step aside.</summary>
public static class FullscreenDetector
{
    private static readonly string[] ShellClasses =
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "MultitaskingViewFrame", "XamlExplorerHostIslandWindow",
    };

    public static bool IsForegroundFullscreen()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        if (!NativeMethods.IsWindowVisible(foreground) || NativeMethods.IsIconic(foreground)) return false;

        NativeMethods.GetWindowThreadProcessId(foreground, out var processId);
        if (processId == (uint)Environment.ProcessId) return false;

        var className = new StringBuilder(256);
        NativeMethods.GetClassName(foreground, className, className.Capacity);
        var cls = className.ToString();
        if (ShellClasses.Any(c => string.Equals(c, cls, StringComparison.OrdinalIgnoreCase))) return false;

        var style = NativeMethods.GetWindowLongPtr(foreground, NativeMethods.GWL_STYLE).ToInt64();
        if ((style & NativeMethods.WS_CAPTION) != 0) return false; // maximized normal windows keep their caption

        var monitor = NativeMethods.MonitorFromWindow(foreground, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return false;
        if (!NativeMethods.GetWindowRect(foreground, out var rect)) return false;

        return rect.Left <= info.rcMonitor.Left && rect.Top <= info.rcMonitor.Top &&
               rect.Right >= info.rcMonitor.Right && rect.Bottom >= info.rcMonitor.Bottom;
    }
}
