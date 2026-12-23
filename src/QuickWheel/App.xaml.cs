using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickWheel.Core;
using QuickWheel.Models;
using QuickWheel.Native;
using QuickWheel.Services;
using QuickWheel.UI;

namespace QuickWheel;

public partial class App : Application
{
    private const string MutexName = @"Local\QuickWheel.SingleInstance.v1";
    private const string ActivateEventName = @"Local\QuickWheel.Activate.v1";
    private const string ExitEventName = @"Local\QuickWheel.Exit.v1";

    private static readonly JsonSerializerOptions DumpJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private AppConfig _config = AppConfig.CreateDefault();
    private bool _firstRun;
    private string? _configWarning;
    private AppResolver? _resolver;
    private TaskbarService? _taskbarService;
    private HotkeyHook? _hook;
    private WindowActivator? _activator;
    private WheelWindow? _wheelWindow;
    private SettingsWindow? _settingsWindow;
    private TriggerController? _controller;
    private TrayIconService? _trayIcon;
    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _activateEvent;
    private EventWaitHandle? _exitEvent;
    private Thread? _activateListener;
    private CancellationTokenSource? _activateListenerCancellation;
    private bool _exiting;
    private bool _resourcesDisposed;
    private bool _startedNormal;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Initialize(AppPaths.LogDirectory);
        try
        {
            var relocatedExitCode = await UiaPathRelocator.TryRelaunchAsync(e.Args, Log.Info);
            if (relocatedExitCode.HasValue)
            {
                Shutdown(relocatedExitCode.Value);
                return;
            }

            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--activate-existing", StringComparison.OrdinalIgnoreCase))
            {
                var requestedName = e.Args.Length > 1 ? string.Join(" ", e.Args.Skip(1)) : string.Empty;
                Shutdown(await RunActivateExistingCliAsync(requestedName));
                return;
            }

            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--foreground-state", StringComparison.OrdinalIgnoreCase))
            {
                var foreground = NativeMethods.GetForegroundWindow();
                var fullscreen = ForegroundFullscreen.IsForegroundLikelyFullscreen();
                Log.Info($"EVENT FOREGROUND_STATE fullscreen={fullscreen} hwnd=0x{foreground.ToInt64():X}");
                Shutdown(fullscreen ? 0 : 1);
                return;
            }

            if (int.TryParse(FindArgumentValue(e.Args, "--elevated-replace"), out var replaceParentPid) && replaceParentPid > 0)
            {
                Log.Info($"EVENT ELEVATION_REPLACE_WAITING oldPid={replaceParentPid}");
                var parentExited = await ElevationService.WaitForProcessExitAsync(replaceParentPid, TimeSpan.FromSeconds(15));
                if (!parentExited)
                {
                    Log.Warn($"EVENT ELEVATION_REPLACE_TIMEOUT oldPid={replaceParentPid}");
                    MessageBox.Show(
                        "旧版快捷轮盘实例没有在预期时间内退出。\n\n请在托盘中右键退出快捷轮盘后，再重新以管理员身份启动。",
                        "快捷轮盘",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    Shutdown(1);
                    return;
                }
                Log.Info($"EVENT ELEVATION_REPLACE_READY oldPid={replaceParentPid}");
            }

            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--autostart-apply", StringComparison.OrdinalIgnoreCase))
            {
                var enabled = e.Args.Length > 1 && string.Equals(e.Args[1], "enable", StringComparison.OrdinalIgnoreCase);
                var targetExe = enabled && e.Args.Length > 2 ? e.Args[2] : (Environment.ProcessPath ?? string.Empty);
                var applied = AutoStartService.ApplyDirect(enabled, targetExe, out var autoStartError);
                Log.Info($"EVENT AUTOSTART_HELPER enabled={enabled} result={(applied ? "success" : "failed")} error={autoStartError ?? "none"}");
                Shutdown(applied ? 0 : 1);
                return;
            }

            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--test-target", StringComparison.OrdinalIgnoreCase))
            {
                RunTestTarget();
                return;
            }

            if (e.Args.Any(a => string.Equals(a, "--exit", StringComparison.OrdinalIgnoreCase)))
            {
                SignalExistingExit();
                Shutdown(0);
                return;
            }

            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
            {
                var reportPath = e.Args.Length > 1 ? e.Args[1] : Path.Combine(AppPaths.DataDirectory, "self-test-report.json");
                var code = await SelfTestRunner.RunAsync(reportPath, e.Args);
                Shutdown(code);
                return;
            }

            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--dump-taskbar", StringComparison.OrdinalIgnoreCase))
            {
                var output = e.Args.Length > 1 ? e.Args[1] : Path.Combine(AppPaths.DataDirectory, "taskbar-dump.json");
                var iconDir = FindArgumentValue(e.Args, "--icons");
                var code = await DumpTaskbarAsync(output, iconDir);
                Shutdown(code);
                return;
            }

            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--render-preview", StringComparison.OrdinalIgnoreCase))
            {
                var output = e.Args.Length > 1 ? e.Args[1] : Path.Combine(AppPaths.DataDirectory, "wheel-preview.png");
                var code = await RenderPreviewAsync(output, e.Args);
                Shutdown(code);
                return;
            }

            StartNormal(e.Args);
        }
        catch (Exception ex)
        {
            Log.Error("应用启动失败", ex);
            try
            {
                MessageBox.Show("快捷轮盘启动失败：\n" + ex.Message, "快捷轮盘",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                // If even the error dialog cannot be shown, the log still has the details.
            }
            _exiting = true;
            CleanupResources();
            Shutdown(1);
        }
    }

    private void StartNormal(string[] args)
    {
        if (!AcquireSingleInstance())
        {
            SignalExistingInstance();
            Shutdown(0);
            return;
        }
        _startedNormal = true;

        var loadResult = ConfigStore.Load(AppPaths.ConfigPath);
        _config = loadResult.Config;
        _firstRun = loadResult.CreatedDefault;
        _configWarning = loadResult.Warning;
        if (loadResult.Warning is not null)
            Log.Warn(loadResult.Warning);
        var elevated = ElevationService.IsElevated();
        var elevatedStart = args.Any(a => string.Equals(a, "--elevated-replace", StringComparison.OrdinalIgnoreCase));
        Log.Info($"EVENT APP_START version=1.6.2 dataDir={AppPaths.DataDirectory} configCreated={loadResult.CreatedDefault} wheelMode={_config.WheelMode} shortcuts={_config.ShortcutWheelItems.Count} autoStart={_config.AutoStart} startupMode={_config.ResolvedStartupMode} elevated={elevated} framework={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");

        _resolver = new AppResolver(ShortcutIndex.Build());
        _taskbarService = new TaskbarService(_resolver);
        _hook = new HotkeyHook();
        _wheelWindow = new WheelWindow();
        _activator = new WindowActivator();
        _controller = new TriggerController(Dispatcher, _hook, _taskbarService, _activator, _wheelWindow, _config);
        _controller.ActivationCompleted += OnActivationCompleted;

        _settingsWindow = new SettingsWindow(_config);
        _settingsWindow.SaveRequested += SaveSettingsFromWindow;
        _settingsWindow.RefreshPreviewRequested += () => _ = RefreshSettingsPreviewAsync();

        _trayIcon = new TrayIconService(_config, elevated);
        Log.Info("EVENT TRAY_ICON_READY");
        _trayIcon.SettingsRequested += ShowSettings;
        _trayIcon.RefreshRequested += () => _ = RefreshFromTrayAsync();
        _trayIcon.ElevationRequested += RestartElevated;
        _trayIcon.ExitRequested += ExitApplication;

        try
        {
            _controller.Start();
        }
        catch (Exception ex)
        {
            Log.Error("安装全局输入钩子失败", ex);
            MessageBox.Show(
                "无法监听全局快捷键，轮盘无法启动。\n\n" + ex.Message +
                "\n\n请确认没有其他安全软件阻止全局键盘/鼠标钩子后重试。",
                "快捷轮盘",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            _exiting = true;
            CleanupResources();
            Shutdown(1);
            return;
        }

        // Warm the icon/shortcut caches so the first real hold pops open quickly.
        _ = _taskbarService.RefreshAsync();
        _ = RunStartupMaintenanceAsync();

        var openSettingsRequested = args.Any(a => string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase));
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (_exiting || _trayIcon is null)
                return;
            if (!string.IsNullOrEmpty(_configWarning))
                _trayIcon.ShowError(_configWarning);
            else if (_firstRun)
                _trayIcon.ShowInfo("快捷轮盘已启动", BuildStartupTip());
            else if (elevatedStart)
                _trayIcon.ShowInfo("已以管理员身份运行", "任务管理器等管理员窗口位于前台时现在也能呼出轮盘。不需要时可从托盘退出，再以普通方式启动。");

            if (openSettingsRequested)
                ShowSettings();
        }));
    }

    private string BuildStartupTip()
    {
        var shortName = Hotkeys.TryGet(_config.Hotkey, out var option) ? option.ShortName : "CapsLock";
        var modeHint = string.Equals(_config.WheelMode, WheelModes.CursorFollow, StringComparison.OrdinalIgnoreCase)
            ? "移动鼠标选向"
            : "圆盘固定在主屏正中，隐藏光标并滑动鼠标选向";
        return $"按住 {shortName} 约 {_config.HoldThresholdMs} 毫秒呼出轮盘；{modeHint}，松开即启动。左键切换圆盘，右键或 Esc 取消。";
    }

    private bool AcquireSingleInstance()
    {
        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            return false;
        }

        _ownsMutex = true;
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        _activateListenerCancellation = new CancellationTokenSource();
        var token = _activateListenerCancellation.Token;
        _activateListener = new Thread(() =>
        {
            var handles = new WaitHandle[] { _activateEvent, _exitEvent };
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var signaled = WaitHandle.WaitAny(handles, 500);
                    if (signaled == WaitHandle.WaitTimeout)
                        continue;
                    if (signaled == 1)
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ExitApplication));
                        return;
                    }
                    Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ShowSettings));
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Warn($"接收二次启动信号失败：{ex.Message}");
                }
            }
        })
        {
            IsBackground = true,
            Name = "QuickWheel activation listener",
        };
        _activateListener.Start();
        return true;
    }

    private void RunTestTarget()
    {
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var title = new System.Windows.Controls.TextBlock
        {
            Text = "快捷轮盘 · 验收测试窗口",
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(244, 248, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        var body = new System.Windows.Controls.TextBlock
        {
            Text = "这是快捷轮盘自动验收使用的目标窗口。\n选择此应用并松开触发键后，它应切换到最前面。",
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.FromRgb(165, 184, 208)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
            LineHeight = 24,
        };
        var panel = new System.Windows.Controls.StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(36),
        };
        panel.Children.Add(title);
        panel.Children.Add(body);
        var target = new Window
        {
            Title = "快捷轮盘 · 验收测试窗口",
            Width = 640,
            Height = 260,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Background = new LinearGradientBrush(Color.FromRgb(20, 32, 48), Color.FromRgb(8, 13, 21), 48),
            Content = panel,
            ShowInTaskbar = true,
        };
        try
        {
            target.Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/QuickWheel.ico"));
        }
        catch
        {
            // The test window works without a custom icon.
        }
        MainWindow = target;
        target.Show();
    }

    /// <summary>
    /// Diagnostic CLI (no wheel input): refresh the taskbar, find an app by display name, and
    /// only try to restore/focus an existing window. It never launches another instance.
    /// Exit: 0 switched, 2 app not found, 3 no existing window, 4 window activation failed.
    /// </summary>
    private async Task<int> RunActivateExistingCliAsync(string requestedName)
    {
        try
        {
            var name = requestedName.Trim();
            if (name.Length == 0)
            {
                Log.Info("EVENT CLI_ACTIVATE_EXISTING result=missing_name");
                return 2;
            }
            var resolver = new AppResolver(ShortcutIndex.Build());
            var taskbar = new TaskbarService(resolver);
            var snapshot = await taskbar.RefreshAsync();
            var app = snapshot.Apps.FirstOrDefault(a =>
                string.Equals(a.DisplayName, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.DisplayName.Replace(' ', '_'), name, StringComparison.OrdinalIgnoreCase));
            if (app is null)
            {
                Log.Info($"EVENT CLI_ACTIVATE_EXISTING name={name.Replace(' ', '_')} result=app_not_found");
                return 2;
            }
            var activator = new WindowActivator();
            var result = await activator.TryActivateExistingWindowAsync(WindowMatchTarget.FromTaskbar(app));
            if (result is null)
            {
                Log.Info($"EVENT CLI_ACTIVATE_EXISTING name={app.DisplayName.Replace(' ', '_')} result=no_existing_window");
                return 3;
            }
            Log.Info($"EVENT CLI_ACTIVATE_EXISTING name={app.DisplayName.Replace(' ', '_')} result={result.Outcome} method={result.Method}");
            return result.Outcome == ActivationOutcome.Switched ? 0 : 4;
        }
        catch (Exception ex)
        {
            Log.Error("CLI activate-existing 失败", ex);
            return 4;
        }
    }

    private static void SignalExistingExit()
    {
        try
        {
            using var exit = EventWaitHandle.OpenExisting(ExitEventName);
            exit.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // No running instance: there is nothing to stop.
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var activate = EventWaitHandle.OpenExisting(ActivateEventName);
            activate.Set();
        }
        catch (Exception ex)
        {
            Log.Warn($"通知已运行实例失败：{ex.Message}");
            MessageBox.Show("快捷轮盘已经在运行，请在系统托盘中找到它。", "快捷轮盘",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ShowSettings()
    {
        if (_exiting || _settingsWindow is null)
            return;
        try
        {
            _settingsWindow.PrepareForShow(_config);
            if (!_settingsWindow.IsVisible)
                _settingsWindow.Show();
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            _settingsWindow.Focus();
            _ = RefreshSettingsPreviewAsync();
        }
        catch (Exception ex)
        {
            Log.Error("打开设置窗口失败", ex);
            _trayIcon?.ShowError("无法打开设置窗口：" + ex.Message);
        }
    }

    private async Task RefreshSettingsPreviewAsync()
    {
        if (_taskbarService is null)
            return;
        try
        {
            var snapshot = await _taskbarService.RefreshAsync();
            if (_settingsWindow is not null && _settingsWindow.IsVisible)
                _settingsWindow.SetPreviewApps(snapshot.Apps, snapshot.Error);
        }
        catch (Exception ex)
        {
            Log.Warn($"刷新设置预览失败：{ex.Message}");
            if (_settingsWindow is not null && _settingsWindow.IsVisible)
                _settingsWindow.SetPreviewApps(_taskbarService.LastGood?.Apps, "读取任务栏失败");
        }
    }

    private async Task RefreshFromTrayAsync()
    {
        if (_taskbarService is null || _trayIcon is null)
            return;
        try
        {
            var snapshot = await _taskbarService.RefreshAsync();
            if (_settingsWindow is not null && _settingsWindow.IsVisible)
                _settingsWindow.SetPreviewApps(snapshot.Apps, snapshot.Error);
            if (snapshot.Error is not null)
                _trayIcon.ShowError("读取任务栏失败：" + snapshot.Error);
            else
                _trayIcon.ShowInfo("任务栏应用已更新", $"读取到 {snapshot.Apps.Count} 个应用，下次呼出轮盘时生效。");
        }
        catch (Exception ex)
        {
            Log.Error("从托盘刷新任务栏失败", ex);
            _trayIcon.ShowError("读取任务栏失败：" + ex.Message);
        }
    }

    private string? SaveSettingsFromWindow(AppConfig candidate)
    {
        try
        {
            var sanitized = candidate.Clone().Sanitize();
            var errors = sanitized.Validate();
            if (errors.Count > 0)
                return string.Join(" ", errors);
            var elevated = ElevationService.IsElevated();
            var startupMode = sanitized.ResolvedStartupMode;
            var autoStartApplied = AutoStartService.EnsureState(
                startupMode, Environment.ProcessPath ?? string.Empty, elevated, out var autoStartError);
            Log.Info($"EVENT AUTOSTART_SAVE mode={startupMode} enabled={sanitized.AutoStart} elevated={elevated} result={(autoStartApplied ? "success" : "failed")} error={autoStartError ?? "none"}");
            if (!autoStartApplied)
                return "开机自启动设置未生效：" + (autoStartError ?? "管理员授权未完成。");
            ConfigStore.Save(AppPaths.ConfigPath, sanitized);
            _config = sanitized;
            _controller?.ApplyConfig(sanitized);
            _trayIcon?.UpdateConfig(sanitized);
            Log.Info($"EVENT SETTINGS_SAVED hotkey={sanitized.Hotkey} holdMs={sanitized.HoldThresholdMs} deadZone={sanitized.DeadZoneDip:0.#} radius={sanitized.WheelRadiusDip:0.#} wheelMode={sanitized.WheelMode} shortcuts={sanitized.ShortcutWheelItems.Count} autoStart={sanitized.AutoStart} startupMode={startupMode}");
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("保存设置失败", ex);
            return "保存失败：" + ex.Message;
        }
    }

    private void OnActivationCompleted(ActivationResult result)
    {
        if (result.Outcome == ActivationOutcome.Failed)
            _trayIcon?.ShowError(result.Message);
    }

    private async Task RunStartupMaintenanceAsync()
    {
        try
        {
            await SyncAutoStartOnStartupAsync();
        }
        catch (Exception ex)
        {
            Log.Warn($"WARN STARTUP_AUTOSTART_MAINTENANCE_FAILED reason={ex.Message}");
        }
        try
        {
            await Task.Run(() => RelocationCleanup.CleanupOldCopies(Environment.ProcessPath ?? string.Empty));
        }
        catch (Exception ex)
        {
            Log.Warn($"WARN STARTUP_RELOCATION_CLEANUP_FAILED reason={ex.Message}");
        }
    }

    private async Task SyncAutoStartOnStartupAsync()
    {
        var exePath = Environment.ProcessPath ?? string.Empty;
        var startupMode = _config.ResolvedStartupMode;
        if (startupMode == StartupModes.None)
        {
            Log.Info("EVENT AUTOSTART_SYNC mode=None enabled=False result=skipped");
            return;
        }

        var elevated = ElevationService.IsElevated();
        try
        {
            if (await Task.Run(() => AutoStartService.IsStartupCurrent(startupMode, exePath)))
            {
                Log.Info($"EVENT AUTOSTART_SYNC mode={startupMode} enabled=True elevated={elevated} result=current");
                return;
            }

            Log.Info($"EVENT AUTOSTART_SYNC mode={startupMode} enabled=True elevated={elevated} result=applying");
            string? syncError = null;
            var applied = await Task.Run(() => AutoStartService.EnsureState(startupMode, exePath, elevated, out syncError));
            if (applied)
            {
                Log.Info($"EVENT AUTOSTART_SYNC mode={startupMode} enabled=True elevated={elevated} result=success");
                if (startupMode == StartupModes.Admin || !_firstRun)
                {
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        if (_exiting)
                            return;
                        _trayIcon?.ShowInfo("开机自启动已启用",
                            startupMode == StartupModes.Admin
                                ? "已设置为登录 Windows 后以管理员权限启动 QuickWheel（可在设置中调整）。"
                                : "已设置为登录 Windows 后以普通权限启动 QuickWheel（可在设置中调整）。");
                    }));
                }
            }
            else
            {
                Log.Warn($"EVENT AUTOSTART_SYNC mode={startupMode} enabled=True elevated={elevated} result=failed error={syncError ?? "unknown"}");
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    if (!_exiting)
                        _trayIcon?.ShowError("开机自启动尚未启用：" + (syncError ?? "设置未完成。"));
                }));
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"EVENT AUTOSTART_SYNC mode={startupMode} enabled=True result=error error={ex.Message}");
        }
    }

    private void RestartElevated()
    {
        if (_exiting)
            return;
        Log.Info("EVENT ELEVATION_RESTART_REQUESTED");
        var outcome = ElevationService.TryStartElevatedRestart(out var error);
        switch (outcome)
        {
            case ElevationRestartOutcome.Started:
                // The child waits for this PID to exit and release the single-instance mutex.
                Log.Info("EVENT ELEVATION_RESTART_STARTED");
                ExitApplication();
                break;
            case ElevationRestartOutcome.Cancelled:
                Log.Info("EVENT ELEVATION_RESTART_CANCELLED");
                _trayIcon?.ShowInfo("已取消以管理员身份重启", "快捷轮盘仍以普通权限运行。");
                break;
            case ElevationRestartOutcome.AlreadyElevated:
                _trayIcon?.ShowInfo("已以管理员身份运行", "任务管理器等管理员窗口位于前台时也可呼出轮盘。");
                break;
            default:
                Log.Warn($"EVENT ELEVATION_RESTART_FAILED reason={error ?? "unknown"}");
                _trayIcon?.ShowError("无法以管理员身份重新启动：" + (error ?? "未知错误"));
                break;
        }
    }

    private void ExitApplication()
    {
        if (_exiting)
            return;
        _exiting = true;
        Log.Info("EVENT APP_EXIT_REQUESTED");
        CleanupResources();
        Shutdown(0);
    }

    private void CleanupResources()
    {
        if (_resourcesDisposed)
            return;
        _resourcesDisposed = true;
        try { _controller?.Dispose(); } catch (Exception ex) { Log.Warn($"释放触发器失败：{ex.Message}"); }
        try { _hook?.Dispose(); } catch (Exception ex) { Log.Warn($"卸载钩子失败：{ex.Message}"); }
        Log.Info("EVENT HOOKS_RELEASED");
        try
        {
            if (_settingsWindow is not null)
            {
                _settingsWindow.SaveRequested -= SaveSettingsFromWindow;
                _settingsWindow.CloseForExit();
            }
        }
        catch (Exception ex) { Log.Warn($"关闭设置窗口失败：{ex.Message}"); }
        try { _wheelWindow?.Close(); } catch (Exception ex) { Log.Warn($"关闭轮盘窗口失败：{ex.Message}"); }
        try { _trayIcon?.Dispose(); } catch (Exception ex) { Log.Warn($"释放托盘图标失败：{ex.Message}"); }
        _trayIcon = null;
        CleanupSingleInstance();
        Log.Info("EVENT APP_STOPPED");
    }

    private void CleanupSingleInstance()
    {
        try { _activateListenerCancellation?.Cancel(); } catch { }
        try { _activateEvent?.Set(); } catch { }
        try { _activateListener?.Join(700); } catch { }
        try { _activateListenerCancellation?.Dispose(); } catch { }
        _activateListenerCancellation = null;
        _activateListener = null;
        try { _activateEvent?.Dispose(); } catch { }
        _activateEvent = null;
        try { _exitEvent?.Dispose(); } catch { }
        _exitEvent = null;
        if (_ownsMutex && _mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _ownsMutex = false;
        try { _mutex?.Dispose(); } catch { }
        _mutex = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_startedNormal && !_resourcesDisposed)
            CleanupResources();
        base.OnExit(e);
    }

    private static string? FindArgumentValue(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static async Task<int> DumpTaskbarAsync(string output, string? iconDir)
    {
        var resolver = new AppResolver(ShortcutIndex.Build());
        var service = new TaskbarService(resolver);
        var snapshot = await service.RefreshAsync();

        if (!string.IsNullOrWhiteSpace(iconDir))
        {
            Directory.CreateDirectory(iconDir);
            for (var i = 0; i < snapshot.Apps.Count; i++)
            {
                var app = snapshot.Apps[i];
                if (app.IconPng is { Length: > 0 })
                    await File.WriteAllBytesAsync(Path.Combine(iconDir, $"{i:00}.png"), app.IconPng);
            }
        }

        var json = JsonSerializer.Serialize(new
        {
            capturedAt = snapshot.CapturedAt,
            error = snapshot.Error,
            fromCache = snapshot.FromCache,
            count = snapshot.Apps.Count,
            apps = snapshot.Apps.Select(a => new
            {
                appId = a.AppId,
                rawName = a.RawName,
                displayName = a.DisplayName,
                isPinned = a.IsPinned,
                isRunning = a.IsRunning,
                windowCount = a.WindowCount,
                executablePath = a.ExecutablePath,
                shortcutPath = a.ShortcutPath,
                iconSource = a.IconSource,
                iconBytes = a.IconPng?.Length ?? 0,
                isPathStyleAppId = a.IsPathStyleAppId,
            }),
        }, DumpJsonOptions);

        var directory = Path.GetDirectoryName(Path.GetFullPath(output));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(output, json, new UTF8Encoding(false));
        return snapshot.Error is null ? 0 : 2;
    }

    private static async Task<int> RenderPreviewAsync(string output, string[] args)
    {
        var resolver = new AppResolver(ShortcutIndex.Build());
        var service = new TaskbarService(resolver);
        var snapshot = await service.RefreshAsync();
        var shortcutsPreview = args.Any(a => string.Equals(a, "--shortcuts", StringComparison.OrdinalIgnoreCase));
        var items = shortcutsPreview
            ? WheelItemFactory.FromShortcuts(AppConfig.CreateDefault().ShortcutWheelItems)
            : WheelItemFactory.FromApps(snapshot.Apps);
        if (args.Any(a => string.Equals(a, "--empty", StringComparison.OrdinalIgnoreCase)))
            items = [];

        var radius = ParseDoubleArgument(args, "--radius", AppConfig.DefaultWheelRadiusDip);
        var deadZone = ParseDoubleArgument(args, "--deadzone", AppConfig.DefaultDeadZoneDip);
        var select = (int)ParseDoubleArgument(args, "--select", 2);
        if (select >= items.Count || select < 0)
            select = -1;
        var size = (int)ParseDoubleArgument(args, "--size", 720);
        size = Math.Clamp(size, 240, 1600);
        var transparent = args.Any(a => string.Equals(a, "--transparent", StringComparison.OrdinalIgnoreCase));

        var control = new WheelControl
        {
            Width = size,
            Height = size,
            Radius = radius,
            DeadZone = deadZone,
            IsPreview = false,
        };
        control.SetPageInfo(shortcutsPreview ? "系统快捷方式" : "任务栏应用", shortcutsPreview ? 1 : 0, 2);
        control.EmptyTitle = shortcutsPreview ? "还没有系统快捷方式" : "未找到任务栏应用";
        control.EmptyHint = shortcutsPreview ? "在设置里编辑第二个圆盘" : "请固定或打开应用后再试";
        control.Items = items;
        control.SelectedIndex = select;
        if (args.Any(a => string.Equals(a, "--capture-backdrop", StringComparison.OrdinalIgnoreCase)))
        {
            var screenCenter = DpiHelper.GetPrimaryScreenCenterPx();
            var captureScale = DpiHelper.GetScaleForPoint(screenCenter);
            var backdrop = BackdropBlur.TryCapture(
                screenCenter.X, screenCenter.Y, radius + BackdropBlur.CaptureMarginDip, captureScale, out var captureError);
            if (backdrop is not null)
                control.SetBackdrop(backdrop, radius + BackdropBlur.CaptureMarginDip);
            else
                Log.Warn($"WARN BACKDROP_CAPTURE_UNAVAILABLE reason={captureError ?? "unknown"}");
        }
        var backdropFile = FindArgumentValue(args, "--backdrop-image");
        ImageSource? suppliedBackdrop = null;
        if (!string.IsNullOrWhiteSpace(backdropFile) && File.Exists(backdropFile))
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(Path.GetFullPath(backdropFile));
                image.EndInit();
                image.Freeze();
                suppliedBackdrop = image;
                control.SetBackdrop(image, radius + BackdropBlur.CaptureMarginDip);
            }
            catch (Exception ex)
            {
                Log.Warn($"WARN BACKDROP_IMAGE_FAILED reason={ex.Message}");
            }
        }
        var motionText = FindArgumentValue(args, "--motion");
        var motionProgress = 1.0;
        if (motionText is not null)
            double.TryParse(motionText, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out motionProgress);
        control.SetAnimationPreviewProgress(motionProgress);
        var host = new System.Windows.Controls.Grid
        {
            Width = size,
            Height = size,
            Background = transparent
                ? Brushes.Transparent
                : suppliedBackdrop is not null
                    ? new ImageBrush(suppliedBackdrop) { Stretch = Stretch.UniformToFill }
                    : UiTheme.CreatePreviewBackdrop(),
        };
        host.Children.Add(control);
        host.Measure(new Size(size, size));
        host.Arrange(new Rect(0, 0, size, size));
        host.UpdateLayout();

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var directory = Path.GetDirectoryName(Path.GetFullPath(output));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        using (var stream = File.Create(output))
            encoder.Save(stream);
        Log.Info($"预览已渲染：{output} {(shortcutsPreview ? "shortcuts" : "apps")}={items.Count} selected={select}");
        return 0;
    }

    private static double ParseDoubleArgument(string[] args, string name, double fallback)
    {
        var value = FindArgumentValue(args, name);
        if (value is not null &&
            double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed) &&
            double.IsFinite(parsed))
            return parsed;
        return fallback;
    }
}
