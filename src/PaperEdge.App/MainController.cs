using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PaperEdge.App.Infrastructure;
using PaperEdge.App.Services;
using PaperEdge.App.ViewModels;
using PaperEdge.App.Views;
using PaperEdge.Core;
using Microsoft.Win32;

namespace PaperEdge.App;

/// <summary>
/// Owns the data store, all windows and the platform integrations, and wires the small
/// interactions (hover peek, panel auto-collapse, reminders, quick capture, tray) together.
/// </summary>
public sealed class MainController : IDisposable
{
    private static Dispatcher Dispatcher => Application.Current?.Dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;

    private readonly JsonDataStore _dataStore;
    private readonly LoadResult _loadResult;
    private readonly TodoStore _store;
    private readonly Func<DateTimeOffset> _clock = () => DateTimeOffset.Now;
    private readonly ThemeManager _theme = new();

    private readonly TrayService _tray;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _fullscreenTimer;
    private readonly DispatcherTimer _peekShowTimer;
    private readonly DispatcherTimer _peekHideTimer;

    private readonly CapsuleViewModel _capsuleVm = new();
    private readonly PanelViewModel _panelVm;
    private readonly PeekViewModel _peekVm;
    private readonly ReminderCenter _reminderCenter;

    private readonly CapsuleWindow _capsuleWindow;
    private readonly PanelWindow _panelWindow;
    private readonly PeekWindow _peekWindow;
    private readonly QuickAddWindow _quickAddWindow;
    private readonly ReminderWindow _reminderWindow;

    private HotkeyService? _hotkey;
    private SettingsWindow? _settingsWindow;
    private bool _hotkeyRegistrationFailed;
    private bool _panelOpen;
    private int? _panelTopPx;
    private bool _panelAlignQueued;
    private bool _panelAlignReanchorQueued;
    private bool _peekVisible;
    private bool _capsuleHidden;
    private bool _draggingCapsule;
    private long _panelShownTick;
    private long _panelAutoClosedAtTick = -1;
    private IntPtr _previousForeground;
    private bool _settingsSaveHandled;
    private bool _saveErrorNotified;
    private bool _disposed;
    private string _lastTimelineSignature = "";

    /// <summary>Indirection over GetCursorPos so the controller smoke can supply a virtual cursor.</summary>
    private Func<NativeMethods.POINT> _cursorProvider = ReadCursor;

    private static NativeMethods.POINT ReadCursor()
    {
        NativeMethods.GetCursorPos(out var point);
        return point;
    }

