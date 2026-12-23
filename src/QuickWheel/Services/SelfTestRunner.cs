using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using QuickWheel.Core;
using QuickWheel.Models;
using QuickWheel.Native;
using QuickWheel.UI;

namespace QuickWheel.Services;

internal sealed record SelfTestCheck(string Name, bool Passed, string Detail);

internal sealed class SelfTestReport
{
    public bool Passed { get; set; }
    public string StartedAt { get; set; } = string.Empty;
    public string FinishedAt { get; set; } = string.Empty;
    public string Framework { get; set; } = string.Empty;
    public string OperatingSystem { get; set; } = string.Empty;
    public AppConfig? Config { get; set; }
    public int TaskbarBaselineCount { get; set; }
    public int TaskbarWheelCount { get; set; }
    public string? TargetAppId { get; set; }
    public string? TargetDisplayName { get; set; }
    public string? Error { get; set; }
    public List<SelfTestCheck> Checks { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

/// <summary>
/// Built-in acceptance test for the ScreenCenter vector wheel. It installs the real
/// low-level hooks and drives them with unmarked SendInput events. Relative mouse moves are
/// sent in short chunks while the cursor is hidden; the test never moves the actual desktop
/// pointer or activates a real taskbar app to verify confirmation. A dedicated test window
/// is detected through the real taskbar, selected and switched to, then closed.
/// </summary>
internal sealed class SelfTestRunner
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private const int VkEscape = 0x1B;
    private const int WmClose = 0x0010;
    private const double VectorMagnitude = 260.0;
    private const double VectorChunk = 44.0;
    private readonly string[] _args;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly AppConfig _config;
    private readonly bool _includeExplorerLaunch;
    private readonly List<SelfTestCheck> _checks = [];
    private readonly List<string> _notes = [];
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private AppResolver? _resolver;
    private TaskbarService? _taskbar;
    private HotkeyHook? _hook;
    private WheelWindow? _wheel;
    private WindowActivator? _activator;
    private TriggerController? _controller;
    private Process? _targetProcess;
    private IntPtr _targetHwnd;
    private string? _targetAppId;
    private string? _targetDisplayName;
    private int _targetTaskbarIndex = -1;
    private int _targetBaselineCount;
    private int _wheelAppCount;
    private int _activationCount;
    private ActivationResult? _lastActivation;
    private string? _error;
    private NativeMethods.NativePoint _originalCursor;
    private IntPtr _originalForeground;
    private bool _originalCapsOn;
    private bool _userCursorCaptured;
    private bool _triggerDown;
    private bool _completed;
    private ushort _triggerVk = NativeMethods.VK_CAPITAL;
    private bool _triggerExtended;
    private bool _capsLockTrigger;

    private SelfTestRunner(string[] args)
    {
        _args = args;
        _config = AppConfig.CreateDefault();
        _config.WheelMode = WheelModes.ScreenCenter;
        var requestedHotkey = ParseStringArg("--hotkey", Hotkeys.DefaultId);
        if (!Hotkeys.TryGet(requestedHotkey, out var hotkeyOption) || hotkeyOption.Device != HotkeyDevice.Keyboard)
            throw new InvalidOperationException("内置自测只支持键盘触发键：CapsLock、RightAlt、F8、F9 或 F10。");
        _capsLockTrigger = string.Equals(hotkeyOption.Id, "CapsLock", StringComparison.Ordinal);
        _config.Hotkey = hotkeyOption.Id;
        (_triggerVk, _triggerExtended) = hotkeyOption.Id switch
        {
            "CapsLock" => (NativeMethods.VK_CAPITAL, false),
            "RightAlt" => (NativeMethods.VK_MENU, true),
            "F8" => ((ushort)0x77, false),
            "F9" => ((ushort)0x78, false),
            "F10" => ((ushort)0x79, false),
            _ => throw new InvalidOperationException($"内置自测尚未支持触发键 {hotkeyOption.Id}。"),
        };
        _config.HoldThresholdMs = Math.Clamp(ParseIntArg("--threshold", 320), 80, 2000);
        _includeExplorerLaunch = args.Any(a => string.Equals(a, "--include-explorer-launch", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<int> RunAsync(string reportPath, string[] args)
    {
        var runner = new SelfTestRunner(args);
        var report = await runner.ExecuteAsync().ConfigureAwait(true);
        var directory = Path.GetDirectoryName(Path.GetFullPath(reportPath));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            reportPath,
            JsonSerializer.Serialize(report, ReportJsonOptions),
            new UTF8Encoding(false)).ConfigureAwait(true);
        Log.Info($"EVENT SELFTEST_FINISHED passed={report.Passed} checks={report.Checks.Count} failed={report.Checks.Count(c => !c.Passed)} report={reportPath}");
        return report.Passed ? 0 : 1;
    }

    private async Task<SelfTestReport> ExecuteAsync()
    {
        NativeMethods.GetCursorPos(out _originalCursor);
        _userCursorCaptured = true;
        _originalForeground = NativeMethods.GetForegroundWindow();
        _originalCapsOn = IsCapsOn();
        try
        {
            await SetupAsync();
            if (_targetTaskbarIndex >= 0)
            {
                await RunShortPressAsync();
                await RunLongPressConfirmAsync();
                await RunExistingWindowRegressionAsync();
                await RunVectorDirectionProbesAsync();
                await RunReverseVectorAsync();
                await RunJoystickRegressionAsync();
                await RunCenterOffsetProbesAsync();
                await RunMultiWheelCycleAsync();
                await RunShortcutWheelLaunchAsync();
                await RunRightClickCancelAsync();
                await RunEscapeCancelAsync();
                await RunDeadZoneReleaseAsync();
                await RunPendingCancelAsync();
                if (_includeExplorerLaunch)
                    await RunExplorerLaunchAsync();
                await RunCursorFollowCompatibilityAsync();
                await RunConfigSwitchAndDisposeCleanupAsync();
            }
        }
        catch (Exception ex)
        {
            _error = ex.ToString();
            Log.Error("SELFTEST 异常", ex);
            AddCheck("selftest_no_exception", false, ex.Message);
        }
        finally
        {
            await CleanupAsync();
            await RestoreUserStateAsync();
        }
        return BuildReport();
    }

    private async Task SetupAsync()
    {
        _resolver = new AppResolver(ShortcutIndex.Build());
        _taskbar = new TaskbarService(_resolver);
        var baseline = await _taskbar.RefreshAsync();
        _targetBaselineCount = baseline.Apps.Count;
        var baselineIds = baseline.Apps.Select(a => a.AppId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        StartTargetProcess();
        _targetHwnd = await WaitForTargetWindowAsync(9000);
        AddCheck("test_target_window_created", _targetHwnd != IntPtr.Zero, $"hwnd=0x{_targetHwnd.ToInt64():X}");
        if (_targetHwnd == IntPtr.Zero)
        {
            _notes.Add("测试目标窗口未出现，后续交互测试跳过。");
            return;
        }

        TaskbarSnapshot? latest = null;
        TaskbarAppInfo? target = null;
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < 8000)
        {
            await Task.Delay(350);
            latest = await _taskbar.RefreshAsync();
            target = latest.Apps.FirstOrDefault(a => a.IsRunning &&
                                                       !baselineIds.Contains(a.AppId) &&
                                                       (a.AppId.Contains("dotnet", StringComparison.OrdinalIgnoreCase) ||
                                                        a.AppId.Contains("QuickWheel", StringComparison.OrdinalIgnoreCase) ||
                                                        a.DisplayName.Contains("测试", StringComparison.OrdinalIgnoreCase) ||
                                                        a.DisplayName.Contains("快捷轮盘", StringComparison.OrdinalIgnoreCase)));
            target ??= latest.Apps.FirstOrDefault(a => a.IsRunning &&
                                                        (a.DisplayName.Contains("验收测试窗口", StringComparison.OrdinalIgnoreCase) ||
                                                         a.RawName.Contains("验收测试窗口", StringComparison.OrdinalIgnoreCase)));
            if (target is not null)
                break;
        }

        if (target is not null && latest is not null)
        {
            _targetTaskbarIndex = latest.Apps.ToList().FindIndex(a => string.Equals(a.AppId, target.AppId, StringComparison.OrdinalIgnoreCase));
            _targetAppId = target.AppId;
            _targetDisplayName = target.DisplayName;
        }

        AddCheck(
            "taskbar_detects_new_running_app",
            target is not null && _targetTaskbarIndex >= 0,
            target is null
                ? $"baseline={baseline.Apps.Count}; 新出现的运行项未被任务栏 UIA 暴露"
                : $"baseline={baseline.Apps.Count}; target={target.DisplayName} [{target.AppId}] index={_targetTaskbarIndex}");
        if (target is null)
            return;

        var badIcons = latest!.Apps.Count(a => a.IconPng is null || a.IconPng.Length == 0);
        AddCheck("all_taskbar_apps_have_icons", badIcons == 0, $"apps={latest.Apps.Count}; missingIcons={badIcons}");

        if (_originalForeground != IntPtr.Zero && NativeMethods.GetForegroundWindow() != _originalForeground)
        {
            await WindowActivator.ForceForegroundWindowAsync(_originalForeground);
            await Task.Delay(180);
        }
        AddCheck(
            "baseline_focus_before_trigger",
            NativeMethods.GetForegroundWindow() == _originalForeground,
            $"foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; expected=0x{_originalForeground.ToInt64():X}");

        _hook = new HotkeyHook();
        _wheel = new WheelWindow();
        _activator = new WindowActivator();
        _controller = new TriggerController(_dispatcher, _hook, _taskbar, _activator, _wheel, _config);
        _controller.ActivationCompleted += result =>
        {
            _activationCount++;
            _lastActivation = result;
        };
        _controller.Start();
        await Task.Delay(150);
        AddCheck("global_hooks_installed", _hook.IsInstalled, "WH_KEYBOARD_LL + WH_MOUSE_LL");
        AddCheck("default_wheel_mode_is_screen_center", _config.WheelMode == WheelModes.ScreenCenter && _controller.IsScreenCenterMode,
            $"config.WheelMode={_config.WheelMode}; controller.IsScreenCenterMode={_controller.IsScreenCenterMode}");
    }

    private void StartTargetProcess()
    {
        var processPath = Environment.ProcessPath
                          ?? throw new InvalidOperationException("无法确定当前进程路径，不能启动验收测试窗口。");
        var psi = new ProcessStartInfo
        {
            FileName = processPath,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var commandLine = Environment.GetCommandLineArgs();
            var assemblyPath = commandLine.Length > 0 && commandLine[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? commandLine[0]
                : Path.Combine(AppContext.BaseDirectory, "QuickWheel.dll");
            if (string.IsNullOrEmpty(assemblyPath) || !File.Exists(assemblyPath))
                throw new InvalidOperationException("无法找到 QuickWheel 程序集路径，不能启动验收测试窗口。");
            psi.ArgumentList.Add(assemblyPath);
        }
        psi.ArgumentList.Add("--test-target");
        _targetProcess = Process.Start(psi)
                         ?? throw new InvalidOperationException("无法启动验收测试窗口进程。");
        _notes.Add($"测试目标进程 PID={_targetProcess.Id}，路径={processPath}");
    }

    private async Task<IntPtr> WaitForTargetWindowAsync(int timeoutMs)
    {
        if (_targetProcess is null)
            return IntPtr.Zero;
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            if (_targetProcess.HasExited)
                return IntPtr.Zero;
            _targetProcess.Refresh();
            if (_targetProcess.MainWindowHandle != IntPtr.Zero)
                return _targetProcess.MainWindowHandle;
            await Task.Delay(100);
        }
        return IntPtr.Zero;
    }

    private async Task RunShortPressAsync()
    {
        var shownBefore = CountLog("EVENT WHEEL_WINDOW_SHOWN");
        var activationsBefore = _activationCount;
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var capsBefore = IsCapsOn();

        PressTriggerKey();
        _triggerDown = true;
        await Task.Run(async () =>
        {
            await Task.Delay(90);
            ReleaseTriggerKey();
        });
        _triggerDown = false;
        await Task.Delay(320);

        AddCheck(
            "short_press_does_not_open_wheel",
            !_controller!.IsShowing && !_wheel!.IsVisible &&
            CountLog("EVENT WHEEL_WINDOW_SHOWN") == shownBefore &&
            _activationCount == activationsBefore,
            $"shownBefore={shownBefore}; shownNow={CountLog("EVENT WHEEL_WINDOW_SHOWN")}; stateShowing={_controller.IsShowing}");
        AddCheck(
            "short_press_keeps_foreground",
            NativeMethods.GetForegroundWindow() == foregroundBefore,
            $"foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}");

        if (_capsLockTrigger)
        {
            var capsToggled = IsCapsOn() != capsBefore;
            AddCheck(
                "short_press_replays_capslock_tap",
                capsToggled,
                $"capsBefore={capsBefore}; capsAfter={IsCapsOn()}");
            if (IsCapsOn() != capsBefore)
            {
                NativeInput.ReplayShortTap(CapsLockOption());
                await Task.Delay(170);
            }
            AddCheck("capslock_state_restored_after_short_press", IsCapsOn() == capsBefore, $"caps={IsCapsOn()}");
        }
        else
        {
            _notes.Add($"short_press_replay：{_config.Hotkey} 的短按重放无可见切换状态，本项只核对了不弹轮盘、不抢焦点。");
        }
    }

    private async Task RunLongPressConfirmAsync()
    {
        await MoveToNeutralPointAsync();
        var screenCenter = DpiHelper.GetPrimaryScreenCenterPx();
        var scale = DpiHelper.GetScaleForPoint(screenCenter);
        var deadZonePx = _config.DeadZoneDip * scale;
        var shownBefore = CountLog("EVENT WHEEL_WINDOW_SHOWN");
        var activationsBefore = _activationCount;
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var capsBefore = IsCapsOn();

        await SendTriggerDownAsync();
        var shown = await WaitForWheelShownAsync(3500);
        AddCheck(
            "long_press_opens_wheel_after_threshold",
            shown && CountLog("EVENT WHEEL_WINDOW_SHOWN") == shownBefore + 1 && _controller!.IsShowing,
            $"thresholdMs={_config.HoldThresholdMs}; mode={_config.WheelMode}; wheelVisible={_wheel!.IsVisible}; shownCount={CountLog("EVENT WHEEL_WINDOW_SHOWN")}");
        if (!shown)
            return;
        await Task.Delay(100);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);

        AddCheck(
            "overlay_does_not_take_focus",
            !_wheel.IsWheelActive && NativeMethods.GetForegroundWindow() == foregroundBefore,
            $"wheelIsActive={_wheel.IsWheelActive}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; before=0x{foregroundBefore.ToInt64():X}");
        AddCheck(
            "wheel_window_centered_on_primary_screen",
            WheelWindowCenterMatches(screenCenter),
            $"wheelCenter={_controller!.WheelCenterPx.X},{_controller.WheelCenterPx.Y}; screenCenter={screenCenter.X},{screenCenter.Y}; rectCenter={WheelRectCenterText()}");
        AddCheck(
            "cursor_hidden_while_wheel_visible",
            !IsCursorVisible() && _wheel.CursorHiddenByOverlay,
            $"cursorVisible={IsCursorVisible()}; windowHiddenCursor={_wheel.CursorHiddenByOverlay}");
        AddCheck(
            "cursor_over_own_overlay_and_not_moving",
            CursorEquals(captureOrigin) && _controller.PointerCaptured && IsPointerOverOwnProcess(captureOrigin),
            $"captureOrigin={captureOrigin.X},{captureOrigin.Y}; cursor={CursorPositionText()}; captured={_controller.PointerCaptured}; overOwnProcess={IsPointerOverOwnProcess(captureOrigin)}");

        var apps = _controller.CurrentApps.ToList();
        _wheelAppCount = apps.Count;
        AddCheck(
            "wheel_has_taskbar_apps_and_test_target",
            apps.Count >= 1 && apps.Any(a => string.Equals(a.AppId, _targetAppId, StringComparison.OrdinalIgnoreCase)),
            $"wheelApps={apps.Count}; targetIndex={_targetTaskbarIndex}; names={string.Join(",", apps.Select(a => a.DisplayName))}");
        AddCheck(
            "wheel_deck_starts_on_taskbar_page",
            _controller.CurrentPageCount == 2 && _controller.CurrentPageIndex == 0 &&
            _controller.CurrentPageKind == WheelPageKind.TaskbarApps &&
            _controller.CurrentPageItems.Count == apps.Count && _controller.CurrentPageTitle == "任务栏应用",
            $"pages={_controller.CurrentPageCount}; index={_controller.CurrentPageIndex}; kind={_controller.CurrentPageKind}; title={_controller.CurrentPageTitle}; items={_controller.CurrentPageItems.Count}");
        var shortcutPage = _controller.CurrentPages.FirstOrDefault(p => p.Kind == WheelPageKind.Shortcuts);
        var defaultShortcutNames = shortcutPage?.Items.Select(i => i.DisplayName).ToList() ?? [];
        AddCheck(
            "second_wheel_has_default_system_shortcuts",
            shortcutPage is not null && shortcutPage.Items.Count == WheelShortcuts.DefaultCount &&
            defaultShortcutNames.Contains("此电脑") && defaultShortcutNames.Contains("任务管理器") &&
            defaultShortcutNames.Contains("设置") && defaultShortcutNames.Contains("PowerShell"),
            $"shortcutPageItems={shortcutPage?.Items.Count ?? -1}; names={string.Join(",", defaultShortcutNames)}");

        // Tiny relative movement stays inside the dead zone: cumulative vector magnitude.
        NativeTestInput.MoveRelative(8, 5);
        await Task.Delay(160);
        var tinyVector = VectorMagnitudePx();
        AddCheck(
            "small_vector_inside_dead_zone_has_no_selection",
            _controller.SelectedIndex == -1 && tinyVector < deadZonePx,
            $"vector=({_controller.PointerVectorX},{_controller.PointerVectorY}); magnitude={tinyVector:0.0}px; deadZonePx={deadZonePx:0.0}; selected={_controller.SelectedIndex}");

        // Slide in the direction of the test target's sector and confirm by releasing the trigger.
        await SlideDirectionAsync(WheelMath.GetSector(_targetTaskbarIndex, apps.Count).CenterDegrees, VectorMagnitude);
        var parked = await WaitForSelectionAsync(_targetTaskbarIndex, 900);
        AddCheck(
            "target_sector_highlighted_by_vector_before_release",
            parked && _wheel.WheelSelectedIndex == _targetTaskbarIndex,
            $"targetIndex={_targetTaskbarIndex}; actual={_controller.SelectedIndex}; vector=({_controller.PointerVectorX},{_controller.PointerVectorY}); centerDeg={WheelMath.GetSector(_targetTaskbarIndex, apps.Count).CenterDegrees:0.0}");
        AddCheck(
            "cursor_stays_hidden_and_fixed_during_slide",
            !IsCursorVisible() && CursorNear(captureOrigin),
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}");

        await SendTriggerUpAsync();
        var activated = await WaitUntilAsync(() => _activationCount > activationsBefore, 4500);
        var result = _lastActivation;
        AddCheck(
            "release_confirms_only_highlighted_app",
            activated && result is not null && result.Outcome == ActivationOutcome.Switched && result.Method.StartsWith("window", StringComparison.Ordinal),
            $"activated={activated}; outcome={result?.Outcome}; method={result?.Method}; message={result?.Message}");
        AddCheck("wheel_hidden_after_confirmation", !_wheel.IsVisible && !_controller.IsShowing, $"visible={_wheel.IsVisible}; showing={_controller.IsShowing}");
        AddCheck(
            "cursor_restored_after_confirmation",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; captured={_controller.PointerCaptured}");

        var targetForeground = await WaitUntilAsync(() => NativeMethods.GetForegroundWindow() == _targetHwnd, 2500);
        AddCheck(
            "existing_target_window_brought_to_foreground",
            targetForeground,
            $"foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; target=0x{_targetHwnd.ToInt64():X}");
        AddCheck("long_press_confirm_keeps_capslock_state", IsCapsOn() == capsBefore, $"capsBefore={capsBefore}; capsAfter={IsCapsOn()}");
        AddCheck("test_target_process_still_single_instance", _targetProcess is { HasExited: false }, "验收目标是切换已有窗口而不是新开进程");

        await RestoreOriginalForegroundAsync();
    }

    /// <summary>
    /// Regression for the v1.6.1 bug: a minimized running app must be restored and focused,
    /// never launched a second time. The same core is exercised for a user-configured shortcut
    /// (second wheel path) via ShortcutLauncher.
    /// </summary>
    private async Task RunExistingWindowRegressionAsync()
    {
        await RestoreOriginalForegroundAsync();
        if (_targetHwnd == IntPtr.Zero || _targetProcess is null || _targetProcess.HasExited ||
            _controller is null || _wheel is null || _activator is null)
        {
            AddCheck("existing_window_regression_setup", false, "验收测试窗口或控制器不可用");
            return;
        }

        NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_MINIMIZE);
        await Task.Delay(350);
        AddCheck("existing_window_test_target_minimized", NativeMethods.IsIconic(_targetHwnd),
            $"hwnd=0x{_targetHwnd.ToInt64():X}; iconic={NativeMethods.IsIconic(_targetHwnd)}");
        if (!NativeMethods.IsIconic(_targetHwnd))
            return;

        await MoveToNeutralPointAsync();
        var activationsBefore = _activationCount;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("existing_window_test_wheel_shown", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(100);
        var apps = _controller.CurrentApps.ToList();
        var index = apps.FindIndex(a => string.Equals(a.AppId, _targetAppId, StringComparison.OrdinalIgnoreCase));
        AddCheck("existing_window_test_target_still_in_wheel", index >= 0,
            $"targetIndex={index}; apps={apps.Count}; targetAppId={_targetAppId}");
        if (index < 0)
        {
            await CancelShownWithEscapeAsync();
            return;
        }

        await SlideDirectionAsync(WheelMath.GetSector(index, apps.Count).CenterDegrees, VectorMagnitude);
        var selected = await WaitForSelectionAsync(index, 900);
        AddCheck("existing_window_test_minimized_target_selectable", selected && _controller.SelectedIndex == index,
            $"expected={index}; actual={_controller.SelectedIndex}");
        // Measure UI-thread responsiveness across the whole release -> activation transition.
        // The v1.6.1 regression had synchronous Thread.Sleep waits here (hundreds of ms).
        var heartbeat = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromMilliseconds(10),
        };
        var heartbeatLast = Stopwatch.GetTimestamp();
        var maxGapMs = 0.0;
        var heartbeatTicks = 0;
        EventHandler heartbeatHandler = (_, _) =>
        {
            var now = Stopwatch.GetTimestamp();
            var gapMs = (now - heartbeatLast) * 1000.0 / Stopwatch.Frequency;
            if (gapMs > maxGapMs)
                maxGapMs = gapMs;
            heartbeatLast = now;
            heartbeatTicks++;
        };
        heartbeat.Tick += heartbeatHandler;
        heartbeatLast = Stopwatch.GetTimestamp();
        heartbeat.Start();
        await SendTriggerUpAsync();
        var activated = await WaitUntilAsync(() => _activationCount > activationsBefore, 5000);
        var result = _lastActivation;
        AddCheck(
            "existing_window_test_switches_without_second_launch",
            activated && result is not null && result.Outcome == ActivationOutcome.Switched &&
            result.Method.StartsWith("window", StringComparison.Ordinal),
            $"activated={activated}; outcome={result?.Outcome}; method={result?.Method}; message={result?.Message}");
        var targetForeground = await WaitUntilAsync(
            () => NativeMethods.GetForegroundWindow() == _targetHwnd && !NativeMethods.IsIconic(_targetHwnd), 3000);
        heartbeat.Stop();
        heartbeat.Tick -= heartbeatHandler;
        AddCheck("existing_window_test_minimized_target_foregrounded", targetForeground,
            $"foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; target=0x{_targetHwnd.ToInt64():X}; iconic={NativeMethods.IsIconic(_targetHwnd)}");
        AddCheck("existing_window_test_ui_thread_responsive_during_activation",
            heartbeatTicks >= 3 && maxGapMs < 200.0,
            $"heartbeatTicks={heartbeatTicks}; maxGapMs={maxGapMs:0.#}; thresholdMs=200");
        AddCheck("existing_window_test_target_process_still_running", _targetProcess is { HasExited: false },
            "切换已有窗口不应重启验收目标进程");

        // Second wheel path: ShortcutLauncher must use the same existing-window lookup.
        await RestoreOriginalForegroundAsync();
        NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_MINIMIZE);
        await Task.Delay(350);
        var targetExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(targetExe) || !File.Exists(targetExe))
        {
            AddCheck("shortcut_existing_window_test_setup", false, $"当前进程路径不可用：{targetExe}");
        }
        else
        {
            var shortcut = new WheelShortcut { Name = "验收测试窗口", Target = targetExe };
            var launcher = new ShortcutLauncher(_activator);
            var shortcutResult = await launcher.LaunchAsync(shortcut);
            AddCheck(
                "shortcut_existing_window_switches_without_relaunch",
                shortcutResult.Outcome == ActivationOutcome.Switched &&
                shortcutResult.Method.StartsWith("window", StringComparison.Ordinal),
                $"outcome={shortcutResult.Outcome}; method={shortcutResult.Method}; message={shortcutResult.Message}");
            var shortcutForeground = await WaitUntilAsync(
                () => NativeMethods.GetForegroundWindow() == _targetHwnd && !NativeMethods.IsIconic(_targetHwnd), 3000);
            AddCheck("shortcut_existing_window_foregrounded", shortcutForeground,
                $"foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; target=0x{_targetHwnd.ToInt64():X}; iconic={NativeMethods.IsIconic(_targetHwnd)}");
        }
        await RestoreOriginalForegroundAsync();
    }

