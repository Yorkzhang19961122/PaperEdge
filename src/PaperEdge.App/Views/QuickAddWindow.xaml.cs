using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PaperEdge.App.Infrastructure;

namespace PaperEdge.App.Views;

public partial class QuickAddWindow : Window
{
    public QuickAddWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: false);
        Loaded += (_, _) =>
        {
            WindowLayout.ApplyToolWindow(this, noActivate: false);
            FocusInput();
        };
    }

    /// <summary>Returns true when a task was added and the window can close.</summary>
    public Func<string, bool>? SubmitHandler { get; set; }

    /// <summary>Test hook: keeps the off-screen UI smoke renderer from auto-dismissing the window.</summary>
    public bool SuppressAutoDismiss { get; set; }

    public event Action? Dismissed;

    public void FocusInput() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        QuickInputBox.Focus();
        Keyboard.Focus(QuickInputBox);
        QuickInputBox.CaretIndex = QuickInputBox.Text.Length;
    }));

    public void ResetInput()
    {
        QuickInputBox.Clear();
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void QuickInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Dismiss();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter) return;

        var text = QuickInputBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowError("请输入待办内容。");
            e.Handled = true;
            return;
        }

        if (SubmitHandler?.Invoke(text) == true)
        {
            Dismiss();
        }
        else
        {
            ShowError("至少填写待办标题；#项目、!p1、@明天 这类标记不能单独保存。");
        }
        e.Handled = true;
    }

    private void QuickInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ErrorText.Visibility == Visibility.Visible) ErrorText.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (IsVisible && !SuppressAutoDismiss) Dismiss();
    }

    private void Dismiss()
    {
        if (!IsVisible) return;
        ResetInput();
        Hide();
        Dismissed?.Invoke();
    }
}
