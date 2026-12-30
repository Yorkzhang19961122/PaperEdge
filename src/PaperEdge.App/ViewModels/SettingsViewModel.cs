using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Windows.Media;
using PaperEdge.App.Infrastructure;
using PaperEdge.App.Services;
using PaperEdge.Core;

namespace PaperEdge.App.ViewModels;

public sealed class ProjectRowVm
{
    public ProjectRowVm(string id, string name, string color, Brush colorBrush)
    {
        Id = id;
        Name = name;
        Color = color;
        ColorBrush = colorBrush;
    }

    public string Id { get; }
    public string Name { get; }
    public string Color { get; }
    public Brush ColorBrush { get; }
}

public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly TodoStore _store;
    private readonly Func<bool, (bool Ok, string? Error)> _trySetAutostart;
    private readonly Func<string?> _backupNow;
    private readonly Action _openDataDirectory;
    private string _projectSignature = "";
    private string _newProjectName = "";
    private string _message = "";
    private string _hotkeyMessage = "";
    private bool _disposed;

    public SettingsViewModel(
        TodoStore store,
        string dataDirectory,
        Func<bool, (bool Ok, string? Error)> trySetAutostart,
        Func<string?> backupNow,
        Action openDataDirectory)
    {
        _store = store;
        DataDirectory = dataDirectory;
        _trySetAutostart = trySetAutostart;
        _backupNow = backupNow;
        _openDataDirectory = openDataDirectory;

        ThemeChoices.Add(new ChoiceVm("跟随系统", AppTheme.System, selectedByUser: OnThemeChoiceSelected));
        ThemeChoices.Add(new ChoiceVm("浅色", AppTheme.Light, selectedByUser: OnThemeChoiceSelected));
        ThemeChoices.Add(new ChoiceVm("深色", AppTheme.Dark, selectedByUser: OnThemeChoiceSelected));
        RefreshThemeChoices();

        SelectThemeCommand = new RelayCommand(parameter =>
        {
            if (parameter is ChoiceVm choice) SelectThemeChoice(choice);
        });
        AddProjectCommand = new RelayCommand(AddProject);
        DeleteProjectCommand = new RelayCommand(parameter =>
        {
            if (parameter is not ProjectRowVm row) return;
            if (_store.DeleteProject(row.Id))
            {
                Message = "已删除项目；项目下待办已变为“无项目”，可在待办面板按 Ctrl+Z 撤销。";
            }
        });
        CycleColorCommand = new RelayCommand(parameter =>
        {
            if (parameter is ProjectRowVm row) _store.CycleProjectColor(row.Id);
        });
        OpenDataDirectoryCommand = new RelayCommand(() =>
        {
            try
            {
                _openDataDirectory();
            }
            catch (Exception ex)
            {
                Message = "无法打开数据目录：" + ex.Message;
            }
        });
        BackupNowCommand = new RelayCommand(() =>
        {
            var error = _backupNow();
            Message = error is null ? "已创建备份快照。" : "备份失败：" + error;
        });

        _store.Changed += OnStoreChanged;
        RefreshProjectRows(force: true);
        RaiseSettingProperties();
    }

    public string DataDirectory { get; }
    public string Version => "纸边待办 1.0.18";

    public ObservableCollection<ChoiceVm> ThemeChoices { get; } = new();
    public ObservableCollection<ProjectRowVm> ProjectRows { get; } = new();

    public RelayCommand SelectThemeCommand { get; }
    public RelayCommand AddProjectCommand { get; }
    public RelayCommand DeleteProjectCommand { get; }
    public RelayCommand CycleColorCommand { get; }
    public RelayCommand OpenDataDirectoryCommand { get; }
    public RelayCommand BackupNowCommand { get; }

    // ------------------------------------------------------------------ settings bindings

    public bool AlwaysOnTop
    {
        get => _store.Settings.AlwaysOnTop;
        set
        {
            if (_store.Settings.AlwaysOnTop == value) return;
            _store.UpdateSettings(s => s.AlwaysOnTop = value);
            OnPropertyChanged();
        }
    }

    public bool HideOnFullscreen
    {
        get => _store.Settings.HideOnFullscreen;
        set
        {
            if (_store.Settings.HideOnFullscreen == value) return;
            _store.UpdateSettings(s => s.HideOnFullscreen = value);
            OnPropertyChanged();
        }
    }

    public bool AutoCollapsePanel
    {
        get => _store.Settings.AutoCollapsePanel;
        set
        {
            if (_store.Settings.AutoCollapsePanel == value) return;
            _store.UpdateSettings(s => s.AutoCollapsePanel = value);
            OnPropertyChanged();
        }
    }

    public bool HoverPreview
    {
        get => _store.Settings.HoverPreview;
        set
        {
            if (_store.Settings.HoverPreview == value) return;
            _store.UpdateSettings(s => s.HoverPreview = value);
            OnPropertyChanged();
        }
    }

    public bool StartWithWindows
    {
        get => _store.Settings.StartWithWindows;
        set
        {
            if (_store.Settings.StartWithWindows == value) return;
            var result = _trySetAutostart(value);
            if (!result.Ok)
            {
                Message = result.Error ?? "设置开机自启动失败。";
                OnPropertyChanged();
                return;
            }
            _store.UpdateSettings(s => s.StartWithWindows = value);
            OnPropertyChanged();
        }
    }

    public bool RemindersEnabled
    {
        get => _store.Settings.RemindersEnabled;
        set
        {
            if (_store.Settings.RemindersEnabled == value) return;
            _store.UpdateSettings(s => s.RemindersEnabled = value);
            OnPropertyChanged();
        }
    }

    public bool ReminderSound
    {
        get => _store.Settings.ReminderSound;
        set
        {
            if (_store.Settings.ReminderSound == value) return;
            _store.UpdateSettings(s => s.ReminderSound = value);
            OnPropertyChanged();
        }
    }

    public string HotkeyDisplay => HotkeyFormatter.Format(_store.Settings.QuickAddHotkey.Modifiers, _store.Settings.QuickAddHotkey.VirtualKey);

    public string NewProjectName
    {
        get => _newProjectName;
        set => SetProperty(ref _newProjectName, value ?? "");
    }

    public string Message
    {
        get => _message;
        set
        {
            if (SetProperty(ref _message, value ?? "")) OnPropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => _message.Length > 0;

    public string HotkeyMessage
    {
        get => _hotkeyMessage;
        set
        {
            if (SetProperty(ref _hotkeyMessage, value ?? "")) OnPropertyChanged(nameof(HasHotkeyMessage));
        }
    }

    public bool HasHotkeyMessage => _hotkeyMessage.Length > 0;

    // ------------------------------------------------------------------ methods

    public void NotifyHotkeyChanged(string? error)
    {
        HotkeyMessage = error ?? "";
        OnPropertyChanged(nameof(HotkeyDisplay));
    }

    public bool RenameProject(ProjectRowVm row, string newName)
    {
        try
        {
            var changed = _store.RenameProject(row.Id, newName);
            if (changed) Message = "";
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Message = ex.Message;
            return false;
        }
    }

    private void AddProject()
    {
        var name = NewProjectName.Trim();
        if (name.Length == 0)
        {
            Message = "请输入项目名称。";
            return;
        }
        if (name.Length > TodoStore.MaxProjectNameLength)
        {
            Message = $"项目名称不能超过 {TodoStore.MaxProjectNameLength} 个字符。";
            return;
        }
        if (_store.Projects.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Message = "已存在同名项目。";
            return;
        }

        _store.GetOrCreateProject(name);
        NewProjectName = "";
        Message = $"已添加项目「{name}」。";
    }

    private void OnThemeChoiceSelected(ChoiceVm choice) => SelectThemeChoice(choice);

    private void SelectThemeChoice(ChoiceVm choice)
    {
        if (choice.Value is not AppTheme theme) return;
        _store.UpdateSettings(s => s.Theme = theme);
        RefreshThemeChoices();
    }

    private void RefreshThemeChoices()
    {
        var current = _store.Settings.Theme;
        foreach (var choice in ThemeChoices)
        {
            choice.SetSelectedSilently(choice.Value is AppTheme theme && theme == current);
        }
    }

    private void RefreshProjectRows(bool force)
    {
        var signatureBuilder = new StringBuilder();
        foreach (var project in _store.Projects)
        {
            signatureBuilder.Append(project.Id).Append('\u001f').Append(project.Name).Append('\u001f').Append(project.Color).Append('\u001e');
        }
        var signature = signatureBuilder.ToString();
        if (!force && signature == _projectSignature) return;

        _projectSignature = signature;
        ProjectRows.Clear();
        foreach (var project in _store.Projects)
        {
            ProjectRows.Add(new ProjectRowVm(project.Id, project.Name, project.Color, UiBrushes.FromHex(project.Color)));
        }
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        RefreshThemeChoices();
        RefreshProjectRows(force: false);
        RaiseSettingProperties();
    }

    private void RaiseSettingProperties()
    {
        OnPropertyChanged(nameof(AlwaysOnTop));
        OnPropertyChanged(nameof(HideOnFullscreen));
        OnPropertyChanged(nameof(AutoCollapsePanel));
        OnPropertyChanged(nameof(HoverPreview));
        OnPropertyChanged(nameof(StartWithWindows));
        OnPropertyChanged(nameof(RemindersEnabled));
        OnPropertyChanged(nameof(ReminderSound));
        OnPropertyChanged(nameof(HotkeyDisplay));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _store.Changed -= OnStoreChanged;
    }
}
