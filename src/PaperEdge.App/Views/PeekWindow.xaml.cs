using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PaperEdge.App.Infrastructure;
using PaperEdge.App.ViewModels;

namespace PaperEdge.App.Views;

public partial class PeekWindow : Window
{
    public PeekWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: true);
        Loaded += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: true);
    }

    public event Action? OpenRequested;
    public event Action? PointerEntered;
    public event Action? PointerExited;

    private void Card_MouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke();

    private void Card_MouseLeave(object sender, MouseEventArgs e) => PointerExited?.Invoke();

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideInteractive(e.OriginalSource as DependencyObject)) return;
        OpenRequested?.Invoke();
    }

    private static bool IsInsideInteractive(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }
}
