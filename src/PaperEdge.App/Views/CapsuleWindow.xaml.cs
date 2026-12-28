using System;
using System.Windows;
using System.Windows.Input;
using PaperEdge.App.Infrastructure;
using PaperEdge.Core;

namespace PaperEdge.App.Views;

public partial class CapsuleWindow : Window
{
    private bool _pressed;
    private bool _dragging;
    private NativeMethods.POINT _pressCursor;
    private PixelRect _pressWindowRect;
    private DockSide _dockSide = DockSide.Right;

    public static readonly DependencyProperty IsPanelOpenProperty = DependencyProperty.Register(
        nameof(IsPanelOpen),
        typeof(bool),
        typeof(CapsuleWindow),
        new PropertyMetadata(false, (dependencyObject, _) => ((CapsuleWindow)dependencyObject).UpdateArrowTransform()));

    public CapsuleWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: true);
        Loaded += (_, _) => WindowLayout.ApplyToolWindow(this, noActivate: true);
    }

    /// <summary>True while the panel is open; swaps the count for the "收起" label.</summary>
    public bool IsPanelOpen
    {
        get => (bool)GetValue(IsPanelOpenProperty);
        set => SetValue(IsPanelOpenProperty, value);
    }

    public void SetPanelOpen(bool open) => IsPanelOpen = open;

    /// <summary>
    /// Keeps the capsule flush to the screen edge: the two corners touching the edge are square
    /// while the two corners facing the desktop are rounded. The small arrow mirrors as well.
    /// </summary>
    public void SetDockSide(DockSide side)
    {
        _dockSide = side;
        var right = side == DockSide.Right;
        Card.CornerRadius = right ? new CornerRadius(13, 0, 0, 13) : new CornerRadius(0, 13, 13, 0);
        UpdateArrowTransform();
    }

    /// <summary>
    /// Closed: arrow points toward the screen edge (outward). Open: it points toward the panel
    /// (inward), pairing with the "收起" text.
    /// </summary>
    private void UpdateArrowTransform()
    {
        var right = _dockSide == DockSide.Right;
        ArrowScale.ScaleX = (right ^ IsPanelOpen) ? 1 : -1;
    }

    public event Action? CapsuleClicked;
    public event Action? DragStarted;
    public event Action? DragEnded;
    public event Action? PointerEntered;
    public event Action? PointerExited;
    public event Action? ContextRequested;

    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = true;
        _dragging = false;
        NativeMethods.GetCursorPos(out _pressCursor);
        _pressWindowRect = WindowLayout.GetWindowRect(this);
        Card.CaptureMouse();
        e.Handled = true;
    }

    private void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressed || e.LeftButton != MouseButtonState.Pressed || !Card.IsMouseCaptured) return;

        NativeMethods.GetCursorPos(out var cursor);
        var dx = cursor.X - _pressCursor.X;
        var dy = cursor.Y - _pressCursor.Y;
        if (!_dragging && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
        {
            _dragging = true;
            DragStarted?.Invoke();
        }

        if (_dragging)
        {
            WindowLayout.MoveWindow(this, _pressWindowRect.Left + dx, _pressWindowRect.Top + dy);
        }
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        if (Card.IsMouseCaptured) Card.ReleaseMouseCapture();

        if (_dragging)
        {
            _dragging = false;
            DragEnded?.Invoke();
        }
        else
        {
            CapsuleClicked?.Invoke();
        }
        e.Handled = true;
    }

    private void Card_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        if (_dragging)
        {
            _dragging = false;
            DragEnded?.Invoke();
        }
    }

    private void Card_MouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke();

    private void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_pressed) PointerExited?.Invoke();
    }

    private void Card_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        ContextRequested?.Invoke();
        e.Handled = true;
    }
}