    private async Task RunVectorDirectionProbesAsync()
    {
        await RestoreOriginalForegroundAsync();
        var apps = _controller!.CurrentApps;
        var count = _wheelAppCount;
        var screenCenter = DpiHelper.GetPrimaryScreenCenterPx();
        var deadZonePx = _config.DeadZoneDip * DpiHelper.GetScaleForPoint(screenCenter);
        var probes = new List<int>();
        foreach (var candidate in new[] { 0, 2, 3, 5, 8, count - 1 })
        {
            if (candidate >= 0 && candidate < count && !probes.Contains(candidate))
                probes.Add(candidate);
        }

        var selectedCount = 0;
        var restoredCount = 0;
        var focusPreserved = true;
        foreach (var index in probes)
        {
            await MoveToNeutralPointAsync();
            var foregroundBefore = NativeMethods.GetForegroundWindow();
            var activationsBefore = _activationCount;
            await SendTriggerDownAsync();
            if (!await WaitForWheelShownAsync(3500))
            {
                AddCheck($"vector_probe_{index}_opens_wheel", false, "轮盘未出现");
                await AbortHeldTriggerAsync();
                continue;
            }
            await Task.Delay(70);
            var captureOrigin = await CaptureOriginAfterShowAsync();

            var sector = WheelMath.GetSector(index, count);
            await SlideDirectionAsync(sector.CenterDegrees, VectorMagnitude);
            var ok = await WaitForSelectionAsync(index, 900);
            var label = index == 0 ? "top" : (index == count - 1 ? "wrap_last" : $"index_{index}");
            AddCheck(
                $"vector_angle_selects_{label}",
                ok,
                $"expectedIndex={index}; actualIndex={_controller.SelectedIndex}; vector=({_controller.PointerVectorX},{_controller.PointerVectorY}); centerDeg={sector.CenterDegrees:0.0}; deadZonePx={deadZonePx:0.0}");
            if (ok)
                selectedCount++;

            await CancelShownWithEscapeAsync();
            var restored = await WaitUntilAsync(
                () => IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured && !_wheel!.IsVisible,
                700);
            if (restored)
                restoredCount++;
            if (_activationCount != activationsBefore || NativeMethods.GetForegroundWindow() != foregroundBefore)
                focusPreserved = false;
            await RestoreOriginalForegroundAsync();
        }

        AddCheck("multiple_vector_directions_highlight_correctly", selectedCount == probes.Count, $"{selectedCount}/{probes.Count} directions matched; probes={string.Join(",", probes)}");
        AddCheck("vector_probes_restore_cursor_each_time", restoredCount == probes.Count, $"{restoredCount}/{probes.Count} probes restored visible cursor at the original point");
        AddCheck("vector_probes_do_not_activate_or_steal_focus", focusPreserved, "每次 Esc 取消后无激活、前台窗口保持不变");
    }