    public MainController(string dataDirectory, string[] args)
    {
        _dataStore = new JsonDataStore(dataDirectory, _clock);
        _loadResult = _dataStore.Load();
        _store = new TodoStore(_loadResult.Data, _clock);
        NormalizeSettingsBeforeStartup();

        // Apply the saved theme first: windows and view models resolve theme brushes as they are built.
        _theme.Apply(_store.Settings.Theme);

        // Snapshot start-of-day data only when a valid primary file already existed. On a fresh
        // (or recovered) start there is no primary file yet; the first real save creates today's
        // backup from actual content instead of an empty placeholder.
        if (File.Exists(_dataStore.DataFilePath))
        {
            try
            {
                _dataStore.EnsureDailyBackup(_store.Data, _clock());
            }
            catch
            {
                // Best effort; every later save also tries to create today's backup.
            }
        }

        _panelVm = new PanelViewModel(_store, _clock);
        _peekVm = new PeekViewModel(_store, _clock);
        _reminderCenter = new ReminderCenter(_store, _clock);

        _capsuleWindow = new CapsuleWindow { DataContext = _capsuleVm };
        _panelWindow = new PanelWindow { DataContext = _panelVm };
        _peekWindow = new PeekWindow { DataContext = _peekVm };
        _quickAddWindow = new QuickAddWindow();
        _reminderWindow = new ReminderWindow { DataContext = _reminderCenter };

        _tray = new TrayService();
        _tray.SetAutostartChecked(_store.Settings.StartWithWindows);
        _tray.SetQuickAddShortcut(HotkeyFormatter.Format(_store.Settings.QuickAddHotkey.Modifiers, _store.Settings.QuickAddHotkey.VirtualKey));
        _tray.OpenRequested += (_, _) => Dispatch(ShowPanel);
        _tray.QuickAddRequested += (_, _) => Dispatch(ShowQuickAdd);
        _tray.SettingsRequested += (_, _) => Dispatch(OpenSettings);
        _tray.ExitRequested += (_, _) => Dispatch(RequestExit);
        _tray.AutostartToggleRequested += (_, _) => Dispatch(ToggleAutostartFromTray);

        _saveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += OnSaveTimerTick;

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _tickTimer.Tick += OnTick;

        _fullscreenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _fullscreenTimer.Tick += (_, _) => ApplyFullscreenState();

        _peekShowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _peekShowTimer.Tick += OnPeekShowTimerTick;

        _peekHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _peekHideTimer.Tick += OnPeekHideTimerTick;

        // Window and view-model events.
        _capsuleWindow.CapsuleClicked += OnCapsuleClicked;
        _capsuleWindow.DragStarted += OnCapsuleDragStarted;
        _capsuleWindow.DragEnded += OnCapsuleDragEnded;
        _capsuleWindow.PointerEntered += OnCapsulePointerEnter;
        _capsuleWindow.PointerExited += OnCapsulePointerExit;
        _capsuleWindow.ContextRequested += ShowCapsuleContextMenu;
        _capsuleWindow.DpiChanged += (_, _) => OnCapsuleGeometryChanged();

        _panelWindow.CloseRequested += () => { if (!_disposed) ClosePanel(); };
        _panelWindow.AutoCloseRequested += OnPanelAutoCloseRequested;
        _panelWindow.SettingsRequested += () => { if (!_disposed) OpenSettings(); };
        // Defer alignment until after WPF's render/size pass: inside SizeChanged the Win32 rect can
        // still hold the previous height, which would clamp the pinned top against stale geometry.
        _panelWindow.SizeChanged += (_, _) => { if (_panelOpen && _panelWindow.IsVisible) QueuePanelAlign(reanchor: false); };
        _panelWindow.DpiChanged += (_, _) => OnPanelGeometryChanged();

        _peekWindow.OpenRequested += OnPeekOpenRequested;
        _peekWindow.PointerEntered += OnPeekPointerEnter;
        _peekWindow.PointerExited += OnPeekPointerExit;
        _peekWindow.SizeChanged += (_, _) => { if (_peekVisible) AlignPeek(); };
        _peekWindow.DpiChanged += (_, _) => { if (_peekVisible) AlignPeek(); };

        _quickAddWindow.SubmitHandler = QuickAddSubmit;
        _quickAddWindow.Dismissed += OnQuickAddDismissed;
        _quickAddWindow.SizeChanged += (_, _) => { if (_quickAddWindow.IsVisible) AlignQuickAdd(); };

        _reminderWindow.SizeChanged += (_, _) => { if (_reminderWindow.IsVisible) AlignReminder(); };
        _reminderWindow.DpiChanged += (_, _) => { if (_reminderWindow.IsVisible) AlignReminder(); };

        // Store and reminder events.
        _store.SaveRequested += OnStoreSaveRequested;
        _store.SettingsChanged += OnStoreSettingsChanged;
        _store.Changed += OnStoreChanged;
        _reminderCenter.Changed += OnRemindersChanged;
        _reminderCenter.AlertRequested += OnReminderAlert;

        // Capsule handle, global hotkey and first show.
        var capsuleHandle = new WindowInteropHelper(_capsuleWindow).EnsureHandle();
        _hotkey = new HotkeyService(capsuleHandle);
        _hotkey.Pressed += OnHotkeyPressed;
        var hotkey = _store.Settings.QuickAddHotkey;
        _hotkeyRegistrationFailed = !_hotkey.TryRegister(hotkey.Modifiers, hotkey.VirtualKey);

        _capsuleWindow.Left = -32000;
        _capsuleWindow.Top = -32000;
        _capsuleWindow.Show();
        DockCapsuleWithRetry();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.SessionEnding += OnSessionEnding;

        UpdateCapsuleCounts();
        _lastTimelineSignature = ComputeTimelineSignature(_clock());
    }

    private bool _started;

