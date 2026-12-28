using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace PaperEdge.App.Services;

/// <summary>System tray icon and its menu. All events are raised on the UI thread.</summary>
public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _quickAddItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly Icon _icon;
    private bool _disposed;

    public TrayService()
    {
        _icon = LoadTrayIcon();
        _menu = new ContextMenuStrip { ShowImageMargin = false };

        var menuFont = SystemFonts.MenuFont ?? SystemFonts.DefaultFont;
        var openItem = new ToolStripMenuItem("打开待办面板") { Font = new Font(menuFont, FontStyle.Bold) };
        openItem.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);

        _quickAddItem = new ToolStripMenuItem("快速记录");
        _quickAddItem.Click += (_, _) => QuickAddRequested?.Invoke(this, EventArgs.Empty);

        _autostartItem = new ToolStripMenuItem("开机自启动");
        _autostartItem.Click += (_, _) => AutostartToggleRequested?.Invoke(this, EventArgs.Empty);

        var settingsItem = new ToolStripMenuItem("设置…");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);

        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _menu.Items.Add(openItem);
        _menu.Items.Add(_quickAddItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autostartItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "纸边待办 · PaperEdge",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenRequested?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? OpenRequested;
    public event EventHandler? QuickAddRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? AutostartToggleRequested;

    public void SetAutostartChecked(bool value) => _autostartItem.Checked = value;

    public void SetQuickAddShortcut(string display)
    {
        _quickAddItem.Text = string.IsNullOrWhiteSpace(display) ? "快速记录" : $"快速记录（{display}）";
    }

    public void ShowBalloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(4000, title, text, icon);
        }
        catch
        {
            // A missing explorer tray must not crash the app.
        }
    }

    private static Icon LoadTrayIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/PaperEdge.ico"));
        if (resource is not null)
        {
            using var stream = resource.Stream;
            return new Icon(stream, new Size(32, 32));
        }

        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
        {
            var extracted = Icon.ExtractAssociatedIcon(exe);
            if (extracted is not null) return extracted;
        }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
