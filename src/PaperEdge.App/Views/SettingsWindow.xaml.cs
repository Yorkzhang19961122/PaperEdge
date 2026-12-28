using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PaperEdge.App.ViewModels;

namespace PaperEdge.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;
    private readonly Func<int, int, (bool Ok, string? Error)> _trySetHotkey;
    private bool _capturing;

    public SettingsWindow(SettingsViewModel viewModel, Func<int, int, (bool Ok, string? Error)> trySetHotkey)
    {
        InitializeComponent();
        _vm = viewModel;
        _trySetHotkey = trySetHotkey;
        DataContext = viewModel;
        Closed += (_, _) => _vm.Dispose();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void HotkeyButton_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _capturing = true;
        HotkeyButtonText.Text = "请按快捷键…（Esc 取消）";
        _vm.NotifyHotkeyChanged(null);
        e.Handled = true;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_capturing) StopCapture();
    }

    private void StopCapture()
    {
        _capturing = false;
        HotkeyButtonText.Text = "修改快捷键";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturing)
        {
            e.Handled = true;
            if (e.Key == Key.Escape)
            {
                StopCapture();
                return;
            }

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.None or Key.ImeProcessed or Key.DeadCharProcessed or
                Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
                Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System)
            {
                return;
            }

            var virtualKey = KeyInterop.VirtualKeyFromKey(key);
            if (virtualKey == 0) return;

            var modifiers = Keyboard.Modifiers;
            var mods = 0;
            if ((modifiers & ModifierKeys.Control) != 0) mods |= 2;
            if ((modifiers & ModifierKeys.Alt) != 0) mods |= 1;
            if ((modifiers & ModifierKeys.Shift) != 0) mods |= 4;
            if ((modifiers & ModifierKeys.Windows) != 0) mods |= 8;

            var (ok, error) = _trySetHotkey(mods, virtualKey);
            _vm.NotifyHotkeyChanged(ok ? null : error ?? "快捷键注册失败，请换一个组合。");
            StopCapture();
            return;
        }

        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void ProjectName_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: ProjectRowVm row } box) return;
        if (string.Equals(box.Text.Trim(), row.Name, StringComparison.Ordinal)) return;
        if (!_vm.RenameProject(row, box.Text))
        {
            box.Text = row.Name;
        }
    }

    private void NewProjectBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _vm.AddProjectCommand.Execute(null);
        e.Handled = true;
    }
}