    private async Task RunReverseVectorAsync()
    {
        await RestoreOriginalForegroundAsync();
        await MoveToNeutralPointAsync();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var count = _wheelAppCount;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("reverse_vector_opens_wheel", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(70);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);

        // Right vector first.
        for (var i = 0; i < 8; i++)
        {
            NativeTestInput.MoveRelative(55, 0);
            await Task.Delay(16);
        }
        await Task.Delay(90);
        var screenCenter = DpiHelper.GetPrimaryScreenCenterPx();
        var deadZonePx = _config.DeadZoneDip * DpiHelper.GetScaleForPoint(screenCenter);
        var expectedRight = WheelMath.GetSelectionIndex(400, 0, count, deadZonePx);
        var rightOk = await WaitForSelectionAsync(expectedRight, 900);
        var vectorRight = (_controller!.PointerVectorX, _controller.PointerVectorY);

        // Reverse long enough to replace the recent-motion window; the old cumulative
        // implementation would still be dominated by the earlier rightward travel here.
        for (var i = 0; i < 16; i++)
        {
            NativeTestInput.MoveRelative(-55, 0);
            await Task.Delay(16);
        }
        await Task.Delay(90);
        var expectedLeft = WheelMath.GetSelectionIndex(-400, 0, count, deadZonePx);
        var leftOk = await WaitForSelectionAsync(expectedLeft, 900);
        var vectorLeft = (_controller.PointerVectorX, _controller.PointerVectorY);
        AddCheck(
            "joystick_reverse_pull_updates_selection",
            rightOk && leftOk && expectedRight != expectedLeft,
            $"expectedRight={expectedRight}; gotRight={vectorRight}; actualAfterRightCheck=ok:{rightOk}; expectedLeft={expectedLeft}; gotLeft={vectorLeft}; okAfterReverse:{leftOk}");
        AddCheck(
            "reverse_vector_keeps_cursor_hidden_and_fixed",
            !IsCursorVisible() && CursorNear(captureOrigin),
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}");
        await CancelShownWithEscapeAsync();
        AddCheck(
            "reverse_vector_probe_restores_cursor",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured &&
            NativeMethods.GetForegroundWindow() == foregroundBefore,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}");
    }

