using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using PaperEdge.App.Infrastructure;
using PaperEdge.App.Services;
using PaperEdge.App.ViewModels;
using PaperEdge.App.Views;
using PaperEdge.Core;

namespace PaperEdge.App;

/// <summary>
/// Developer integration smoke: `PaperEdge.exe --controller-smoke &lt;output-dir&gt;` builds the
/// real MainController (real tray, hotkey, windows, timers) against a fresh data directory,
/// then drives the capsule click / hover preview / drag docking / panel open-close paths
/// with the same private handlers the mouse events call. It works behind a locked session
/// because it injects no global input; it uses reflection only to reach those handlers.
/// </summary>
internal static class ControllerSmokeRunner
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly StringBuilder Report = new();
    private static string _outputDir = "";
    private static int _failures;
    private static int _testCursorX;
    private static int _testCursorY;

    public static int Run(string outputDir)
    {
        _outputDir = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(_outputDir);
        Report.Clear();
        _failures = 0;

        var dataDir = Path.Combine(_outputDir, "data");
        try
        {
            if (Directory.Exists(dataDir)) Directory.Delete(dataDir, recursive: true);
            Directory.CreateDirectory(dataDir);
        }
        catch (Exception ex)
        {
            Report.AppendLine("EXCEPTION cleaning data dir: " + ex);
            return 1;
        }

        MainController? controller = null;
        try
        {
            Section("Startup");
            // The automation host runs on a locked/VDI desktop whose foreground window looks like a
            // full-screen app; disable full-screen avoidance for this controller test so the capsule
            // is not hidden by that host overlay. The seeded file also skips the one-time first-run dialog.
            var bootstrap = new AppData
            {
                Settings = new AppSettings { HideOnFullscreen = false, ReminderSound = false },
            };
            File.WriteAllText(Path.Combine(dataDir, "data.json"), JsonConfig.Serialize(bootstrap));

            var args = new[] { "--seed-demo", "--open-panel" };
            controller = new MainController(dataDir, args);
            // Drive hover/drag logic with a virtual cursor: the locked CI desktop cannot move the real pointer.
            typeof(MainController).GetField("_cursorProvider", Flags)!.SetValue(
                controller,
                (Func<NativeMethods.POINT>)(() => new NativeMethods.POINT { X = _testCursorX, Y = _testCursorY }));
            controller.Start(args);
            PumpFor(1000);

            var panelWindow = Field<PanelWindow>(controller, "_panelWindow");
            var peekWindow = Field<PeekWindow>(controller, "_peekWindow");
            var capsuleWindow = Field<CapsuleWindow>(controller, "_capsuleWindow");
            var store = Field<TodoStore>(controller, "_store");
            var panelVm = Field<PanelViewModel>(controller, "_panelVm");
            var hotkey = Field<HotkeyService>(controller, "_hotkey");

            Check("seed creates 13 tasks", store.Tasks.Count == 13, $"count={store.Tasks.Count}");
            Check("initial panel is open and visible", Field<bool>(controller, "_panelOpen") && panelWindow.IsVisible);
            Check("capsule is visible", capsuleWindow.IsVisible);
            Check("capsule shows 收起 while the panel is open",
                capsuleWindow.IsPanelOpen && capsuleWindow.CollapseText.Visibility == Visibility.Visible && capsuleWindow.CountText.Visibility != Visibility.Visible);
            var capsuleRect = WindowLayout.GetWindowRect(capsuleWindow);
            Check("capsule is a compact edge tab", capsuleRect.Width <= 76 && capsuleRect.Height <= 32, $"rect={capsuleRect.Width}x{capsuleRect.Height}");
            Check("hotkey service registered the default shortcut", hotkey.IsRegistered);
            Check("data file exists after startup", File.Exists(Path.Combine(dataDir, "data.json")));
            Check("no startup error log", !File.Exists(Path.Combine(dataDir, "logs", "error.log")));

            Section("Capsule click toggles the panel");
            Invoke(controller, "OnCapsuleClicked");
            var closedAfterFirstClick = WaitUntil(() => !Field<bool>(controller, "_panelOpen") && !panelWindow.IsVisible);
            Check("first click closes the panel", closedAfterFirstClick);
            Check("capsule returns to count text after the panel closes",
                !capsuleWindow.IsPanelOpen && capsuleWindow.CollapseText.Visibility != Visibility.Visible && capsuleWindow.CountText.Visibility == Visibility.Visible);
            Invoke(controller, "OnCapsuleClicked");
            var openedAfterSecondClick = WaitUntil(() => Field<bool>(controller, "_panelOpen") && panelWindow.IsVisible);
            Check("second click opens the panel", openedAfterSecondClick);
            PumpFor(400);
            Check("panel stays open after the activation grace period", Field<bool>(controller, "_panelOpen") && panelWindow.IsVisible);
            Invoke(controller, "OnCapsuleClicked");
            Check("third click closes it again", WaitUntil(() => !Field<bool>(controller, "_panelOpen") && !panelWindow.IsVisible));

            Section("Capsule click after an auto-close");
            // Simulate the race where clicking the capsule auto-closes the panel just before the
            // capsule's click handler runs; that same click must not immediately reopen it.
            typeof(MainController).GetField("_panelAutoClosedAtTick", Flags)!.SetValue(controller, Environment.TickCount64);
            Invoke(controller, "OnCapsuleClicked");
            PumpFor(120);
            Check("click coinciding with an auto-close does not reopen the panel", !Field<bool>(controller, "_panelOpen") && !panelWindow.IsVisible);
            PumpFor(500);
            Invoke(controller, "OnCapsuleClicked");
            Check("next capsule click opens the panel normally", WaitUntil(() => Field<bool>(controller, "_panelOpen") && panelWindow.IsVisible));
            Invoke(controller, "OnCapsuleClicked");
            Check("panel closes again after the auto-close guard test", WaitUntil(() => !Field<bool>(controller, "_panelOpen") && !panelWindow.IsVisible));

            Section("Hover preview timers");
            var cursor = CenterOfCapsuleCard(capsuleWindow);
            SetTestCursor(cursor.X, cursor.Y);
            PumpFor(60);
            Invoke(controller, "OnCapsulePointerEnter");
            Check("hover timer shows the preview", WaitUntil(() => Field<bool>(controller, "_peekVisible") && peekWindow.IsVisible));
            SetTestCursor(300, 300);
            PumpFor(60);
            Invoke(controller, "OnCapsulePointerExit");
            Check("leave timer hides the preview", WaitUntil(() => !Field<bool>(controller, "_peekVisible") && !peekWindow.IsVisible));

            Section("Preview to panel handoff");
            SetTestCursor(cursor.X, cursor.Y);
            PumpFor(60);
            Invoke(controller, "OnCapsulePointerEnter");
            Check("preview reappears before click", WaitUntil(() => Field<bool>(controller, "_peekVisible") && peekWindow.IsVisible));
            Invoke(controller, "OnCapsuleClicked");
            Check("clicking the capsule from preview opens the panel", WaitUntil(() => Field<bool>(controller, "_panelOpen") && panelWindow.IsVisible));
            Check("opening the panel hides the preview", !Field<bool>(controller, "_peekVisible") && !peekWindow.IsVisible);
            Invoke(controller, "OnCapsuleClicked");
            Check("panel closes before drag test", WaitUntil(() => !Field<bool>(controller, "_panelOpen") && !panelWindow.IsVisible));

            Section("Capsule drag docking");
            Invoke(controller, "OnCapsuleDragStarted");
            SetTestCursor(80, 600);
            WindowLayout.MoveWindow(capsuleWindow, 60, 540);
            PumpFor(60);
            Invoke(controller, "OnCapsuleDragEnded");
            var snappedLeft = WaitUntil(() => store.Settings.CapsuleSide == DockSide.Left);
            Check("drag to the left half snaps to the left edge", snappedLeft, store.Settings.CapsuleSide.ToString());
            var leftMonitor = WindowLayout.GetMonitorForDevice(store.Settings.CapsuleScreen);
            var flushLeft = WaitUntil(() => WindowLayout.GetWindowRect(capsuleWindow).Left == leftMonitor.Work.Left, 1500);
            Check("capsule sits flush on the left work-area edge", flushLeft, $"rect={WindowLayout.GetWindowRect(capsuleWindow).Left} work={leftMonitor.Work.Left}");
            var leftDockCorners = capsuleWindow.Card.CornerRadius;
            Check("capsule rounds its inner corners on the left edge",
                leftDockCorners.TopRight > 0 && leftDockCorners.BottomRight > 0 && leftDockCorners.TopLeft == 0 && leftDockCorners.BottomLeft == 0,
                leftDockCorners.ToString());

            Invoke(controller, "OnCapsuleDragStarted");
            SetTestCursor(1860, 650);
            WindowLayout.MoveWindow(capsuleWindow, 1750, 600);
            PumpFor(60);
            Invoke(controller, "OnCapsuleDragEnded");
            var snappedRight = WaitUntil(() => store.Settings.CapsuleSide == DockSide.Right);
            Check("drag to the right half snaps back to the right edge", snappedRight, store.Settings.CapsuleSide.ToString());
            var rightMonitor = WindowLayout.GetMonitorForDevice(store.Settings.CapsuleScreen);
            var flushRight = WaitUntil(() => WindowLayout.GetWindowRect(capsuleWindow).Right == rightMonitor.Work.Right, 1500);
            Check("capsule sits flush on the right work-area edge", flushRight, $"rect={WindowLayout.GetWindowRect(capsuleWindow).Right} work={rightMonitor.Work.Right}");
            var rightDockCorners = capsuleWindow.Card.CornerRadius;
            Check("capsule rounds its inner corners on the right edge",
                rightDockCorners.TopLeft > 0 && rightDockCorners.BottomLeft > 0 && rightDockCorners.TopRight == 0 && rightDockCorners.BottomRight == 0,
                rightDockCorners.ToString());

            Section("Capsule still clickable after drag");
            Invoke(controller, "OnCapsuleClicked");
            Check("panel opens after dragging the capsule", WaitUntil(() => Field<bool>(controller, "_panelOpen") && panelWindow.IsVisible));
            Check("panel view model still shows the seeded tasks", panelVm.Groups.Sum(g => g.Count) == 10, $"open={panelVm.Groups.Sum(g => g.Count)}");

            Section("Panel top stays fixed while content height changes");
            // Move the capsule near the top so there is enough room below for the tall due picker.
            // The checks below then prove that height changes alone never move the panel's top edge.
            Invoke(controller, "OnCapsuleDragStarted");
            SetTestCursor(1860, 150);
            WindowLayout.MoveWindow(capsuleWindow, 1750, 90);
            PumpFor(60);
            Invoke(controller, "OnCapsuleDragEnded");
            WaitUntil(() => store.Settings.CapsuleAnchorRatio < 0.3);
            PumpFor(450);
            Invoke(controller, "OnCapsuleClicked");
            var reopenedForTopTest = WaitUntil(() => Field<bool>(controller, "_panelOpen") && panelWindow.IsVisible);
            Check("panel reopens near the top for the top-anchor test", reopenedForTopTest);
            PumpFor(450);

            // Keep one open task so the panel is short and opening the pickers really changes its height.
            var keepTaskId = store.Tasks.First(t => !t.IsCompleted).Id;
            foreach (var task in store.Tasks.Where(t => !t.IsCompleted && t.Id != keepTaskId).ToList())
            {
                store.SetCompleted(task.Id, true);
            }
            PumpFor(800);

            var baseRect = WindowLayout.GetWindowRect(panelWindow);
            panelVm.ToggleQuickAddPicker(QuickAddPickerMode.Priority);
            PumpFor(350);
            var priorityRect = WindowLayout.GetWindowRect(panelWindow);
            panelVm.CloseQuickAddPicker(focusInput: false);
            PumpFor(350);
            panelVm.ToggleQuickAddPicker(QuickAddPickerMode.Due);
            PumpFor(350);
            var dueRect = WindowLayout.GetWindowRect(panelWindow);
            panelVm.SetQuickAddDateQuick("tomorrow");
            PumpFor(250);
            var dateRect = WindowLayout.GetWindowRect(panelWindow);
            Check("priority picker grows the panel without moving its top",
                priorityRect.Height > baseRect.Height && priorityRect.Top == baseRect.Top,
                $"height {baseRect.Height}->{priorityRect.Height}, top {baseRect.Top}->{priorityRect.Top}");
            Check("due calendar grows the panel without moving its top",
                dueRect.Height > baseRect.Height && dueRect.Top == baseRect.Top,
                $"height {baseRect.Height}->{dueRect.Height}, top {baseRect.Top}->{dueRect.Top}");
            Check("selecting a date keeps the panel top fixed", dateRect.Top == baseRect.Top, $"top {baseRect.Top}->{dateRect.Top}");
            panelVm.CloseQuickAddPicker(focusInput: false);
            PumpFor(350);
            var closedRect = WindowLayout.GetWindowRect(panelWindow);
            Check("closing the picker keeps the panel top fixed", closedRect.Top == baseRect.Top, $"top {baseRect.Top}->{closedRect.Top}");

            Section("Save & dispose");
            controller.Dispose();
            PumpFor(350);
            Check("dispose closed the panel window", !panelWindow.IsVisible);
            Check("dispose closed the preview window", !peekWindow.IsVisible);
            Check("dispose closed the capsule window", !capsuleWindow.IsVisible);
            Check("data file is valid after dispose", File.Exists(Path.Combine(dataDir, "data.json")) && ReadTaskCount(dataDir) == 13, $"tasks={ReadTaskCount(dataDir)}");
            Check("no error log after controller smoke", !File.Exists(Path.Combine(dataDir, "logs", "error.log")));
            controller = null;
        }
        catch (Exception ex)
        {
            _failures++;
            Report.AppendLine("EXCEPTION " + ex);
        }
        finally
        {
            try { controller?.Dispose(); } catch { /* best effort */ }
            Report.AppendLine();
            Report.AppendLine(_failures == 0 ? "CONTROLLER SMOKE: ALL CHECKS PASSED" : $"CONTROLLER SMOKE FAILURES={_failures}");
            File.WriteAllText(Path.Combine(_outputDir, "controller-report.txt"), Report.ToString(), new UTF8Encoding(false));
        }

        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ helpers

    private static void Section(string title) => Report.AppendLine().AppendLine("== " + title + " ==");

    /// <summary>Pumps the dispatcher until the condition holds or the timeout expires (animations can be slow on a locked desktop).</summary>
    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 2500)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < timeoutMs)
        {
            PumpFor(40);
        }
        return condition();
    }

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition) Report.AppendLine("PASS  " + name);
        else
        {
            _failures++;
            Report.AppendLine("FAIL  " + name + (string.IsNullOrEmpty(detail) ? "" : " [" + detail + "]"));
        }
    }

    private static T Field<T>(object target, string name)
    {
        var field = target.GetType().GetField(name, Flags) ?? throw new MissingFieldException(target.GetType().Name, name);
        return (T)field.GetValue(target)!;
    }

    private static void Invoke(object target, string name, params object?[] arguments)
    {
        var method = target.GetType().GetMethod(name, Flags) ?? throw new MissingMethodException(target.GetType().Name, name);
        method.Invoke(target, arguments);
    }

    private static NativeMethods.POINT CenterOfCapsuleCard(Window capsule)
    {
        var rect = WindowLayout.GetWindowRect(capsule);
        var handle = new WindowInteropHelper(capsule).Handle;
        var margin = (int)Math.Round(WindowLayout.CapsuleMargin * WindowLayout.GetScale(handle));
        return new NativeMethods.POINT
        {
            X = (rect.Left + margin + rect.Right - margin) / 2,
            Y = (rect.Top + margin + rect.Bottom - margin) / 2,
        };
    }

    private static void SetTestCursor(int x, int y)
    {
        _testCursorX = x;
        _testCursorY = y;
    }

    private static int ReadTaskCount(string dataDir)
    {
        try
        {
            var data = JsonConfig.Deserialize<AppData>(File.ReadAllText(Path.Combine(dataDir, "data.json")));
            return data?.Tasks.Count ?? -1;
        }
        catch
        {
            return -1;
        }
    }

    private static void PumpFor(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
