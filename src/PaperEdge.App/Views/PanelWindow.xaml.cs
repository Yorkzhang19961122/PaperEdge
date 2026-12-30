using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PaperEdge.App.Infrastructure;
using PaperEdge.App.ViewModels;
using PaperEdge.Core;

namespace PaperEdge.App.Views;

public partial class PanelWindow : Window
{
    private const string DragFormat = "PaperEdge.TaskId";

    private readonly TranslateTransform _slide;
    private PanelViewModel? _vm;
    private int _animationGeneration;
    private string? _dragTaskId;
    private Point _dragStartPoint;
    private bool _isDraggingTask;

    public PanelWindow()
    {
        InitializeComponent();
        _slide = new TranslateTransform();
        Card.RenderTransform = _slide;
        DataContextChanged += (_, e) => Attach(e.NewValue as PanelViewModel);
        ProjectChipsItems.SizeChanged += (_, e) =>
        {
            if (_vm is not null && e.NewSize.Width > 0) _vm.UpdateProjectChipLayoutWidth(e.NewSize.Width);
        };
        SourceInitialized += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: false);
        Loaded += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: false);
        Deactivated += (_, _) =>
        {
            if (!_isDraggingTask && _vm?.CanAutoCollapse == true) AutoCloseRequested?.Invoke();
        };
    }

    public event Action? CloseRequested;
    public event Action? AutoCloseRequested;
    public event Action? SettingsRequested;

    public bool IsDraggingTask => _isDraggingTask;

    private void Attach(PanelViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.SearchFocusRequested -= FocusSearch;
            _vm.EditorFocusRequested -= FocusEditorTitle;
            _vm.QuickAddFocusRequested -= FocusQuickAdd;
            _vm.CompletionConfirmFocusRequested -= FocusCompletionConfirmCancel;
        }

        _vm = vm;
        if (_vm is not null)
        {
            _vm.SearchFocusRequested += FocusSearch;
            _vm.EditorFocusRequested += FocusEditorTitle;
            _vm.QuickAddFocusRequested += FocusQuickAdd;
            _vm.CompletionConfirmFocusRequested += FocusCompletionConfirmCancel;
            if (ProjectChipsItems.ActualWidth > 0) _vm.UpdateProjectChipLayoutWidth(ProjectChipsItems.ActualWidth);
        }
    }

    // ------------------------------------------------------------------ focus and animation

    public void FocusQuickAdd() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        if (!QuickAddBox.IsVisible) return;
        QuickAddBox.Focus();
        Keyboard.Focus(QuickAddBox);
        QuickAddBox.CaretIndex = QuickAddBox.Text.Length;
    }));

    private void FocusSearch() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }));

    private void FocusEditorTitle() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        EditorTitleBox.Focus();
        Keyboard.Focus(EditorTitleBox);
        EditorTitleBox.SelectAll();
    }));

    public void CancelAnimations()
    {
        _animationGeneration++;
        Card.BeginAnimation(OpacityProperty, null);
        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        Card.Opacity = 1;
        _slide.X = 0;
    }

    public void PlayOpenAnimation(bool fromRight)
    {
        _animationGeneration++;
        Card.BeginAnimation(OpacityProperty, null);
        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        var offset = fromRight ? 28.0 : -28.0;
        _slide.X = offset;
        Card.Opacity = 0;

        var duration = TimeSpan.FromMilliseconds(180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offset, 0, duration) { EasingFunction = ease });
    }

    public void PlayCloseAnimation(bool toRight, Action onCompleted)
    {
        var generation = ++_animationGeneration;
        var duration = TimeSpan.FromMilliseconds(125);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var targetX = _slide.X + (toRight ? 22.0 : -22.0);

        var slide = new DoubleAnimation(_slide.X, targetX, duration) { EasingFunction = ease };
        slide.Completed += (_, _) =>
        {
            if (generation == _animationGeneration) onCompleted();
        };
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(Card.Opacity, 0, duration) { EasingFunction = ease });
        _slide.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    // ------------------------------------------------------------------ keyboard

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;

        if (e.Key == Key.Escape)
        {
            if (_vm.IsCompletionConfirmOpen)
            {
                _vm.CancelParentCompletion();
                e.Handled = true;
                return;
            }
            if (QuickAddTimeBox.IsDropDownOpen)
            {
                QuickAddTimeBox.IsDropDownOpen = false;
                e.Handled = true;
                return;
            }
            if (TimeBox.IsDropDownOpen)
            {
                TimeBox.IsDropDownOpen = false;
                e.Handled = true;
                return;
            }
            if (_vm.IsEditorOpen) _vm.CancelEditor();
            else if (_vm.IsSearchOpen) _vm.CloseSearch();
            else if (_vm.IsQuickAddPickerOpen) _vm.CloseQuickAddPicker();
            else CloseRequested?.Invoke();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!_vm.IsEditorOpen && !_vm.IsCompletionConfirmOpen)
            {
                _vm.OpenSearch();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && !_vm.IsEditorOpen && !_vm.IsCompletionConfirmOpen)
        {
            if (Keyboard.FocusedElement is not TextBoxBase)
            {
                _vm.UndoLast();
                e.Handled = true;
            }
        }
    }

    private void QuickAddBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _vm is null) return;
        SubmitQuickAdd();
        e.Handled = true;
    }

    private void SubmitQuickAdd()
    {
        if (_vm is null) return;
        var text = QuickAddBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            FocusQuickAddNow();
            return;
        }

        if (_vm.AddQuickTask(text))
        {
            QuickAddBox.Clear();
            FocusQuickAddNow();
        }
    }

    private void FocusQuickAddNow()
    {
        if (!QuickAddBox.IsVisible) return;
        QuickAddBox.Focus();
        Keyboard.Focus(QuickAddBox);
        QuickAddBox.CaretIndex = QuickAddBox.Text.Length;
    }

    // ------------------------------------------------------------------ quick-add pickers

    private void QuickAddProject_Click(object sender, RoutedEventArgs e) => _vm?.ToggleQuickAddPicker(QuickAddPickerMode.Project);

    private void QuickAddPriority_Click(object sender, RoutedEventArgs e) => _vm?.ToggleQuickAddPicker(QuickAddPickerMode.Priority);

    private void QuickAddDue_Click(object sender, RoutedEventArgs e) => _vm?.ToggleQuickAddPicker(QuickAddPickerMode.Due);

    private void QuickAddSubmit_Click(object sender, RoutedEventArgs e) => SubmitQuickAdd();

    private void CloseQuickAddPicker_Click(object sender, RoutedEventArgs e) => _vm?.CloseQuickAddPicker();

    private void QuickAddDone_Click(object sender, RoutedEventArgs e) => _vm?.CloseQuickAddPicker();

    private void QuickAddNewProject_Click(object sender, RoutedEventArgs e) => _vm?.CreateQuickAddProject();

    private void QuickAddNewProjectBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _vm?.CreateQuickAddProject();
        e.Handled = true;
    }

    private void QuickAddDateQuick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string which }) _vm?.SetQuickAddDateQuick(which);
    }

    private void QuickAddPrevMonth_Click(object sender, RoutedEventArgs e) => _vm?.QuickAddPreviousMonth();

    private void QuickAddNextMonth_Click(object sender, RoutedEventArgs e) => _vm?.QuickAddNextMonth();

    private void QuickAddCalendarDay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CalendarDayVm day }) _vm?.PickQuickAddDate(day.Date);
    }

    private void NewSubtaskBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _vm?.Editor?.AddSubtaskCommand.Execute(null);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ header / tabs / search

    private void Search_Click(object sender, RoutedEventArgs e) => _vm?.OpenSearch();

    private void Pin_Click(object sender, RoutedEventArgs e) => _vm?.TogglePin();

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void TodoTab_Click(object sender, RoutedEventArgs e) => _vm?.ShowTodoTab();

    private void CompletedTab_Click(object sender, RoutedEventArgs e) => _vm?.ShowCompletedTab();

    private void CloseSearch_Click(object sender, RoutedEventArgs e) => _vm?.CloseSearch();

    private void ProjectChip_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { DataContext: ProjectChipVm chip }) return;
        if (chip.IsOverflow) _vm.ToggleProjectChipsExpanded();
        else _vm.SelectProject(chip.Id);
    }

    private void GroupHeader_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is FrameworkElement { DataContext: TaskGroupVm group }) _vm.ToggleGroup(group.Group);
    }

    private void SortMode_Click(object sender, RoutedEventArgs e) => _vm?.ToggleSortMode();

    private void ClearCompleted_Click(object sender, RoutedEventArgs e) => _vm?.ClearCompleted();

    private void UndoNotice_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || !_vm.IsUndoNoticeActionVisible) return;
        _vm.UndoLast();
    }

    // ------------------------------------------------------------------ task actions

    private static TaskItemVm? TaskOf(object sender) => (sender as FrameworkElement)?.DataContext as TaskItemVm;

    private void TaskTitle_Click(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not null && TaskOf(sender) is { } task)
        {
            _vm.OpenEditor(task.Id);
            e.Handled = true;
        }
    }

    private void SubtaskExpander_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not null && TaskOf(sender) is { } task) _vm.ToggleSubtaskExpansion(task.Id);
    }

    private void Star_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not null && TaskOf(sender) is { } task) _vm.ToggleStar(task.Id);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not null && TaskOf(sender) is { } task) _vm.OpenEditor(task.Id);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not null && TaskOf(sender) is { } task) _vm.DeleteTask(task.Id);
    }

    // ------------------------------------------------------------------ completion confirmation / editor buttons

    private void FocusCompletionConfirmCancel() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        if (_vm is null || !_vm.IsCompletionConfirmOpen) return;
        CompletionConfirmCancelButton.Focus();
        Keyboard.Focus(CompletionConfirmCancelButton);
    }));

    private void ConfirmParentCompletion_Click(object sender, RoutedEventArgs e) => _vm?.ConfirmParentCompletion();

    private void CancelParentCompletion_Click(object sender, RoutedEventArgs e) => _vm?.CancelParentCompletion();

    private void CancelEditor_Click(object sender, RoutedEventArgs e) => _vm?.CancelEditor();

    private void SaveEditor_Click(object sender, RoutedEventArgs e) => _vm?.SaveEditor();

    // ------------------------------------------------------------------ manual drag reorder

    private void DragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || _vm.Store.Settings.SortMode != SortMode.Manual) return;
        if (sender is not FrameworkElement { DataContext: TaskItemVm { CanDrag: true } task } element) return;
        _dragTaskId = task.Id;
        _dragStartPoint = e.GetPosition(this);
        element.CaptureMouse();
        e.Handled = true;
    }

    private void DragHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTaskId is null || e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement element) return;
        var position = e.GetPosition(this);
        if (Math.Abs(position.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var id = _dragTaskId;
        _dragTaskId = null;
        if (element.IsMouseCaptured) element.ReleaseMouseCapture();
        _isDraggingTask = true;
        try
        {
            DragDrop.DoDragDrop(element, new DataObject(DragFormat, id), DragDropEffects.Move);
        }
        finally
        {
            _isDraggingTask = false;
        }
        e.Handled = true;
    }

    private void DragHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragTaskId = null;
        if (sender is FrameworkElement element && element.IsMouseCaptured) element.ReleaseMouseCapture();
    }

    private void DragHandle_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingTask) _dragTaskId = null;
    }

    private void TaskRow_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void TaskRow_Drop(object sender, DragEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { DataContext: TaskItemVm target } row) return;
        if (e.Data.GetData(DragFormat) is not string movedId) return;
        var position = e.GetPosition(row);
        var insertAfter = position.Y > row.ActualHeight / 2;
        _vm.MoveTask(movedId, target.Id, insertAfter);
        e.Handled = true;
    }
}
