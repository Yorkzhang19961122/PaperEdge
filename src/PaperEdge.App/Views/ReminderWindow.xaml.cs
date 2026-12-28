using System.Windows;
using PaperEdge.App.Infrastructure;
using PaperEdge.App.Services;

namespace PaperEdge.App.Views;

public partial class ReminderWindow : Window
{
    public ReminderWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: false);
        Loaded += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: false);
    }

    private ReminderCenter? Center => DataContext as ReminderCenter;

    private static ReminderItemVm? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ReminderItemVm;

    private void DismissAll_Click(object sender, RoutedEventArgs e) => Center?.DismissAll();

    private void Complete_Click(object sender, RoutedEventArgs e)
    {
        if (Center is not null && ItemOf(sender) is { } item) Center.Complete(item.TaskId);
    }

    private void Snooze10_Click(object sender, RoutedEventArgs e)
    {
        if (Center is not null && ItemOf(sender) is { } item) Center.Snooze(item.TaskId, 10);
    }

    private void Snooze60_Click(object sender, RoutedEventArgs e)
    {
        if (Center is not null && ItemOf(sender) is { } item) Center.Snooze(item.TaskId, 60);
    }
}