    /// <summary>Shows first-run hints and processes developer/startup flags. Call once after construction.</summary>
    public void Start(string[] args)
    {
        if (_started) return;
        _started = true;

        if (_store.Settings.StartWithWindows) AutostartService.EnsureCurrentExecutable();

        if (HasArg(args, "--seed-demo"))
        {
            DemoDataSeeder.Seed(_store);
        }

        var firstRun = !_store.Settings.HasCompletedFirstRun;
        if (firstRun) _store.UpdateSettings(s => s.HasCompletedFirstRun = true);

        if (!File.Exists(_dataStore.DataFilePath))
        {
            FlushSaveNow(showError: true);
        }

        _tickTimer.Start();
        _fullscreenTimer.Start();

        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (_disposed) return;

            if (_loadResult.RecoveredFrom is not null || _loadResult.CorruptCopyPath is not null)
            {
                ShowRecoveryMessage();
            }

            if (_hotkeyRegistrationFailed)
            {
                _tray.ShowBalloon("全局快捷键未生效", "默认快捷键可能已被其他程序占用，可在设置中修改。", System.Windows.Forms.ToolTipIcon.Warning);
            }

            if (HasArg(args, "--quick-add")) ShowQuickAdd();
            else if (HasArg(args, "--settings")) OpenSettings();
            else if (firstRun || HasArg(args, "--open-panel")) ShowPanel();

            CheckReminders();
        }));
    }

    private static bool HasArg(string[] args, string flag)
        => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private void Dispatch(Action action)
    {
        if (_disposed) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    // ------------------------------------------------------------------ settings normalization / apply

    private void NormalizeSettingsBeforeStartup()
    {
        var settings = _store.Settings;
        settings.CapsuleAnchorRatio = Math.Clamp(double.IsFinite(settings.CapsuleAnchorRatio) ? settings.CapsuleAnchorRatio : 0.42, 0, 1);
        if (!string.IsNullOrWhiteSpace(settings.CapsuleScreen) &&
            !System.Windows.Forms.Screen.AllScreens.Any(s => string.Equals(s.DeviceName, settings.CapsuleScreen, StringComparison.OrdinalIgnoreCase)))
        {
            settings.CapsuleScreen = null;
        }
    }

    private void OnStoreSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        ApplySettings();
        FlushSaveNow(showError: false);
        _saveTimer.Stop();
        _settingsSaveHandled = true;
    }

    private void ApplySettings()
    {
        if (_disposed) return;
        var settings = _store.Settings;
        var wasDark = _theme.IsDarkResolved;
        _theme.Apply(settings.Theme);

        _tray.SetAutostartChecked(settings.StartWithWindows);
        _tray.SetQuickAddShortcut(HotkeyFormatter.Format(settings.QuickAddHotkey.Modifiers, settings.QuickAddHotkey.VirtualKey));

        ApplyTopmost();

        if (!settings.HoverPreview && _peekVisible) HidePeek();
        if (!settings.RemindersEnabled && _reminderWindow.IsVisible) _reminderCenter.DismissAll();

        if (wasDark != _theme.IsDarkResolved)
        {
            _panelVm.Refresh();
            _peekVm.Refresh();
        }

        UpdateCapsuleCounts();
        ApplyFullscreenState();
    }

    private void ApplyTopmost()
    {
        var topmost = _store.Settings.AlwaysOnTop;
        _capsuleWindow.Topmost = topmost;
        _panelWindow.Topmost = topmost;
        _peekWindow.Topmost = topmost;
        // Quick capture and reminders always float so alerts are not hidden under the active app.
        _quickAddWindow.Topmost = true;
        _reminderWindow.Topmost = true;
    }

    // ------------------------------------------------------------------ persistence

    private void OnStoreSaveRequested(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_settingsSaveHandled)
        {
            _settingsSaveHandled = false;
            return;
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnSaveTimerTick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        FlushSaveNow(showError: false);
    }

    private void FlushSaveNow(bool showError)
    {
        _saveTimer.Stop();
        try
        {
            _dataStore.Save(_store.Data, _clock());
            _saveErrorNotified = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LogError("保存数据失败", ex);
            if (showError) ShowSaveError(ex);
            else if (!_saveErrorNotified)
            {
                _saveErrorNotified = true;
                _tray.ShowBalloon("保存失败", ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
            }
        }
    }

    private void ShowSaveError(Exception ex)
    {
        if (_disposed) return;
        MessageBox.Show(
            "保存数据失败：\n" + ex.Message + "\n\n请检查磁盘空间或数据目录权限。当前修改可能尚未写入磁盘。",
            "纸边待办",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void LogError(string context, Exception ex)
    {
        try
        {
            var directory = Path.Combine(_dataStore.DataDirectory, "logs");
            Directory.CreateDirectory(directory);
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {context}: {ex}\n\n";
            File.AppendAllText(Path.Combine(directory, "error.log"), line, new UTF8Encoding(false));
        }
        catch
        {
            // Never let logging mask the original failure.
        }
    }

    private void ShowRecoveryMessage()
    {
        var text = new StringBuilder();
        string title;
        if (_loadResult.RecoveredFrom is not null)
        {
            title = "已从备份恢复数据";
            text.AppendLine("主数据文件无法读取，已从备份恢复：");
            text.AppendLine(_loadResult.RecoveredFrom);
            if (_loadResult.CorruptCopyPath is not null)
            {
                text.AppendLine();
                text.AppendLine("损坏的原文件已保留在：");
                text.AppendLine(_loadResult.CorruptCopyPath);
            }
            text.AppendLine();
            text.Append("恢复的数据可能不是最新，请检查后继续使用。");
        }
        else
        {
            title = "数据文件无法读取";
            text.AppendLine("数据文件无法读取已保留损坏文件，并启动了空白数据：");
            if (_loadResult.CorruptCopyPath is not null) text.AppendLine(_loadResult.CorruptCopyPath);
            text.AppendLine();
            text.Append("如果这不是预期情况，请先从备份目录手动恢复，再继续录入。");
        }

        MessageBox.Show(text.ToString(), title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ------------------------------------------------------------------ store change handlers

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        UpdateCapsuleCounts();
        _lastTimelineSignature = ComputeTimelineSignature(_clock());
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _reminderCenter.CheckNow();
        RefreshTimeSensitiveViews();
        ApplyFullscreenState();
    }

    private void RefreshTimeSensitiveViews()
    {
        if (_disposed) return;
        var now = _clock();
        var signature = ComputeTimelineSignature(now);
        if (signature != _lastTimelineSignature)
        {
            _lastTimelineSignature = signature;
            _panelVm.Refresh();
            _peekVm.Refresh();
        }
        UpdateCapsuleCounts();
    }

    private string ComputeTimelineSignature(DateTimeOffset now)
    {
        var builder = new StringBuilder();
        builder.Append(now.Date.Ticks);
        foreach (var task in _store.Tasks)
        {
            if (task.IsCompleted) continue;
            builder.Append('|').Append(task.Id).Append(':').Append((int)TaskRules.Classify(task, now));
        }
        return builder.ToString();
    }

    private void UpdateCapsuleCounts()
    {
        _capsuleVm.Update(TaskRules.CountCapsule(_store.Tasks, _clock()));
    }

    // ------------------------------------------------------------------ global hotkey and quick capture

    private void OnHotkeyPressed(object? sender, EventArgs e) => ShowQuickAdd();

    private void ShowQuickAdd()
    {
        if (_disposed) return;

        if (_quickAddWindow.IsVisible)
        {
            _quickAddWindow.Activate();
            _quickAddWindow.FocusInput();
            return;
        }

        if (_panelOpen && _panelWindow.IsVisible && !_panelVm.IsEditorOpen)
        {
            HidePeek(immediate: true);
            _panelWindow.Activate();
            _panelWindow.FocusQuickAdd();
            return;
        }

        _previousForeground = NativeMethods.GetForegroundWindow();
        HidePeek(immediate: true);
        _quickAddWindow.ResetInput();
        _quickAddWindow.Left = -32000;
        _quickAddWindow.Top = -32000;
        _quickAddWindow.Show();
        _quickAddWindow.UpdateLayout();
        AlignQuickAdd();
        _quickAddWindow.Activate();
        _quickAddWindow.FocusInput();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_disposed && _quickAddWindow.IsVisible) AlignQuickAdd();
        }));
    }

    private bool QuickAddSubmit(string text)
    {
        if (_disposed) return false;
        return _panelVm.AddQuickTask(text);
    }

    private void OnQuickAddDismissed()
    {
        var previous = _previousForeground;
        _previousForeground = IntPtr.Zero;
        if (previous != IntPtr.Zero)
        {
            try
            {
                NativeMethods.SetForegroundWindow(previous);
            }
            catch
            {
                // Restoring focus is best effort.
            }
        }
    }

    private (bool Ok, string? Error) TrySetHotkey(int modifiers, int virtualKey)
    {
        if (_disposed || _hotkey is null) return (false, "快捷键服务尚未就绪。");
        if (modifiers == 0) return (false, "快捷键至少需要 Ctrl、Alt、Shift 或 Win 之一。");
        if (virtualKey == 0) return (false, "不支持的按键，请换一个组合。");

        var current = _store.Settings.QuickAddHotkey;
        var sameAsStored = modifiers == current.Modifiers && virtualKey == current.VirtualKey;
        var currentlyRegistered = _hotkey.IsRegistered && sameAsStored;
        if (sameAsStored && currentlyRegistered) return (true, null);

        if (sameAsStored) // stored but had failed to register at startup
        {
            if (_hotkey.TryRegister(modifiers, virtualKey))
            {
                _hotkeyRegistrationFailed = false;
                return (true, null);
            }
            return (false, "该快捷键已被其他程序占用，请换一个组合。");
        }

        if (!_hotkey.Probe(modifiers, virtualKey))
        {
            return (false, "该快捷键已被其他程序占用，请换一个组合。");
        }

        _hotkey.Unregister();
        if (_hotkey.TryRegister(modifiers, virtualKey))
        {
            _store.UpdateSettings(s => s.QuickAddHotkey = new HotkeySetting { Modifiers = modifiers, VirtualKey = virtualKey });
            _hotkeyRegistrationFailed = false;
            return (true, null);
        }

        if (currentlyRegistered) _hotkey.TryRegister(current.Modifiers, current.VirtualKey);
        return (false, "快捷键注册失败，请换一个组合。");
    }

    // ------------------------------------------------------------------ tray / autostart / settings

    private void ToggleAutostartFromTray()
    {
        if (_disposed) return;
        var next = !_store.Settings.StartWithWindows;
        if (!AutostartService.TrySet(next, out var error))
        {
            _tray.ShowBalloon("无法修改开机自启动", error ?? "写入启动项失败。", System.Windows.Forms.ToolTipIcon.Warning);
            return;
        }
        _store.UpdateSettings(s => s.StartWithWindows = next);
    }

    private (bool Ok, string? Error) TrySetAutostartRegistry(bool enabled)
    {
        return AutostartService.TrySet(enabled, out var error) ? (true, null) : (false, error);
    }

    private string? BackupNow()
    {
        try
        {
            _dataStore.Save(_store.Data, _clock());
            _dataStore.CreateManualBackup(_store.Data, _clock());
            _saveErrorNotified = false;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LogError("立即备份失败", ex);
            return ex.Message;
        }
    }

    private void OpenDataDirectory()
    {
        Directory.CreateDirectory(_dataStore.DataDirectory);
        var info = new ProcessStartInfo("explorer.exe", $"\"{_dataStore.DataDirectory}\"") { UseShellExecute = true };
        Process.Start(info);
    }

    private void OpenSettings()
    {
        if (_disposed) return;
        HidePeek(immediate: true);
        if (_panelOpen) ClosePanel();
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Show();
            _settingsWindow.Activate();
            return;
        }

        var viewModel = new SettingsViewModel(_store, _dataStore.DataDirectory, TrySetAutostartRegistry, BackupNow, OpenDataDirectory);
        var window = new SettingsWindow(viewModel, TrySetHotkey);
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Show();
        window.Activate();
    }

    // ------------------------------------------------------------------ reminders

    private void CheckReminders()
    {
        if (_disposed) return;
        _reminderCenter.CheckNow();
    }

    private void OnRemindersChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_reminderCenter.Items.Count == 0)
        {
            _reminderWindow.Hide();
            return;
        }

        if (!_reminderWindow.IsVisible)
        {
            _reminderWindow.Left = -32000;
            _reminderWindow.Top = -32000;
            _reminderWindow.Show();
            _reminderWindow.UpdateLayout();
        }
        AlignReminder();
    }

    private void OnReminderAlert(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_store.Settings.ReminderSound)
        {
            try
            {
                System.Media.SystemSounds.Asterisk.Play();
            }
            catch
            {
                // Sound is optional.
            }
        }
    }

    // ------------------------------------------------------------------ panel lifecycle

    private void OnPanelAutoCloseRequested()
    {
        if (_disposed || !_panelOpen) return;
        // Ignore transient deactivation while the panel is still being shown/activated.
        if (Environment.TickCount64 - _panelShownTick < 300) return;
        if (_panelWindow.IsDraggingTask) return;
        if (_panelWindow.IsActive) return;

        // Pressing the non-activating capsule can briefly deactivate the panel before the
        // capsule's click handler runs. Let the capsule click toggle the panel instead of
        // auto-closing here, otherwise the same click closes and then immediately reopens it.
        if (IsCursorInsideCard(_capsuleWindow, WindowLayout.CapsuleMargin)) return;

        _panelAutoClosedAtTick = Environment.TickCount64;
        ClosePanel();
    }

    private void OnCapsuleClicked()
    {
        if (_disposed) return;
        if (_panelOpen)
        {
            ClosePanel();
            return;
        }

        // Fallback for the same race if the cursor already left the capsule before mouse-up:
        // do not let the click that coincides with an auto-close immediately reopen the panel.
        if (Environment.TickCount64 - _panelAutoClosedAtTick < 400) return;
        ShowPanel();
    }

    public void ShowPanelFromExternal()
    {
        Dispatch(ShowPanel);
    }

    private void ShowPanel()
    {
        if (_disposed) return;
        HidePeek(immediate: true);

        if (_panelOpen)
        {
            _panelWindow.Activate();
            if (!_panelVm.IsEditorOpen) _panelWindow.FocusQuickAdd();
            return;
        }

        _panelOpen = true;
        _panelAutoClosedAtTick = -1;
        _capsuleWindow.SetPanelOpen(true);
        _panelShownTick = Environment.TickCount64;

        _panelTopPx = null;
        _panelWindow.Left = -32000;
        _panelWindow.Top = -32000;
        _panelWindow.CancelAnimations();
        _panelWindow.Show();
        _panelWindow.UpdateLayout();
        UpdatePanelMaxHeight();
        AlignPanel(reanchor: true);
        _panelWindow.Activate();
        _panelWindow.PlayOpenAnimation(_store.Settings.CapsuleSide == DockSide.Right);
        if (!_panelVm.IsEditorOpen) _panelWindow.FocusQuickAdd();

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_disposed || !_panelOpen) return;
            UpdatePanelMaxHeight();
            AlignPanel();
        }));
    }

    private void ClosePanel()
    {
        if (_disposed || !_panelOpen) return;
        _panelOpen = false;
        _capsuleWindow.SetPanelOpen(false);
        HidePeek(immediate: true);
        _panelVm.ResetForClose();

        if (!_panelWindow.IsVisible) return;
        var toRight = _store.Settings.CapsuleSide == DockSide.Right;
        _panelWindow.PlayCloseAnimation(toRight, () =>
        {
            if (!_panelOpen) _panelWindow.Hide();
        });
    }

    private void OnCapsuleDragStarted()
    {
        if (_disposed) return;
        _draggingCapsule = true;
        StopPeekTimers();
        HidePeek(immediate: true);
        if (_panelOpen) ClosePanel();
        if (_quickAddWindow.IsVisible) _quickAddWindow.Hide();
    }

    private void OnCapsuleDragEnded()
    {
        if (_disposed) return;
        var windowRect = WindowLayout.GetWindowRect(_capsuleWindow);
        var cursor = _cursorProvider();
        var monitor = WindowLayout.GetMonitorForPoint(cursor.X, cursor.Y);
        var work = monitor.Work;
        var side = cursor.X < work.Left + work.Width / 2.0 ? DockSide.Left : DockSide.Right;
        var centerY = (windowRect.Top + windowRect.Bottom) / 2.0;
        var ratio = work.Height > 0 ? (centerY - work.Top) / work.Height : 0.42;
        ratio = Math.Clamp(ratio, 0, 1);

        _store.UpdateSettings(s =>
        {
            s.CapsuleSide = side;
            s.CapsuleScreen = monitor.DeviceName;
            s.CapsuleAnchorRatio = ratio;
        });

        _draggingCapsule = false;
        DockCapsuleWithRetry();
    }

    // ------------------------------------------------------------------ hover peek

    private void OnCapsulePointerEnter()
    {
        if (_disposed || _draggingCapsule) return;
        _peekHideTimer.Stop();
        if (!CanShowPeek()) return;
        _peekShowTimer.Stop();
        _peekShowTimer.Start();
    }

    private void OnCapsulePointerExit()
    {
        if (_disposed) return;
        _peekShowTimer.Stop();
        if (_peekVisible) SchedulePeekHide();
    }

    private void OnPeekPointerEnter()
    {
        _peekHideTimer.Stop();
        _peekShowTimer.Stop();
    }

    private void OnPeekPointerExit()
    {
        if (_peekVisible) SchedulePeekHide();
    }

    private bool CanShowPeek()
        => !_disposed && !_panelOpen && _store.Settings.HoverPreview && !_draggingCapsule && !_capsuleHidden &&
           _capsuleWindow.IsVisible && !_peekVisible;

    private void SchedulePeekHide()
    {
        _peekHideTimer.Stop();
        _peekHideTimer.Start();
    }

    private void StopPeekTimers()
    {
        _peekShowTimer.Stop();
        _peekHideTimer.Stop();
    }

    private void OnPeekShowTimerTick(object? sender, EventArgs e)
    {
        _peekShowTimer.Stop();
        if (!CanShowPeek()) return;
        if (!IsCursorInsideCard(_capsuleWindow, WindowLayout.CapsuleMargin)) return;
        ShowPeek();
    }

    private void OnPeekHideTimerTick(object? sender, EventArgs e)
    {
        _peekHideTimer.Stop();
        if (!_peekVisible) return;

        // The pointer may still be travelling across the small gap or resting on a card.
        if (IsCursorInsideCard(_capsuleWindow, WindowLayout.CapsuleMargin) ||
            IsCursorInsideCard(_peekWindow, WindowLayout.FlyoutMargin))
        {
            SchedulePeekHide();
            return;
        }
        HidePeek();
    }

    private bool IsCursorInsideCard(Window window, double marginDip)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return false;
        var cursor = _cursorProvider();
        if (!NativeMethods.GetWindowRect(handle, out var rect)) return false;

        var margin = (int)Math.Round(marginDip * WindowLayout.GetScale(handle));
        return cursor.X >= rect.Left + margin && cursor.X < rect.Right - margin &&
               cursor.Y >= rect.Top + margin && cursor.Y < rect.Bottom - margin;
    }

    private void ShowPeek()
    {
        if (!CanShowPeek()) return;
        _peekWindow.Left = -32000;
        _peekWindow.Top = -32000;
        _peekWindow.Opacity = 0;
        _peekWindow.Show(); // ShowActivated=False + WS_EX_NOACTIVATE: does not steal focus
        _peekWindow.UpdateLayout();
        AlignPeek();
        _peekVisible = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _peekWindow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_disposed && _peekVisible) AlignPeek();
        }));
    }

    private void HidePeek(bool immediate = false)
    {
        StopPeekTimers();
        var wasVisible = _peekVisible;
        _peekVisible = false;
        if (wasVisible || _peekWindow.IsVisible)
        {
            _peekWindow.BeginAnimation(UIElement.OpacityProperty, null);
            _peekWindow.Opacity = 1;
            _peekWindow.Hide();
        }
    }

    private void OnPeekOpenRequested()
    {
        if (_disposed) return;
        HidePeek(immediate: true);
        ShowPanel();
    }

    // ------------------------------------------------------------------ capsule positioning & fullscreen

    private void OnCapsuleGeometryChanged()
    {
        if (_disposed || _draggingCapsule) return;
        DockCapsuleWithRetry();
        if (_panelOpen) AlignPanel(reanchor: true);
        if (_peekVisible) AlignPeek();
    }

    private void OnPanelGeometryChanged()
    {
        if (_disposed) return;
        if (_panelOpen)
        {
            UpdatePanelMaxHeight();
            QueuePanelAlign(reanchor: false);
        }
    }

    private void DockCapsuleWithRetry()
    {
        if (_disposed || _capsuleHidden || _draggingCapsule) return;
        DockCapsuleNow();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_disposed || _capsuleHidden) return;
            DockCapsuleNow();
            if (_panelOpen) AlignPanel(reanchor: true);
            if (_peekVisible) AlignPeek();
        }));
    }

    private void DockCapsuleNow()
    {
        var settings = _store.Settings;
        var monitor = WindowLayout.GetMonitorForDevice(settings.CapsuleScreen);
        _capsuleWindow.SetDockSide(settings.CapsuleSide);
        WindowLayout.AlignCapsule(_capsuleWindow, monitor, settings.CapsuleSide, Math.Clamp(settings.CapsuleAnchorRatio, 0, 1));
    }

    private void AlignPanel(bool reanchor = false)
    {
        if (_disposed || !_panelWindow.IsVisible) return;
        var settings = _store.Settings;
        var monitor = WindowLayout.GetMonitorForDevice(settings.CapsuleScreen);

        // The panel grows/shrinks with its content (quick-add pickers, calendar, editor overlay).
        // Center it on the capsule only when it is first shown or the capsule/display moves; for
        // every content-driven height change keep the top edge fixed so the card never jumps.
        if (reanchor || _panelTopPx is null)
        {
            WindowLayout.AlignFlyout(_panelWindow, _capsuleWindow, monitor, settings.CapsuleSide);
            _panelTopPx = WindowLayout.GetWindowRect(_panelWindow).Top;
        }
        else
        {
            WindowLayout.AlignFlyout(_panelWindow, _capsuleWindow, monitor, settings.CapsuleSide, _panelTopPx);
        }
    }

    /// <summary>
    /// Coalesces content-driven size changes and aligns the panel after WPF has finished resizing
    /// the native window. With the pinned top edge this keeps the card completely still while
    /// pickers/calendar/editor expand or collapse; it only moves up if the bottom would leave the
    /// monitor's work area.
    /// </summary>
    private void QueuePanelAlign(bool reanchor)
    {
        if (_disposed) return;
        if (reanchor) _panelAlignReanchorQueued = true;
        if (_panelAlignQueued) return;
        _panelAlignQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _panelAlignQueued = false;
            var reanchorNow = _panelAlignReanchorQueued;
            _panelAlignReanchorQueued = false;
            if (_disposed || !_panelOpen || !_panelWindow.IsVisible) return;
            AlignPanel(reanchorNow);
        }));
    }

    private void AlignPeek()
    {
        if (_disposed || !_peekWindow.IsVisible) return;
        var settings = _store.Settings;
        var monitor = WindowLayout.GetMonitorForDevice(settings.CapsuleScreen);
        WindowLayout.AlignFlyout(_peekWindow, _capsuleWindow, monitor, settings.CapsuleSide);
    }

    private void AlignQuickAdd()
    {
        if (_disposed || !_quickAddWindow.IsVisible) return;
        var settings = _store.Settings;
        var monitor = WindowLayout.GetMonitorForDevice(settings.CapsuleScreen);
        WindowLayout.AlignFlyout(_quickAddWindow, _capsuleWindow, monitor, settings.CapsuleSide);
    }

    private void AlignReminder()
    {
        if (_disposed || !_reminderWindow.IsVisible) return;
        var monitor = WindowLayout.GetMonitorForDevice(null); // primary monitor
        WindowLayout.AlignReminder(_reminderWindow, monitor);
    }

    private void UpdatePanelMaxHeight()
    {
        if (_disposed) return;
        var settings = _store.Settings;
        var monitor = WindowLayout.GetMonitorForDevice(settings.CapsuleScreen);
        var handle = new WindowInteropHelper(_panelWindow).Handle;
        var scale = handle != IntPtr.Zero ? WindowLayout.GetScale(handle) : WindowLayout.GetScale(new WindowInteropHelper(_capsuleWindow).Handle);
        if (scale <= 0) scale = 1;
        var workHeightDip = monitor.Work.Height / scale;
        var heightDip = Math.Min(workHeightDip * 0.82, workHeightDip - 12);
        _panelWindow.MaxHeight = Math.Max(_panelWindow.MinHeight, heightDip);
    }

    private void ApplyFullscreenState()
    {
        if (_disposed) return;

        // Keep the current state while one of our own windows is in front (panel/quick-add/reminder):
        // toggling there would briefly reveal the capsule over the full-screen app behind us.
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(foreground, out var processId);
            if (processId == (uint)Environment.ProcessId) return;
        }

        var shouldHide = _store.Settings.AlwaysOnTop && _store.Settings.HideOnFullscreen && FullscreenDetector.IsForegroundFullscreen();
        if (shouldHide)
        {
            HidePeek(immediate: true);
            // Never close the panel or hide the capsule while the user is interacting with the panel;
            // some host/shell overlays look full-screen and would otherwise make a first launch seem
            // to have done nothing. Once the panel closes, the next tick hides the capsule if needed.
            if (_panelOpen) return;
            if (!_capsuleHidden)
            {
                _capsuleHidden = true;
                _capsuleWindow.Hide();
                LogInfo("全屏避让：隐藏胶囊");
            }
        }
        else if (_capsuleHidden)
        {
            _capsuleHidden = false;
            _capsuleWindow.Show();
            DockCapsuleWithRetry();
            LogInfo("全屏避让结束：显示胶囊");
        }
    }

    private void LogInfo(string message)
    {
        try
        {
            var directory = Path.Combine(_dataStore.DataDirectory, "logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "app.log");
            if (File.Exists(path) && new FileInfo(path).Length > 128 * 1024) File.Delete(path);
            File.AppendAllText(path, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {message}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch
        {
            // Diagnostic logging must never interfere with the app.
        }
    }

    // ------------------------------------------------------------------ capsule context menu

    private void ShowCapsuleContextMenu()
    {
        if (_disposed) return;
        StopPeekTimers();
        HidePeek(immediate: true);

        var menu = new ContextMenu { PlacementTarget = _capsuleWindow, Placement = PlacementMode.MousePoint };
        menu.Items.Add(CreateMenuItem("打开待办面板", ShowPanel));
        menu.Items.Add(CreateMenuItem("快速记录", ShowQuickAdd));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("设置…", OpenSettings));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("退出", RequestExit));
        menu.IsOpen = true;
    }

    private static MenuItem CreateMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    // ------------------------------------------------------------------ system events & exit

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatch(() =>
    {
        if (_disposed) return;
        var settings = _store.Settings;
        if (!string.IsNullOrWhiteSpace(settings.CapsuleScreen) &&
            !System.Windows.Forms.Screen.AllScreens.Any(s => string.Equals(s.DeviceName, settings.CapsuleScreen, StringComparison.OrdinalIgnoreCase)))
        {
            _store.UpdateSettings(s => s.CapsuleScreen = null);
        }
        DockCapsuleWithRetry();
        if (_panelOpen) { UpdatePanelMaxHeight(); QueuePanelAlign(reanchor: true); }
        if (_peekVisible) AlignPeek();
        if (_reminderWindow.IsVisible) AlignReminder();
    });

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Dispatch(() =>
        {
            if (_disposed) return;
            _reminderCenter.CheckNow();
            RefreshTimeSensitiveViews();
            DockCapsuleWithRetry();
            if (_panelOpen)
            {
                UpdatePanelMaxHeight();
                QueuePanelAlign(reanchor: true);
            }
            if (_peekVisible) AlignPeek();
        });
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        Dispatch(() =>
        {
            if (_disposed) return;
            if (_theme.RefreshIfSystem())
            {
                _panelVm.Refresh();
                _peekVm.Refresh();
            }
        });
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        if (_disposed) return;
        try
        {
            _dataStore.Save(_store.Data, _clock());
        }
        catch (Exception ex)
        {
            LogError("系统注销前保存失败", ex);
        }
    }

    public void RequestExit()
    {
        if (_disposed) return;
        Dispose();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _saveTimer.Stop();
        _tickTimer.Stop();
        _fullscreenTimer.Stop();
        StopPeekTimers();

        try
        {
            _dataStore.Save(_store.Data, _clock());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LogError("退出前保存失败", ex);
            // The process is about to end; surface the failure without blocking on a broken UI.
            try
            {
                MessageBox.Show("退出前保存数据失败：\n" + ex.Message, "纸边待办", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch
            {
                // Ignore.
            }
        }

        _store.SaveRequested -= OnStoreSaveRequested;
        _store.SettingsChanged -= OnStoreSettingsChanged;
        _store.Changed -= OnStoreChanged;
        _reminderCenter.Changed -= OnRemindersChanged;
        _reminderCenter.AlertRequested -= OnReminderAlert;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;

        _hotkey?.Dispose();
        _hotkey = null;

        try { _settingsWindow?.Close(); } catch { }
        _settingsWindow = null;

        try { _panelWindow.Close(); } catch { }
        try { _peekWindow.Close(); } catch { }
        try { _quickAddWindow.Close(); } catch { }
        try { _reminderWindow.Close(); } catch { }
        try { _capsuleWindow.Close(); } catch { }
        try { _tray.Dispose(); } catch { }
    }
}
