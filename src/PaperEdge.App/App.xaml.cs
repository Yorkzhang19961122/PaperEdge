using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PaperEdge.App.Services;

namespace PaperEdge.App;

public partial class App : Application
{
    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private CancellationTokenSource? _listenerCts;
    private MainController? _controller;
    private string _dataDirectory = "";
    private bool _showingFatalError;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Double-clicking any editable text box selects all of its text instead of only one
        // word. Registered at class level so every input (quick-add, search, editor, settings,
        // quick-capture) behaves the same way.
        EventManager.RegisterClassHandler(
            typeof(TextBox),
            UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(OnTextBoxPreviewMouseLeftButtonDown),
            handledEventsToo: true);

        var smokeIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--ui-smoke", StringComparison.OrdinalIgnoreCase));
        if (smokeIndex >= 0)
        {
            var smokeOutput = smokeIndex + 1 < e.Args.Length
                ? e.Args[smokeIndex + 1]
                : Path.Combine(Environment.CurrentDirectory, "ui-smoke-output");
            var exitCode = 2;
            try
            {
                exitCode = UiSmokeRunner.Run(smokeOutput);
            }
            catch (Exception ex)
            {
                try
                {
                    Directory.CreateDirectory(smokeOutput);
                    File.AppendAllText(Path.Combine(smokeOutput, "smoke-report.txt"), "FATAL " + ex + Environment.NewLine);
                }
                catch
                {
                    // Ignore.
                }
            }
            Shutdown(exitCode);
            return;
        }

        var controllerSmokeIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--controller-smoke", StringComparison.OrdinalIgnoreCase));
        if (controllerSmokeIndex >= 0)
        {
            var smokeOutput = controllerSmokeIndex + 1 < e.Args.Length
                ? e.Args[controllerSmokeIndex + 1]
                : Path.Combine(Environment.CurrentDirectory, "controller-smoke-output");
            var exitCode = 2;
            try
            {
                exitCode = ControllerSmokeRunner.Run(smokeOutput);
            }
            catch (Exception ex)
            {
                try
                {
                    Directory.CreateDirectory(smokeOutput);
                    File.AppendAllText(Path.Combine(smokeOutput, "controller-report.txt"), "FATAL " + ex + Environment.NewLine);
                }
                catch
                {
                    // Ignore.
                }
            }
            Shutdown(exitCode);
            return;
        }

        DataPathResolution resolution;
        try
        {
            resolution = DataPathResolver.Resolve(e.Args);
            _dataDirectory = resolution.DataDirectory;
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法准备数据目录：\n" + ex.Message, "纸边待办", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        StartupLog("----- 启动 -----");
        StartupLog("进程：" + Environment.ProcessPath + "  系统：" + Environment.OSVersion.VersionString + "  64位=" + Environment.Is64BitProcess);
        StartupLog("数据目录：" + _dataDirectory);
        if (!string.IsNullOrEmpty(resolution.FallbackNote))
        {
            StartupLog(resolution.FallbackNote);
        }

        var key = InstanceKey(_dataDirectory);
        var mutexName = $@"Local\PaperEdge.Instance.{key}";
        var showEventName = $@"Local\PaperEdge.Show.{key}";

        try
        {
            _mutex = new Mutex(initiallyOwned: true, mutexName, out _ownsMutex);
            if (!_ownsMutex)
            {
                try
                {
                    using var existing = EventWaitHandle.OpenExisting(showEventName);
                    existing.Set();
                }
                catch
                {
                    // The first instance is still starting or already gone; nothing else to do.
                }
                _mutex.Dispose();
                _mutex = null;
                Shutdown();
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);
        }
        catch (Exception ex)
        {
            LogError("初始化单实例", ex);
            MessageBox.Show("纸边待办启动失败：\n" + ex.Message, "纸边待办", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        try
        {
            StartupLog("启动器开始创建主控制器（数据目录：" + _dataDirectory + "）");
            _controller = new MainController(_dataDirectory, e.Args);
            StartupLog("主控制器与胶囊已创建，开始启动流程");
            StartShowListener();
            _controller.Start(e.Args);
            StartupLog("启动流程完成");
        }
        catch (Exception ex)
        {
            StartupLog("启动失败：" + ex);
            LogError("启动", ex);
            MessageBox.Show("纸边待办启动失败：\n" + ex.Message + "\n\n错误日志位于数据目录的 logs 文件夹。", "纸边待办", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void OnTextBoxPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2 || sender is not TextBox textBox || textBox.IsReadOnly || !textBox.IsEnabled) return;
        if (!textBox.IsKeyboardFocusWithin) textBox.Focus();
        textBox.SelectAll();
        e.Handled = true;
    }

    /// <summary>Appends a short startup trace so a launch that shows no UI can still be diagnosed.</summary>
    private void StartupLog(string message)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_dataDirectory)) return;
            var directory = Path.Combine(_dataDirectory, "logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "startup.log");
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
            File.AppendAllText(path, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {message}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch
        {
            // Startup tracing is best effort.
        }
    }

    private void StartShowListener()
    {
        _listenerCts = new CancellationTokenSource();
        var showEvent = _showEvent;
        var token = _listenerCts.Token;
        if (showEvent is null) return;

        var thread = new Thread(() =>
        {
            var waitHandles = new WaitHandle[] { showEvent, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                int index;
                try
                {
                    index = WaitHandle.WaitAny(waitHandles);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                if (index == 0)
                {
                    Dispatcher.BeginInvoke(new Action(() => _controller?.ShowPanelFromExternal()));
                }
                else
                {
                    return;
                }
            }
        })
        {
            IsBackground = true,
            Name = "PaperEdge.InstanceListener",
        };
        thread.Start();
    }

    private static string InstanceKey(string dataDirectory)
    {
        var normalized = dataDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash, 0, 8);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError("未处理的界面异常", e.Exception);
        e.Handled = true;
        if (_showingFatalError) return;
        _showingFatalError = true;
        try
        {
            MessageBox.Show(
                "纸边待办遇到了一个未处理的错误，已写入日志：\n" + e.Exception.Message + "\n\n程序会继续运行，但建议尽快从托盘退出并重新打开。",
                "纸边待办",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch
        {
            // Ignore a failing message box.
        }
        finally
        {
            _showingFatalError = false;
        }
    }

    private void LogError(string context, Exception ex)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_dataDirectory)) return;
            var directory = Path.Combine(_dataDirectory, "logs");
            Directory.CreateDirectory(directory);
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {context}: {ex}\n\n";
            File.AppendAllText(Path.Combine(directory, "error.log"), line, new UTF8Encoding(false));
        }
        catch
        {
            // Logging must never mask the original failure.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _listenerCts?.Cancel(); } catch { }
        try { _controller?.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        try
        {
            if (_ownsMutex && _mutex is not null)
            {
                _mutex.ReleaseMutex();
            }
            _mutex?.Dispose();
        }
        catch
        {
            // Process exit will release the mutex anyway.
        }
        base.OnExit(e);
    }
}