    /// <summary>
    /// Joystick regression: a very long slide clamps at the wheel-sized rim instead of growing
    /// forever; stopping holds the current position; pulling back through the dead zone clears
    /// the highlight; pushing to a new direction selects it immediately; every rim direction is
    /// reachable while the cursor stays hidden and fixed.
    /// </summary>
    private async Task RunJoystickRegressionAsync()
    {
        await RestoreOriginalForegroundAsync();
        await MoveToNeutralPointAsync();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var activationsBefore = _activationCount;
        var count = _wheelAppCount;
        var scale = DpiHelper.GetScaleForPoint(DpiHelper.GetPrimaryScreenCenterPx());
        var deadZonePx = _config.DeadZoneDip * scale;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("joystick_regression_setup", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(70);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);

        var maxRadiusPx = _controller!.JoystickMaxRadiusPx;
        var expectedMaxRadiusPx = _config.WheelRadiusDip * scale;
        AddCheck(
            "joystick_starts_centered_with_wheel_radius_limit",
            _controller.SelectedIndex == -1 && _controller.PointerVectorX == 0 && _controller.PointerVectorY == 0 &&
            Math.Abs(maxRadiusPx - expectedMaxRadiusPx) <= 0.01 && maxRadiusPx > deadZonePx,
            $"selected={_controller.SelectedIndex}; position=({_controller.PointerVectorX},{_controller.PointerVectorY}); maxRadiusPx={maxRadiusPx:0.0}; expectedMaxRadiusPx={expectedMaxRadiusPx:0.0}; deadZonePx={deadZonePx:0.0}");

        // Push far beyond the rim: 60 × 50 px = 3000 px of relative movement.
        var expectedRight = WheelMath.GetSelectionIndex(maxRadiusPx, 0, count, deadZonePx);
        await SendMoveChunksAsync(50, 0, 60, 10);
        var rightOk = await WaitForSelectionAsync(expectedRight, 600);
        var vectorRight = (_controller.PointerVectorX, _controller.PointerVectorY);
        var rightMagnitude = VectorMagnitudePx();
        AddCheck(
            "joystick_long_right_slide_clamps_at_rim",
            rightOk && Math.Abs(rightMagnitude - maxRadiusPx) <= 2.5 && Math.Abs(_controller.PointerVectorY) <= 2 && rightMagnitude < 400,
            $"inputPath=3000px; expectedIndex={expectedRight}; actualIndex={_controller.SelectedIndex}; position={vectorRight}; magnitude={rightMagnitude:0.0}; maxRadiusPx={maxRadiusPx:0.0}");

        var holdX = _controller.PointerVectorX;
        var holdY = _controller.PointerVectorY;
        var holdSelected = _controller.SelectedIndex;
        await Task.Delay(320);
        AddCheck(
            "joystick_holds_position_when_still_without_auto_center",
            _controller.PointerVectorX == holdX && _controller.PointerVectorY == holdY &&
            _controller.SelectedIndex == holdSelected && Math.Abs(_controller.JoystickMagnitude - maxRadiusPx) <= 2.5,
            $"before=({holdX},{holdY}) after=({_controller.PointerVectorX},{_controller.PointerVectorY}) selectedBefore={holdSelected} selectedAfter={_controller.SelectedIndex}");

        // Pull the stick back to the centre using feedback on the actual reported position.
        await DriveJoystickToAsync(0, 0, 8);
        await Task.Delay(70);
        var cleared = await WaitForSelectionAsync(-1, 500);
        var centerMagnitude = VectorMagnitudePx();
        AddCheck(
            "joystick_pull_back_to_dead_zone_clears_highlight",
            cleared && centerMagnitude < deadZonePx && centerMagnitude <= 12,
            $"selected={_controller.SelectedIndex}; position=({_controller.PointerVectorX},{_controller.PointerVectorY}); magnitude={centerMagnitude:0.0}; deadZonePx={deadZonePx:0.0}");

        await DriveJoystickToAsync(-maxRadiusPx * 0.82, 0, 10);
        var leftX = _controller.PointerVectorX;
        var leftY = _controller.PointerVectorY;
        var expectedLeft = WheelMath.GetSelectionIndex(leftX, leftY, count, deadZonePx);
        var leftOk = expectedLeft >= 0 && await WaitForSelectionAsync(expectedLeft, 500);
        AddCheck(
            "joystick_push_opposite_direction_selects_new_sector",
            leftOk && expectedLeft != expectedRight,
            $"expectedIndex={expectedLeft}; actualIndex={_controller.SelectedIndex}; position=({leftX},{leftY}); rightIndex={expectedRight}");

        var directionCount = Math.Min(8, count);
        var matched = 0;
        var details = new List<string>();
        for (var i = 0; i < directionCount; i++)
        {
            var index = ((int)Math.Round(i * count / (double)directionCount)) % count;
            var sector = WheelMath.GetSector(index, count);
            var radians = sector.CenterDegrees * Math.PI / 180.0;
            var targetX = Math.Cos(radians) * maxRadiusPx * 0.80;
            var targetY = Math.Sin(radians) * maxRadiusPx * 0.80;
            await DriveJoystickToAsync(targetX, targetY, 10);
            var actualX = _controller.PointerVectorX;
            var actualY = _controller.PointerVectorY;
            var expected = WheelMath.GetSelectionIndex(targetX, targetY, count, deadZonePx);
            var ok = await WaitForSelectionAsync(expected, 400);
            if (ok)
                matched++;
            details.Add($"{sector.CenterDegrees:0.0}->{_controller.SelectedIndex}(want {expected}, stick=({actualX},{actualY}))");
        }
        AddCheck(
            "joystick_tracks_all_rim_directions_without_decay",
            matched == directionCount && Math.Sqrt(
                (double)_controller.PointerVectorX * _controller.PointerVectorX +
                (double)_controller.PointerVectorY * _controller.PointerVectorY) <= maxRadiusPx + 2.0,
            $"{matched}/{directionCount} rim directions matched; {string.Join("; ", details)}; finalPosition=({_controller.PointerVectorX},{_controller.PointerVectorY}); maxRadiusPx={maxRadiusPx:0.0}");
        AddCheck(
            "joystick_probe_keeps_cursor_hidden_fixed_and_focus_unchanged",
            !IsCursorVisible() && CursorNear(captureOrigin) && NativeMethods.GetForegroundWindow() == foregroundBefore && !_wheel!.IsWheelActive,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; wheelActive={_wheel!.IsWheelActive}");

        await CancelShownWithEscapeAsync();
        AddCheck(
            "joystick_probe_restores_cursor_without_activation",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured && _activationCount == activationsBefore,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; activationDelta={_activationCount - activationsBefore}");
    }

    /// <summary>Feedback-controlled relative moves to a desired bounded joystick position in px.</summary>
    private async Task DriveJoystickToAsync(double targetX, double targetY, int tolerancePx, int maxIterations = 140)
    {
        for (var i = 0; i < maxIterations; i++)
        {
            var remainingX = targetX - _controller!.PointerVectorX;
            var remainingY = targetY - _controller.PointerVectorY;
            var distance = Math.Sqrt(remainingX * remainingX + remainingY * remainingY);
            if (distance <= tolerancePx)
                break;
            var stepLength = Math.Min(distance, 30.0);
            var stepX = (int)Math.Round(remainingX / distance * stepLength);
            var stepY = (int)Math.Round(remainingY / distance * stepLength);
            if (stepX == 0 && stepY == 0)
            {
                if (Math.Abs(remainingX) >= Math.Abs(remainingY))
                    stepX = Math.Sign(remainingX);
                else
                    stepY = Math.Sign(remainingY);
            }
            NativeTestInput.MoveRelative(stepX, stepY);
            await Task.Delay(12);
        }
        await Task.Delay(50);
    }

    private async Task RunCenterOffsetProbesAsync()
    {
        await RestoreOriginalForegroundAsync();
        var screenCenter = DpiHelper.GetPrimaryScreenCenterPx();
        var screenWidth = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
        var screenHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
        var offsets = new[]
        {
            ("top_left", -(int)(screenWidth * 0.27), -(int)(screenHeight * 0.22)),
            ("bottom_right", (int)(screenWidth * 0.27), (int)(screenHeight * 0.20)),
        };

        foreach (var (label, offsetX, offsetY) in offsets)
        {
            var triggerPoint = new NativeMethods.NativePoint { X = screenCenter.X + offsetX, Y = screenCenter.Y + offsetY };
            NativeMethods.SetCursorPos(triggerPoint.X, triggerPoint.Y);
            await Task.Delay(120);
            NativeMethods.GetCursorPos(out var anchor);
            var foregroundBefore = NativeMethods.GetForegroundWindow();
            await SendTriggerDownAsync();
            if (!await WaitForWheelShownAsync(3500))
            {
                AddCheck($"offset_trigger_{label}_opens_centered_wheel", false, "轮盘未出现");
                await AbortHeldTriggerAsync();
                continue;
            }
        await Task.Delay(90);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);
            var centered = WheelWindowCenterMatches(screenCenter);
            var hidden = !IsCursorVisible() && CursorNear(captureOrigin) && IsPointerOverOwnProcess(captureOrigin);
            AddCheck(
                $"offset_trigger_{label}_still_centered_and_hidden",
                centered && hidden && !_wheel!.IsWheelActive && NativeMethods.GetForegroundWindow() == foregroundBefore,
                $"trigger={anchor.X},{anchor.Y}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; wheelCenter={_controller!.WheelCenterPx.X},{_controller.WheelCenterPx.Y}; screenCenter={screenCenter.X},{screenCenter.Y}; rectCenter={WheelRectCenterText()}; cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}");

            // Small slide followed by Esc cancel; cursor must return to this offset point.
            await SlideDirectionAsync(WheelMath.GetSector(0, _wheelAppCount).CenterDegrees, 140);
            await CancelShownWithEscapeAsync();
            AddCheck(
                $"offset_trigger_{label}_restores_cursor_and_focus",
                IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured &&
                !_wheel!.IsVisible && NativeMethods.GetForegroundWindow() == foregroundBefore,
                $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; before=0x{foregroundBefore.ToInt64():X}");
        }
    }

    /// <summary>ScreenCenter: left click cycles the two pages and clears the old selection.</summary>
    private async Task RunMultiWheelCycleAsync()
    {
        await RestoreOriginalForegroundAsync();
        await MoveToNeutralPointAsync();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var activationsBefore = _activationCount;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("multi_wheel_cycle_setup", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(70);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);
        var switchesBefore = CountLog("EVENT WHEEL_PAGE_SWITCH");
        var pageCount = _controller!.CurrentPageCount;
        var startPage = _controller.CurrentPageIndex;
        var taskbarCount = _controller.CurrentPageItems.Count;
        var probeIndex = Math.Min(2, taskbarCount - 1);
        await SlideDirectionAsync(WheelMath.GetSector(probeIndex, taskbarCount).CenterDegrees, 320);
        var selectedBeforeSwitch = await WaitForSelectionAsync(probeIndex, 900);
        AddCheck(
            "multi_wheel_cycle_setup_page_and_selection",
            pageCount == 2 && startPage == 0 && _controller.CurrentPageKind == WheelPageKind.TaskbarApps && selectedBeforeSwitch,
            $"pages={pageCount}; startPage={startPage}; kind={_controller.CurrentPageKind}; selected={_controller.SelectedIndex}; probe={probeIndex}");

        await PressLeftClickAsync();
        var switchedToShortcuts = await WaitUntilAsync(() => _controller.CurrentPageIndex == 1, 900);
        var shortcutItems = _controller.CurrentPageItems;
        AddCheck(
            "left_click_switches_to_shortcut_wheel_and_clears_selection",
            switchedToShortcuts && _controller.CurrentPageKind == WheelPageKind.Shortcuts &&
            _controller.CurrentPageTitle == "系统快捷方式" && shortcutItems.Count == WheelShortcuts.DefaultCount &&
            _controller.SelectedIndex == -1 && _wheel!.WheelSelectedIndex == -1 &&
            CountLog("EVENT WHEEL_PAGE_SWITCH") == switchesBefore + 1,
            $"pageIndex={_controller.CurrentPageIndex}; kind={_controller.CurrentPageKind}; title={_controller.CurrentPageTitle}; items={shortcutItems.Count}; selected={_controller.SelectedIndex}; wheelSelected={_wheel!.WheelSelectedIndex}; switches={CountLog("EVENT WHEEL_PAGE_SWITCH") - switchesBefore}");
        AddCheck(
            "left_click_cycle_keeps_focus_cursor_hidden_and_no_activation",
            _activationCount == activationsBefore && !_wheel.IsWheelActive &&
            NativeMethods.GetForegroundWindow() == foregroundBefore &&
            !IsCursorVisible() && CursorNear(captureOrigin) && _controller.PointerCaptured,
            $"activationDelta={_activationCount - activationsBefore}; wheelActive={_wheel.IsWheelActive}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}");
        await Task.Delay(120);
        AddCheck(
            "shortcut_wheel_waits_in_dead_zone_after_switch",
            _controller.SelectedIndex == -1 && _controller.CurrentPageIndex == 1,
            $"selected={_controller.SelectedIndex}; vector=({_controller.PointerVectorX},{_controller.PointerVectorY})");

        await PressLeftClickAsync();
        var cycledBack = await WaitUntilAsync(() => _controller.CurrentPageIndex == 0, 900);
        AddCheck(
            "left_click_cycles_back_to_taskbar_wheel",
            cycledBack && _controller.CurrentPageKind == WheelPageKind.TaskbarApps &&
            _controller.CurrentPageTitle == "任务栏应用" && _controller.CurrentPageItems.Count == taskbarCount &&
            _controller.SelectedIndex == -1 &&
            CountLog("EVENT WHEEL_PAGE_SWITCH") == switchesBefore + 2,
            $"pageIndex={_controller.CurrentPageIndex}; kind={_controller.CurrentPageKind}; items={_controller.CurrentPageItems.Count}; selected={_controller.SelectedIndex}; switches={CountLog("EVENT WHEEL_PAGE_SWITCH") - switchesBefore}");

        await CancelShownWithEscapeAsync();
        AddCheck(
            "multi_wheel_cycle_restores_cursor_without_activation",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured &&
            _activationCount == activationsBefore && NativeMethods.GetForegroundWindow() == foregroundBefore,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; activationDelta={_activationCount - activationsBefore}");
    }

    /// <summary>Second wheel end-to-end: left click, vector-select "此电脑", release and clean up its window.</summary>
    private async Task RunShortcutWheelLaunchAsync()
    {
        await RestoreOriginalForegroundAsync();
        await MoveToNeutralPointAsync();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var activationsBefore = _activationCount;
        var existingExplorerWindows = GetExplorerCabinetWindows();
        var hadExistingExplorerWindows = existingExplorerWindows.Count > 0;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("shortcut_wheel_launch_setup", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(70);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);
        await PressLeftClickAsync();
        var switched = await WaitUntilAsync(() => _controller!.CurrentPageIndex == 1, 900);
        var items = _controller!.CurrentPageItems.ToList();
        var index = items.FindIndex(i => i.DisplayName == "此电脑");
        AddCheck(
            "shortcut_wheel_opened_by_left_click",
            switched && _controller.CurrentPageKind == WheelPageKind.Shortcuts && index >= 0,
            $"pageIndex={_controller.CurrentPageIndex}; kind={_controller.CurrentPageKind}; count={items.Count}; thisPcIndex={index}; names={string.Join(",", items.Select(i => i.DisplayName))}");
        if (index < 0)
        {
            await CancelShownWithEscapeAsync();
            return;
        }

        await SlideDirectionAsync(WheelMath.GetSector(index, items.Count).CenterDegrees, 320);
        var selected = await WaitForSelectionAsync(index, 1000);
        AddCheck(
            "shortcut_wheel_selects_system_entry_by_joystick_vector",
            selected && _wheel!.WheelSelectedIndex == index,
            $"expected={index}; actual={_controller.SelectedIndex}; wheelSelected={_wheel!.WheelSelectedIndex}; vector=({_controller.PointerVectorX},{_controller.PointerVectorY}); centerDeg={WheelMath.GetSector(index, items.Count).CenterDegrees:0.0}");
        AddCheck(
            "shortcut_wheel_before_release_keeps_pointer_hidden_focus_and_capture",
            !IsCursorVisible() && CursorNear(captureOrigin) && !_wheel.IsWheelActive &&
            NativeMethods.GetForegroundWindow() == foregroundBefore && _controller.PointerCaptured,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; wheelActive={_wheel.IsWheelActive}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}");

        await SendTriggerUpAsync();
        var activated = await WaitUntilAsync(() => _activationCount > activationsBefore, 4500);
        var result = _lastActivation;
        if (hadExistingExplorerWindows)
        {
            AddCheck(
                "shortcut_wheel_release_focuses_existing_window",
                activated && result is not null && result.Outcome == ActivationOutcome.Switched &&
                result.Method.StartsWith("window", StringComparison.Ordinal),
                $"existingExplorerWindows={existingExplorerWindows.Count}; activated={activated}; outcome={result?.Outcome}; method={result?.Method}; message={result?.Message}");
        }
        else
        {
            AddCheck(
                "shortcut_wheel_release_launches_system_shortcut",
                activated && result is not null && result.Outcome == ActivationOutcome.Launched && result.Method == "shortcut",
                $"activated={activated}; outcome={result?.Outcome}; method={result?.Method}; message={result?.Message}");
        }
        AddCheck(
            "shortcut_wheel_hidden_after_activation",
            !_wheel.IsVisible && !_controller.IsShowing,
            $"visible={_wheel.IsVisible}; showing={_controller.IsShowing}");
        AddCheck(
            "shortcut_activation_restores_cursor",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}");

        if (hadExistingExplorerWindows)
        {
            var focusedExisting = await WaitUntilAsync(
                () => existingExplorerWindows.Contains(NativeMethods.GetForegroundWindow()), 2500);
            AddCheck("shortcut_existing_window_brought_to_foreground", focusedExisting,
                $"foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; existingExplorerWindows={existingExplorerWindows.Count}");
            var duplicates = GetExplorerCabinetWindows().Where(h => !existingExplorerWindows.Contains(h)).ToList();
            AddCheck("shortcut_existing_window_did_not_open_duplicate", duplicates.Count == 0,
                $"newExplorerWindows={duplicates.Count}; target=此电脑");
            foreach (var handle in duplicates)
                PostClose(handle);
        }
        else
        {
            var opened = new List<IntPtr>();
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < 6500)
            {
                var now = GetExplorerCabinetWindows();
                opened = now.Where(h => !existingExplorerWindows.Contains(h)).ToList();
                if (opened.Count > 0)
                    break;
                await Task.Delay(150);
            }
            AddCheck("shortcut_launch_created_a_window", opened.Count > 0,
                $"newExplorerWindows={opened.Count}; target=此电脑");
            foreach (var handle in opened)
                PostClose(handle);
            await Task.Delay(500);
        }
        await RestoreOriginalForegroundAsync();
    }

    private async Task RunRightClickCancelAsync()
    {
        await RestoreOriginalForegroundAsync();
        await MoveToNeutralPointAsync();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var activationsBefore = _activationCount;
        var activationLogBefore = CountLog("EVENT ACTIVATE");
        var cancelsBefore = CountLog("EVENT CANCELLED");
        var capsBefore = IsCapsOn();

        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("right_click_cancel_setup_wheel_visible", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(70);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);

        var count = _controller!.CurrentApps.Count;
        var probeIndex = Math.Min(1, count - 1);
        await SlideDirectionAsync(WheelMath.GetSector(probeIndex, count).CenterDegrees, VectorMagnitude);
        await WaitForSelectionAsync(probeIndex, 900);
        AddCheck("right_click_cancel_setup_has_selection", _controller.SelectedIndex == probeIndex, $"selected={_controller.SelectedIndex}; probe={probeIndex}");

        var suppressedRightUpsBefore = _hook?.SuppressedRightUpCount ?? 0;
        // Mouse input is sent from a worker thread: sending it from the UI thread while its
        // low-level hook is installed can delay hook delivery by seconds on some runs.
        await Task.Run(() => NativeTestInput.RightButtonDown());
        var rightClickCanceled = await WaitUntilAsync(() => !_controller.IsShowing && !_wheel!.IsVisible, 1200);
        AddCheck(
            "right_click_cancels_open_wheel",
            rightClickCanceled && !_controller.IsShowing && !_wheel!.IsVisible && CountLog("EVENT CANCELLED") == cancelsBefore + 1,
            $"showing={_controller.IsShowing}; visible={_wheel!.IsVisible}; cancels={CountLog("EVENT CANCELLED") - cancelsBefore}");
        await Task.Run(() => NativeTestInput.RightButtonUp());
        await Task.Delay(80);
        AddCheck(
            "right_click_cancel_swallows_matching_button_up",
            _hook is not null && _hook.SuppressedRightUpCount == suppressedRightUpsBefore + 1,
            $"suppressedRightUps={(_hook?.SuppressedRightUpCount ?? 0) - suppressedRightUpsBefore}");
        if (!rightClickCanceled)
        {
            // Never release the trigger on a still-open wheel after a failed cancel assertion.
            NativeTestInput.KeyDown(VkEscape);
            await Task.Delay(50);
            NativeTestInput.KeyUp(VkEscape);
            await Task.Delay(80);
        }
        await SendTriggerUpAsync();
        await Task.Delay(280);

        AddCheck(
            "right_click_cancel_does_not_activate",
            _activationCount == activationsBefore && CountLog("EVENT ACTIVATE") == activationLogBefore,
            $"activationCount={_activationCount - activationsBefore}");
        AddCheck(
            "right_click_cancel_restores_cursor_focus_and_caps",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured &&
            NativeMethods.GetForegroundWindow() == foregroundBefore && IsCapsOn() == capsBefore,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; caps={IsCapsOn()}");
    }

    private async Task RunEscapeCancelAsync()
    {
        await RestoreOriginalForegroundAsync();
        await MoveToNeutralPointAsync();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var activationsBefore = _activationCount;
        var cancelsBefore = CountLog("EVENT CANCELLED");
        var capsBefore = IsCapsOn();

        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("escape_cancel_setup_wheel_visible", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(70);
        var captureOrigin = await CaptureOriginAfterShowAsync();

        var count = _controller!.CurrentApps.Count;
        var probeIndex = Math.Min(2, count - 1);
        await SlideDirectionAsync(WheelMath.GetSector(probeIndex, count).CenterDegrees, VectorMagnitude);
        await WaitForSelectionAsync(probeIndex, 900);
        AddCheck("escape_cancel_setup_has_selection", _controller.SelectedIndex == probeIndex, $"selected={_controller.SelectedIndex}; probe={probeIndex}");

        NativeTestInput.KeyDown(VkEscape);
        await WaitUntilAsync(() => !_controller.IsShowing && !_wheel!.IsVisible, 1000);
        AddCheck(
            "escape_cancels_open_wheel",
            !_controller.IsShowing && !_wheel!.IsVisible && CountLog("EVENT CANCELLED") == cancelsBefore + 1,
            $"showing={_controller.IsShowing}; visible={_wheel!.IsVisible}; cancels={CountLog("EVENT CANCELLED") - cancelsBefore}");
        NativeTestInput.KeyUp(VkEscape);
        await Task.Delay(80);
        await SendTriggerUpAsync();
        await Task.Delay(280);

        AddCheck(
            "escape_cancel_does_not_activate_or_steal_focus",
            _activationCount == activationsBefore &&
            NativeMethods.GetForegroundWindow() == foregroundBefore &&
            IsCapsOn() == capsBefore,
            $"activationCount={_activationCount - activationsBefore}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}; caps={IsCapsOn()}");
        AddCheck(
            "escape_cancel_restores_cursor",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}");
    }

    private async Task RunDeadZoneReleaseAsync()
    {
        await RestoreOriginalForegroundAsync();
        await MoveToNeutralPointAsync();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var activationsBefore = _activationCount;
        var confirmCancelsBefore = CountLog("EVENT CONFIRM_CANCELLED");

        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("dead_zone_release_setup_wheel_visible", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(80);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        AddCheck("dead_zone_release_selection_stays_empty", _controller!.SelectedIndex == -1, $"selected={_controller.SelectedIndex}; vector=({_controller.PointerVectorX},{_controller.PointerVectorY})");

        await SendTriggerUpAsync();
        await Task.Delay(350);
        AddCheck(
            "releasing_in_dead_zone_cancels_without_launch",
            !_controller.IsShowing && !_wheel!.IsVisible && _activationCount == activationsBefore &&
            CountLog("EVENT CONFIRM_CANCELLED") == confirmCancelsBefore + 1 &&
            NativeMethods.GetForegroundWindow() == foregroundBefore,
            $"showing={_controller.IsShowing}; visible={_wheel!.IsVisible}; activationDelta={_activationCount - activationsBefore}; confirmCancels={CountLog("EVENT CONFIRM_CANCELLED") - confirmCancelsBefore}");
        AddCheck(
            "dead_zone_release_restores_cursor",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}");
    }

    private async Task RunPendingCancelAsync()
    {
        var shownBefore = CountLog("EVENT WHEEL_WINDOW_SHOWN");
        var cancelsBefore = CountLog("EVENT CANCELLED");
        var activationsBefore = _activationCount;
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var capsBefore = IsCapsOn();
        NativeMethods.GetCursorPos(out var anchor);

        PressTriggerKey();
        _triggerDown = true;
        // Send the right click from a worker thread so the 80 ms timing does not depend on
        // the UI dispatcher getting a continuation on time (the wheel threshold is 320 ms).
        var sender = Task.Run(async () =>
        {
            await Task.Delay(80);
            NativeTestInput.RightButtonDown();
            await Task.Delay(70);
            NativeTestInput.RightButtonUp();
        });
        await sender;
        await WaitUntilAsync(() => CountLog("EVENT CANCELLED") > cancelsBefore, 900);
        await Task.Delay(150);
        AddCheck(
            "right_click_before_threshold_cancels_pending",
            !_controller!.IsShowing && !_wheel!.IsVisible && CountLog("EVENT CANCELLED") == cancelsBefore + 1 &&
            !_controller.PointerCaptured && IsCursorVisible(),
            $"showing={_controller.IsShowing}; cancels={CountLog("EVENT CANCELLED") - cancelsBefore}; thresholdMs={_config.HoldThresholdMs}; cursorVisible={IsCursorVisible()}");
        await SendTriggerUpAsync();
        await Task.Delay(300);
        AddCheck(
            "pending_cancel_never_opens_wheel_or_replays_key",
            CountLog("EVENT WHEEL_WINDOW_SHOWN") == shownBefore && _activationCount == activationsBefore &&
            NativeMethods.GetForegroundWindow() == foregroundBefore && IsCapsOn() == capsBefore &&
            CursorNear(anchor) && IsCursorVisible(),
            $"wheelShownDelta={CountLog("EVENT WHEEL_WINDOW_SHOWN") - shownBefore}; activationDelta={_activationCount - activationsBefore}; caps={IsCapsOn()}; cursor={CursorPositionText()}");
    }

    private async Task RunExplorerLaunchAsync()
    {
        await RestoreOriginalForegroundAsync();
        var snapshot = await _taskbar!.RefreshAsync();
        var explorer = snapshot.Apps.FirstOrDefault(a =>
            string.Equals(a.AppId, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase) && !a.IsRunning);
        if (explorer is null)
        {
            _notes.Add("explorer_launch_skipped：当前任务栏没有处于未运行状态的资源管理器固定项。");
            return;
        }

        var existingExplorerWindows = GetExplorerCabinetWindows();
        await MoveToNeutralPointAsync();
        var activationsBefore = _activationCount;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("pinned_not_running_launch_setup", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(70);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        var apps = _controller!.CurrentApps.ToList();
        var index = apps.FindIndex(a => string.Equals(a.AppId, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase));
        AddCheck("pinned_not_running_app_present_in_wheel", index >= 0, $"index={index}; names={string.Join(",", apps.Select(a => a.DisplayName))}");
        if (index < 0)
        {
            await AbortHeldTriggerAsync();
            return;
        }

        await SlideDirectionAsync(WheelMath.GetSector(index, apps.Count).CenterDegrees, VectorMagnitude);
        var selected = await WaitForSelectionAsync(index, 900);
        AddCheck(
            "pinned_not_running_app_selectable_by_angle",
            selected,
            $"expected={index}; actual={_controller.SelectedIndex}; vector=({_controller.PointerVectorX},{_controller.PointerVectorY})");
        if (!selected)
        {
            await AbortHeldTriggerAsync();
            return;
        }

        await SendTriggerUpAsync();
        var activated = await WaitUntilAsync(() => _activationCount > activationsBefore, 4500);
        var result = _lastActivation;
        AddCheck(
            "release_launches_pinned_app_that_is_not_running",
            activated && result is not null && result.Outcome == ActivationOutcome.Launched && result.Method == "explorer",
            $"activated={activated}; outcome={result?.Outcome}; method={result?.Method}; message={result?.Message}");

        var opened = new List<IntPtr>();
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < 6500)
        {
            var now = GetExplorerCabinetWindows();
            opened = now.Where(h => !existingExplorerWindows.Contains(h)).ToList();
            if (opened.Count > 0)
                break;
            await Task.Delay(150);
        }
        AddCheck("launched_pinned_app_created_a_window", opened.Count > 0, $"newExplorerWindows={opened.Count}");
        AddCheck(
            "launch_confirmation_restores_cursor",
            IsCursorVisible() && CursorNear(captureOrigin) && !_controller.PointerCaptured,
            $"cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}");

        foreach (var handle in opened)
            PostClose(handle);
        await Task.Delay(450);
        await RestoreOriginalForegroundAsync();
    }

    /// <summary>Verifies the optional legacy CursorFollow mode still works after the refactor.</summary>
    private async Task RunCursorFollowCompatibilityAsync()
    {
        await RestoreOriginalForegroundAsync();
        var followConfig = _config.Clone().Sanitize();
        followConfig.WheelMode = WheelModes.CursorFollow;
        _controller!.ApplyConfig(followConfig);
        await Task.Delay(120);
        AddCheck(
            "cursor_follow_mode_can_be_applied",
            _controller.Config.WheelMode == WheelModes.CursorFollow && !_controller.IsScreenCenterMode && !_controller.PointerCaptured,
            $"config.WheelMode={_controller.Config.WheelMode}; screenCenter={_controller.IsScreenCenterMode}");

        var screenCenter = DpiHelper.GetPrimaryScreenCenterPx();
        var screenWidth = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
        var screenHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
        var triggerPoint = new NativeMethods.NativePoint
        {
            X = screenCenter.X - (int)(screenWidth * 0.20),
            Y = screenCenter.Y - (int)(screenHeight * 0.15),
        };
        NativeMethods.SetCursorPos(triggerPoint.X, triggerPoint.Y);
        await Task.Delay(120);
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var activationsBefore = _activationCount;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("cursor_follow_wheel_opens", false, "CursorFollow 轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(160);
        var wheelCenter = _controller.WheelCenterPx;
        var distanceFromScreenCenter = Math.Sqrt(
            Math.Pow(wheelCenter.X - screenCenter.X, 2) + Math.Pow(wheelCenter.Y - screenCenter.Y, 2));
        AddCheck(
            "cursor_follow_opens_at_cursor_and_keeps_pointer_visible",
            WheelWindowCenterMatches(wheelCenter) && distanceFromScreenCenter > 100 &&
            IsCursorVisible() && !_controller.PointerCaptured && !_wheel!.CursorHiddenByOverlay &&
            !_wheel.IsWheelActive && NativeMethods.GetForegroundWindow() == foregroundBefore,
            $"wheelCenter={wheelCenter.X},{wheelCenter.Y}; triggerPoint={triggerPoint.X},{triggerPoint.Y}; screenCenter={screenCenter.X},{screenCenter.Y}; rectCenter={WheelRectCenterText()}; cursorVisible={IsCursorVisible()}; pointerCaptured={_controller.PointerCaptured}; wheelActive={_wheel!.IsWheelActive}");

        var count = _controller.CurrentApps.Count;
        // Use the running self-test target rather than a user app that happens to sit at
        // angle 0 (it may be pinned/not running). The activation assertion below requires
        // an existing window to switch to.
        var index = _controller.CurrentApps.ToList().FindIndex(a =>
            string.Equals(a.AppId, _targetAppId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            AddCheck("cursor_follow_release_confirms_highlighted_target", false,
                $"验收目标不在当前圆盘：targetAppId={_targetAppId}");
            await CancelShownWithEscapeAsync();
            return;
        }
        await SlideDirectionAsync(WheelMath.GetSector(index, count).CenterDegrees, 300);
        var selected = await WaitForSelectionAsync(index, 1300);
        AddCheck(
            "cursor_follow_still_selects_by_cursor_direction",
            selected && _controller.SelectedIndex == index,
            $"expected={index}; actual={_controller.SelectedIndex}; cursor={CursorPositionText()}; pointerCaptured={_controller.PointerCaptured}");
        AddCheck(
            "cursor_follow_pointer_moves_visibly",
            IsCursorVisible() && !CursorEquals(triggerPoint),
            $"cursor={CursorPositionText()}; triggerPoint={triggerPoint.X},{triggerPoint.Y}; cursorVisible={IsCursorVisible()}");

        await PressLeftClickAsync();
        var switchedByLeftClick = await WaitUntilAsync(() => _controller.CurrentPageIndex == 1, 900);
        AddCheck(
            "cursor_follow_left_click_cycles_to_shortcut_wheel",
            switchedByLeftClick && _controller.CurrentPageKind == WheelPageKind.Shortcuts &&
            _wheel.IsVisible && IsCursorVisible() && !_controller.PointerCaptured &&
            NativeMethods.GetForegroundWindow() == foregroundBefore,
            $"pageIndex={_controller.CurrentPageIndex}; kind={_controller.CurrentPageKind}; visible={_wheel.IsVisible}; cursorVisible={IsCursorVisible()}; captured={_controller.PointerCaptured}; foreground=0x{NativeMethods.GetForegroundWindow().ToInt64():X}");
        await PressLeftClickAsync();
        var cycledBack = await WaitUntilAsync(() => _controller.CurrentPageIndex == 0, 900);
        var reselected = await WaitForSelectionAsync(index, 1300);
        AddCheck(
            "cursor_follow_left_click_cycles_back_and_reselects",
            cycledBack && reselected && _controller.CurrentPageKind == WheelPageKind.TaskbarApps &&
            _wheel.IsVisible && IsCursorVisible() && !_controller.PointerCaptured,
            $"pageIndex={_controller.CurrentPageIndex}; kind={_controller.CurrentPageKind}; selected={_controller.SelectedIndex}; expected={index}; cursor={CursorPositionText()}");
        if (!cycledBack || _controller.CurrentPageIndex != 0)
        {
            // Never let a failed cycle check release the trigger on the shortcut page.
            await CancelShownWithEscapeAsync();
            return;
        }

        await SendTriggerUpAsync();
        var activated = await WaitUntilAsync(() => _activationCount > activationsBefore, 4500);
        var result = _lastActivation;
        AddCheck(
            "cursor_follow_release_confirms_highlighted_target",
            activated && result is not null && result.Outcome == ActivationOutcome.Switched && result.Method.StartsWith("window", StringComparison.Ordinal),
            $"activated={activated}; outcome={result?.Outcome}; method={result?.Method}");
        AddCheck(
            "cursor_follow_wheel_hidden_after_release",
            !_wheel.IsVisible && !_controller.IsShowing && !_controller.PointerCaptured,
            $"visible={_wheel.IsVisible}; showing={_controller.IsShowing}; captured={_controller.PointerCaptured}");
        await RestoreOriginalForegroundAsync();
    }

    /// <summary>
    /// Exercises the two cleanup paths that are easy to miss in interactive use: changing the
    /// config while the wheel is showing, and disposing the controller (as the app does on exit)
    /// while the wheel is still showing. Both must restore the cursor to the captured point.
    /// </summary>
    private async Task RunConfigSwitchAndDisposeCleanupAsync()
    {
        await RestoreOriginalForegroundAsync();
        var restoredConfig = _config.Clone().Sanitize();
        _controller!.ApplyConfig(restoredConfig);
        await Task.Delay(120);

        await MoveToNeutralPointAsync();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var activationsBefore = _activationCount;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("config_switch_while_wheel_visible_setup", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(90);
        var captureOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);
        _controller.ApplyConfig(restoredConfig);
        await Task.Delay(240);
        AddCheck(
            "config_switch_while_wheel_visible_restores_cursor_without_activation",
            !_controller.IsShowing && !_wheel!.IsVisible && IsCursorVisible() && CursorNear(captureOrigin) &&
            !_controller.PointerCaptured && _activationCount == activationsBefore &&
            NativeMethods.GetForegroundWindow() == foregroundBefore,
            $"showing={_controller.IsShowing}; visible={_wheel!.IsVisible}; cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={captureOrigin.X},{captureOrigin.Y}; captured={_controller.PointerCaptured}; activationDelta={_activationCount - activationsBefore}");
        await SendTriggerUpAsync();
        await Task.Delay(160);

        await MoveToNeutralPointAsync();
        var foregroundBeforeDispose = NativeMethods.GetForegroundWindow();
        var activationsBeforeDispose = _activationCount;
        await SendTriggerDownAsync();
        if (!await WaitForWheelShownAsync(3500))
        {
            AddCheck("dispose_while_wheel_visible_setup", false, "轮盘未出现");
            await AbortHeldTriggerAsync();
            return;
        }
        await Task.Delay(90);
        var disposeOrigin = await CaptureOriginAfterShowAsync();
        await WaitUntilAsync(() => !IsCursorVisible(), 400);
        _controller.Dispose();
        _controller = null;
        await Task.Delay(200);
        AddCheck(
            "dispose_while_wheel_visible_restores_cursor_without_activation",
            !_wheel!.IsVisible && IsCursorVisible() && CursorNear(disposeOrigin) &&
            _activationCount == activationsBeforeDispose && NativeMethods.GetForegroundWindow() == foregroundBeforeDispose,
            $"visible={_wheel.IsVisible}; cursorVisible={IsCursorVisible()}; cursor={CursorPositionText()}; captureOrigin={disposeOrigin.X},{disposeOrigin.Y}; activationDelta={_activationCount - activationsBeforeDispose}");
        ReleaseTriggerKey();
        _triggerDown = false;
        await Task.Delay(160);
    }

    private async Task<NativeMethods.NativePoint> MoveToNeutralPointAsync()
    {
        var area = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                   ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var x = area.Left + area.Width / 2;
        var y = area.Top + area.Height / 2;
        NativeMethods.SetCursorPos(x, y);
        await Task.Delay(120);
        NativeMethods.GetCursorPos(out var point);
        return point;
    }

    private async Task<NativeMethods.NativePoint> CaptureOriginAfterShowAsync()
    {
        await WaitUntilAsync(() => _controller is not null && _controller.PointerCaptured, 800);
        if (_controller is null || !_controller.PointerCaptured)
            throw new InvalidOperationException("轮盘已显示但鼠标矢量捕获尚未开始。");
        return _controller.PointerCaptureOriginPx;
    }

    private static async Task SlideDirectionAsync(double angleDegrees, double magnitudePx)
    {
        var radians = angleDegrees * Math.PI / 180.0;
        var totalX = Math.Cos(radians) * magnitudePx;
        var totalY = Math.Sin(radians) * magnitudePx;
        var steps = Math.Max(1, (int)Math.Ceiling(magnitudePx / VectorChunk));
        var sentX = 0;
        var sentY = 0;
        for (var i = 0; i < steps; i++)
        {
            var targetX = (int)Math.Round(totalX * (i + 1) / steps);
            var targetY = (int)Math.Round(totalY * (i + 1) / steps);
            var dx = targetX - sentX;
            var dy = targetY - sentY;
            sentX = targetX;
            sentY = targetY;
            if (dx == 0 && dy == 0)
                continue;
            NativeTestInput.MoveRelative(dx, dy);
            await Task.Delay(22);
        }
        await Task.Delay(90);
    }

    private static async Task SendMoveChunksAsync(int dx, int dy, int repeats, int delayMs)
    {
        for (var i = 0; i < repeats; i++)
        {
            NativeTestInput.MoveRelative(dx, dy);
            await Task.Delay(delayMs);
        }
        await Task.Delay(50);
    }

    private async Task CancelShownWithEscapeAsync()
    {
        NativeTestInput.KeyDown(VkEscape);
        await Task.Delay(85);
        NativeTestInput.KeyUp(VkEscape);
        await Task.Delay(70);
        if (_triggerDown)
            await SendTriggerUpAsync();
        await Task.Delay(220);
    }

    private async Task SendTriggerDownAsync()
    {
        PressTriggerKey();
        _triggerDown = true;
        await Task.Delay(_config.HoldThresholdMs + 90);
    }

    private static async Task PressLeftClickAsync()
    {
        // Send button input from a worker thread: sending mouse input from the UI thread while
        // its own low-level hook is installed can delay hook delivery by seconds on some runs.
        await Task.Run(async () =>
        {
            NativeTestInput.LeftButtonDown();
            await Task.Delay(50);
            NativeTestInput.LeftButtonUp();
        });
        await Task.Delay(70);
    }

    private async Task SendTriggerUpAsync()
    {
        ReleaseTriggerKey();
        _triggerDown = false;
        await Task.Delay(70);
    }

    private void PressTriggerKey() => NativeTestInput.KeyDown(_triggerVk, _triggerExtended);
    private void ReleaseTriggerKey() => NativeTestInput.KeyUp(_triggerVk, _triggerExtended);

    private async Task AbortHeldTriggerAsync()
    {
        try
        {
            NativeTestInput.KeyDown(VkEscape);
            await Task.Delay(50);
            NativeTestInput.KeyUp(VkEscape);
            await Task.Delay(60);
            if (_triggerDown)
            {
                ReleaseTriggerKey();
                _triggerDown = false;
                await Task.Delay(130);
            }
        }
        catch (Exception ex)
        {
            _notes.Add("中止被按住的触发键时出错：" + ex.Message);
        }
    }

    private async Task<bool> WaitForWheelShownAsync(int timeoutMs)
    {
        return await WaitUntilAsync(() => _controller is not null && _wheel is not null && _controller.IsShowing && _wheel.IsVisible, timeoutMs);
    }

    private async Task<bool> WaitForSelectionAsync(int expected, int timeoutMs)
    {
        return await WaitUntilAsync(() => _controller is not null && _controller.SelectedIndex == expected, timeoutMs);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 20)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
                return true;
            await Task.Delay(pollMs);
        }
        return condition();
    }

    private double VectorMagnitudePx()
        => Math.Sqrt((double)_controller!.PointerVectorX * _controller.PointerVectorX +
                     (double)_controller.PointerVectorY * _controller.PointerVectorY);

    private static bool IsCursorVisible()
    {
        var info = new NativeMethods.CursorInfo { Size = Marshal.SizeOf<NativeMethods.CursorInfo>() };
        if (!NativeMethods.GetCursorInfo(ref info))
            return false;
        return (info.Flags & NativeMethods.CursorShowing) != 0;
    }

    private static bool CursorEquals(NativeMethods.NativePoint expected)
    {
        NativeMethods.GetCursorPos(out var current);
        return current.X == expected.X && current.Y == expected.Y;
    }

    /// <summary>
    /// After the hook releases the pointer, a real user nudge can move the cursor away again
    /// before an asynchronous assertion runs. Allow a few pixels only for post-release checks;
    /// hidden-capture checks still use exact CursorEquals.
    /// </summary>
    private static bool CursorNear(NativeMethods.NativePoint expected, int tolerancePx = 4)
    {
        NativeMethods.GetCursorPos(out var current);
        return Math.Abs(current.X - expected.X) <= tolerancePx && Math.Abs(current.Y - expected.Y) <= tolerancePx;
    }

    private static string CursorPositionText()
    {
        NativeMethods.GetCursorPos(out var current);
        return $"{current.X},{current.Y}";
    }

    private static bool IsPointerOverOwnProcess(NativeMethods.NativePoint point)
    {
        var hwnd = NativeMethods.WindowFromPoint(point);
        if (hwnd == IntPtr.Zero)
            return false;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    private bool WheelWindowCenterMatches(NativeMethods.NativePoint expectedCenter)
    {
        if (_wheel is null || _wheel.Handle == IntPtr.Zero)
            return false;
        if (!NativeMethods.GetWindowRect(_wheel.Handle, out var rect))
            return false;
        var centerX = (rect.Left + rect.Right) / 2.0;
        var centerY = (rect.Top + rect.Bottom) / 2.0;
        return Math.Abs(centerX - expectedCenter.X) <= 1.0 && Math.Abs(centerY - expectedCenter.Y) <= 1.0;
    }

    private string WheelRectCenterText()
    {
        if (_wheel is null || _wheel.Handle == IntPtr.Zero || !NativeMethods.GetWindowRect(_wheel.Handle, out var rect))
            return "n/a";
        return $"{(rect.Left + rect.Right) / 2.0:0.#},{(rect.Top + rect.Bottom) / 2.0:0.#} (rect={rect.Left},{rect.Top},{rect.Right},{rect.Bottom})";
    }

    private async Task RestoreOriginalForegroundAsync()
    {
        if (_originalForeground == IntPtr.Zero || !NativeMethods.IsWindow(_originalForeground))
            return;
        if (NativeMethods.GetForegroundWindow() == _originalForeground)
            return;
        await WindowActivator.ForceForegroundWindowAsync(_originalForeground);
        await Task.Delay(180);
    }

    private async Task RestoreUserStateAsync()
    {
        try
        {
            if (_triggerDown)
            {
                ReleaseTriggerKey();
                _triggerDown = false;
                await Task.Delay(120);
            }
            if (_capsLockTrigger && IsCapsOn() != _originalCapsOn)
            {
                NativeInput.ReplayShortTap(CapsLockOption());
                await Task.Delay(150);
            }
            if (_userCursorCaptured)
            {
                NativeMethods.SetCursorPos(_originalCursor.X, _originalCursor.Y);
                await Task.Delay(80);
            }
            if (!IsCursorVisible())
            {
                // The overlay has been closed by now; hiding it normally restores visibility.
                // This explicit arrow restore is a last-resort guard for aborted runs.
                var arrow = NativeMethods.LoadCursorW(IntPtr.Zero, NativeMethods.IdcArrow);
                if (arrow != IntPtr.Zero)
                    NativeMethods.SetCursor(arrow);
                await Task.Delay(80);
                if (!IsCursorVisible())
                    _notes.Add("光标可见性在清理后仍为隐藏，请检查运行环境。");
            }
            await RestoreOriginalForegroundAsync();
        }
        catch (Exception ex)
        {
            _notes.Add("恢复输入状态时出错：" + ex.Message);
        }
    }

    private async Task CleanupAsync()
    {
        if (_completed)
            return;
        _completed = true;
        try
        {
            if ((_triggerDown || _controller?.IsShowing == true) && _hook is not null)
            {
                // Cancel while the trigger is still held so cleanup can never confirm an item.
                NativeTestInput.KeyDown(VkEscape);
                await Task.Delay(60);
                NativeTestInput.KeyUp(VkEscape);
                await Task.Delay(70);
            }
            if (_triggerDown)
            {
                ReleaseTriggerKey();
                _triggerDown = false;
                await Task.Delay(130);
            }
        }
        catch (Exception ex)
        {
            _notes.Add("清理输入状态时出错：" + ex.Message);
        }

        try { _controller?.Dispose(); } catch (Exception ex) { _notes.Add("释放控制器的提示：" + ex.Message); }
        try { _hook?.Dispose(); } catch (Exception ex) { _notes.Add("卸载钩子的提示：" + ex.Message); }
        try
        {
            if (_wheel is not null)
            {
                _wheel.HideWheel();
                _wheel.Close();
            }
        }
        catch (Exception ex)
        {
            _notes.Add("关闭轮盘窗口的提示：" + ex.Message);
        }
        _controller = null;
        _hook = null;
        _wheel = null;

        if (_targetProcess is not null)
        {
            try
            {
                if (!_targetProcess.HasExited)
                {
                    _targetProcess.CloseMainWindow();
                    if (!_targetProcess.WaitForExit(1800))
                        _targetProcess.Kill(entireProcessTree: true);
                }
                _targetProcess.Dispose();
            }
            catch (Exception ex)
            {
                _notes.Add("关闭验收测试窗口的提示：" + ex.Message);
            }
            _targetProcess = null;
        }
    }

    private SelfTestReport BuildReport()
    {
        return new SelfTestReport
        {
            Passed = _error is null && _checks.Count > 0 && _checks.All(c => c.Passed),
            StartedAt = _startedAt.ToString("O", CultureInfo.InvariantCulture),
            FinishedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Framework = RuntimeInformation.FrameworkDescription,
            OperatingSystem = RuntimeInformation.OSDescription,
            Config = _config.Clone(),
            TaskbarBaselineCount = _targetBaselineCount,
            TaskbarWheelCount = _wheelAppCount,
            TargetAppId = _targetAppId,
            TargetDisplayName = _targetDisplayName,
            Error = _error,
            Checks = [.. _checks],
            Notes = [.. _notes],
        };
    }

    private void AddCheck(string name, bool passed, string detail)
    {
        _checks.Add(new SelfTestCheck(name, passed, detail));
        Log.Info($"SELFTEST {(passed ? "PASS" : "FAIL")} {name}: {detail}");
    }

    private static int CountLog(string marker)
    {
        try
        {
            if (!File.Exists(AppPaths.LogPath))
                return 0;
            return File.ReadLines(AppPaths.LogPath).Count(line => line.Contains(marker, StringComparison.Ordinal));
        }
        catch
        {
            return 0;
        }
    }

    private static bool IsCapsOn()
        => (NativeMethods.GetKeyState(NativeMethods.VK_CAPITAL) & 0x0001) != 0;

    private static HotkeyOption CapsLockOption()
        => Hotkeys.Options.First(o => string.Equals(o.Id, "CapsLock", StringComparison.Ordinal));

    private int ParseIntArg(string name, int fallback)
    {
        for (var i = 0; i < _args.Length - 1; i++)
        {
            if (string.Equals(_args[i], name, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(_args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                return value;
        }
        return fallback;
    }

    private string ParseStringArg(string name, string fallback)
    {
        for (var i = 0; i < _args.Length - 1; i++)
        {
            if (string.Equals(_args[i], name, StringComparison.OrdinalIgnoreCase))
                return _args[i + 1].Trim();
        }
        return fallback;
    }

    private static List<IntPtr> GetExplorerCabinetWindows()
    {
        var result = new List<IntPtr>();
        NativeMethods.EnumWindows((handle, _) =>
        {
            if (!NativeMethods.IsWindowVisible(handle))
                return true;
            var builder = new StringBuilder(256);
            NativeMethods.GetClassNameW(handle, builder, builder.Capacity);
            if (builder.ToString() == "CabinetWClass")
                result.Add(handle);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static void PostClose(IntPtr handle)
    {
        NativeMethods.PostMessageW(handle, WmClose, IntPtr.Zero, IntPtr.Zero);
    }
}
