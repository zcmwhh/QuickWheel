using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using QuickWheel.Core;
using QuickWheel.Models;
using QuickWheel.Native;
using QuickWheel.UI;

namespace QuickWheel.Services;

/// <summary>
/// Owns the hold-to-open state machine: trigger down -> long-press delay -> fresh taskbar
/// snapshot -> transparent wheel -> selection -> release to activate or cancel.
/// ScreenCenter uses a bounded virtual joystick accumulated from relative movement and hides
/// the pointer; CursorFollow keeps the original cursor-anchored/polled behavior.
/// </summary>
internal sealed class TriggerController : IDisposable
{
    private enum ControllerState
    {
        Idle,
        Pending,
        Showing,
    }

    private const int TaskbarReadTimeoutMs = 2400;
    private readonly Dispatcher _dispatcher;
    private readonly HotkeyHook _hook;
    private readonly TaskbarService _taskbar;
    private readonly WindowActivator _activator;
    private readonly ShortcutLauncher _shortcutLauncher;
    private readonly WheelWindow _wheelWindow;
    private readonly DispatcherTimer _selectionTimer;
    private AppConfig _config;
    private ControllerState _state;
    private int _generation;
    private int _showSequence;
    private CancellationTokenSource? _holdCancellation;
    private NativeMethods.NativePoint _anchorPx;
    private NativeMethods.NativePoint _wheelCenterPx;
    private double _dpiScale = 1.0;
    private IReadOnlyList<TaskbarAppInfo> _currentApps = Array.Empty<TaskbarAppInfo>();
    private IReadOnlyList<WheelPage> _currentPages = Array.Empty<WheelPage>();
    private int _currentPageIndex;
    private int _selectedIndex = -1;
    private JoystickVector _joystick = new(1.0);
    private bool _pointerCaptured;
    private NativeMethods.NativePoint _pointerCaptureOriginPx;
    private bool _disposed;

    public TriggerController(
        Dispatcher dispatcher,
        HotkeyHook hook,
        TaskbarService taskbar,
        WindowActivator activator,
        WheelWindow wheelWindow,
        AppConfig config)
    {
        _dispatcher = dispatcher;
        _hook = hook;
        _taskbar = taskbar;
        _activator = activator;
        _shortcutLauncher = new ShortcutLauncher(activator);
        _wheelWindow = wheelWindow;
        _config = config.Clone().Sanitize();
        _hook.SetTrigger(CurrentHotkeyOption());
        _hook.TriggerPressed += OnTriggerPressed;
        _hook.TriggerReleased += OnTriggerReleased;
        _hook.CancelRequested += OnCancelRequested;
        _hook.NextWheelRequested += OnNextWheelRequested;
        _hook.PointerMoved += OnPointerMoved;

        _selectionTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(12),
        };
        _selectionTimer.Tick += (_, _) =>
        {
            if (!IsScreenCenterMode)
                UpdateCursorSelection(logInitial: false);
        };
    }

    public event Action<ActivationResult>? ActivationCompleted;
    public AppConfig Config => _config.Clone();
    public bool IsShowing => _state == ControllerState.Showing;
    internal int SelectedIndex => _selectedIndex;
    internal IReadOnlyList<TaskbarAppInfo> CurrentApps => _currentApps;
    internal IReadOnlyList<WheelPage> CurrentPages => _currentPages;
    internal int CurrentPageIndex => _currentPageIndex;
    internal int CurrentPageCount => _currentPages.Count;
    internal string CurrentPageTitle => TryGetCurrentPage(out var page) ? page.Title : string.Empty;
    internal WheelPageKind? CurrentPageKind => TryGetCurrentPage(out var page) ? page.Kind : null;
    internal IReadOnlyList<WheelItem> CurrentPageItems => TryGetCurrentPage(out var page) ? page.Items : Array.Empty<WheelItem>();
    internal bool IsScreenCenterMode => string.Equals(_config.WheelMode, WheelModes.ScreenCenter, StringComparison.OrdinalIgnoreCase);
    internal bool PointerCaptured => _pointerCaptured;
    internal int PointerVectorX => (int)Math.Round(_joystick.X);
    internal int PointerVectorY => (int)Math.Round(_joystick.Y);
    internal double JoystickMaxRadiusPx => _joystick.MaxRadiusPx;
    internal double JoystickMagnitude => _joystick.Magnitude;
    internal NativeMethods.NativePoint WheelCenterPx => _wheelCenterPx;
    internal NativeMethods.NativePoint PointerCaptureOriginPx => _pointerCaptureOriginPx;

    public void Start()
    {
        _hook.Install();
        Log.Info($"EVENT HOOKS_INSTALLED keyboard={_hook.IsInstalled} framework={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
    }

    public void ApplyConfig(AppConfig config)
    {
        if (_disposed)
            return;
        if (_state != ControllerState.Idle)
        {
            var previous = _state;
            Interlocked.Increment(ref _generation);
            _hook.CancelCapture();
            HideCore();
            Log.Info($"EVENT CANCELLED reason=config-change phase={previous.ToString().ToUpperInvariant()}");
        }

        _config = config.Clone().Sanitize();
        _hook.SetTrigger(CurrentHotkeyOption());
        Log.Info($"EVENT CONFIG_APPLIED hotkey={_config.Hotkey} holdMs={_config.HoldThresholdMs} deadZone={_config.DeadZoneDip:0.#} radius={_config.WheelRadiusDip:0.#} mode={_config.WheelMode} shortcuts={_config.ShortcutWheelItems.Count}");
    }

    private HotkeyOption CurrentHotkeyOption()
        => Hotkeys.TryGet(_config.Hotkey, out var option) ? option : Hotkeys.Options[0];

    private bool TryGetCurrentPage(out WheelPage page)
    {
        if (_currentPageIndex >= 0 && _currentPageIndex < _currentPages.Count)
        {
            page = _currentPages[_currentPageIndex];
            return true;
        }
        page = null!;
        return false;
    }

    private void OnTriggerPressed()
    {
        if (_disposed || _state != ControllerState.Idle)
            return;
        var generation = Interlocked.Increment(ref _generation);
        _state = ControllerState.Pending;
        _holdCancellation?.Dispose();
        _holdCancellation = new CancellationTokenSource();
        var threshold = _config.HoldThresholdMs;
        Log.Info($"EVENT TRIGGER_DOWN gen={generation} hotkey={_config.Hotkey} thresholdMs={threshold}");
        _ = HoldDelayAsync(generation, threshold, _holdCancellation.Token);
    }

    private async Task HoldDelayAsync(int generation, int thresholdMs, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(thresholdMs, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            _ = _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => CompleteHold(generation)));
        }
        catch (TaskCanceledException)
        {
            // The dispatcher is shutting down.
        }
    }

    private void CompleteHold(int generation)
    {
        if (_disposed || _state != ControllerState.Pending || generation != Volatile.Read(ref _generation) || !_hook.Capturing)
            return;

        _state = ControllerState.Showing;
        _currentPageIndex = 0;
        _selectedIndex = -1;
        _anchorPx = GetCursorPosition();
        _wheelCenterPx = IsScreenCenterMode ? DpiHelper.GetPrimaryScreenCenterPx() : _anchorPx;
        _dpiScale = DpiHelper.GetScaleForPoint(_wheelCenterPx);
        var showSequence = ++_showSequence;
        Log.Info($"EVENT HOLD_REACHED gen={generation} triggerCursor={_anchorPx.X},{_anchorPx.Y} wheelCenter={_wheelCenterPx.X},{_wheelCenterPx.Y} dpi={_dpiScale:0.##} mode={_config.WheelMode}");
        _ = LoadAndShowAsync(generation, showSequence);
    }

    private async Task LoadAndShowAsync(int generation, int showSequence)
    {
        TaskbarSnapshot snapshot;
        try
        {
            var refresh = _taskbar.RefreshAsync();
            var completed = await Task.WhenAny(refresh, Task.Delay(TaskbarReadTimeoutMs)).ConfigureAwait(true);
            if (completed == refresh)
            {
                snapshot = await refresh.ConfigureAwait(true);
            }
            else
            {
                Log.Warn($"EVENT TASKBAR_TIMEOUT gen={generation} timeoutMs={TaskbarReadTimeoutMs}");
                snapshot = _taskbar.LastGood ?? new TaskbarSnapshot([], DateTimeOffset.Now, "读取任务栏超时", FromCache: true);
            }
        }
        catch (Exception ex)
        {
            Log.Error("读取任务栏时发生异常", ex);
            snapshot = _taskbar.LastGood ?? new TaskbarSnapshot([], DateTimeOffset.Now, ex.Message, FromCache: true);
        }

        if (_disposed || _state != ControllerState.Showing || generation != Volatile.Read(ref _generation) || showSequence != _showSequence)
        {
            Log.Info($"EVENT WHEEL_ABORT gen={generation} reason=released-or-cancelled-during-load");
            return;
        }

        _currentApps = snapshot.Apps;
        _currentPages = WheelPageFactory.Build(_currentApps, _config.ShortcutWheelItems);
        _currentPageIndex = 0;
        var page = _currentPages[0];
        WheelBackdropCapture backdrop;
        try
        {
            // Prepare the backdrop off the UI thread before the overlay is shown. Capture is
            // skipped (fallback gradient) when a game/video is foreground full-screen.
            backdrop = await _wheelWindow.PrepareBackdropAsync(_wheelCenterPx, _dpiScale, _config.WheelRadiusDip);
        }
        catch (Exception ex)
        {
            Log.Error("准备轮盘背景失败", ex);
            backdrop = new WheelBackdropCapture(null,
                _config.WheelRadiusDip + BackdropBlur.CaptureMarginDip, false, 0, ex.Message);
        }
        if (_disposed || _state != ControllerState.Showing || generation != Volatile.Read(ref _generation) || showSequence != _showSequence)
        {
            Log.Info($"EVENT WHEEL_ABORT gen={generation} reason=released-or-cancelled-during-backdrop");
            return;
        }
        try
        {
            _wheelWindow.ShowWheel(page, 0, _currentPages.Count, _wheelCenterPx, _dpiScale, _config.WheelRadiusDip, _config.DeadZoneDip, _config.WheelMode, backdrop);
            if (IsScreenCenterMode)
            {
                BeginPointerCapture();
                UpdateVectorSelection(logInitial: true);
            }
            else
            {
                _selectionTimer.Start();
                UpdateCursorSelection(logInitial: true);
            }
        }
        catch (Exception ex)
        {
            Log.Error("显示轮盘失败", ex);
            Interlocked.Increment(ref _generation);
            HideCore();
            Log.Info($"EVENT WHEEL_SHOW_FAILED gen={generation}");
            return;
        }

        Log.Info($"EVENT WHEEL_SHOWN gen={generation} mode={_config.WheelMode} pages={_currentPages.Count} page={page.Key} apps={_currentApps.Count} shortcuts={_config.ShortcutWheelItems.Count} fromCache={snapshot.FromCache} error={(snapshot.Error is null ? "none" : snapshot.Error.Replace(' ', '_'))}");
    }

    private void BeginPointerCapture()
    {
        _pointerCaptureOriginPx = GetCursorPosition();
        var maxRadiusPx = Math.Max(1.0, _config.WheelRadiusDip * _dpiScale);
        _joystick = new JoystickVector(maxRadiusPx);
        _pointerCaptured = true;
        _hook.StartPointerCapture(_pointerCaptureOriginPx);
        _wheelWindow.ShowCursorGuard(_pointerCaptureOriginPx);
        Log.Info($"EVENT POINTER_CAPTURE_START origin={_pointerCaptureOriginPx.X},{_pointerCaptureOriginPx.Y} joystickMaxRadiusPx={maxRadiusPx:0.0}");
    }

    private void EndPointerCapture()
    {
        if (!_pointerCaptured)
            return;
        _hook.StopPointerCapture();
        NativeMethods.SetCursorPos(_pointerCaptureOriginPx.X, _pointerCaptureOriginPx.Y);
        _wheelWindow.EndCursorCapture();
        Log.Info($"EVENT POINTER_CAPTURE_END origin={_pointerCaptureOriginPx.X},{_pointerCaptureOriginPx.Y} joystick={_joystick.X:0},{_joystick.Y:0} magnitude={_joystick.Magnitude:0}");
        _pointerCaptured = false;
        _joystick.Reset();
    }

    private void OnTriggerReleased()
    {
        if (_disposed)
            return;

        if (_state == ControllerState.Pending)
        {
            var generation = Volatile.Read(ref _generation);
            Interlocked.Increment(ref _generation);
            CancelHoldDelay();
            _state = ControllerState.Idle;
            Log.Info($"EVENT TRIGGER_SHORT_RELEASE gen={generation} action=replay-short-tap");
            try
            {
                NativeInput.ReplayShortTap(_hook.Trigger);
            }
            catch (Exception ex)
            {
                Log.Error("重放短按失败", ex);
            }
            return;
        }

        if (_state == ControllerState.Showing)
        {
            var generation = Volatile.Read(ref _generation);
            var selectedIndex = _selectedIndex;
            var page = TryGetCurrentPage(out var current) ? current : null;
            var pageIndex = _currentPageIndex;
            var pageKey = page?.Key ?? "none";
            var selectedItem = page is not null && selectedIndex >= 0 && selectedIndex < page.Items.Count
                ? page.Items[selectedIndex]
                : null;
            Interlocked.Increment(ref _generation);
            HideCore();
            var selectedName = selectedItem?.DisplayName ?? "(none)";
            Log.Info($"EVENT TRIGGER_RELEASE gen={generation} page={pageKey} pageIndex={pageIndex} selected={selectedIndex} name={selectedName.Replace(' ', '_')}");
            if (selectedItem is not null)
                _ = ActivateSelectedAsync(selectedItem, pageKey, generation);
            else
                Log.Info("EVENT CONFIRM_CANCELLED reason=no-selection");
        }
    }

    private void OnCancelRequested()
    {
        if (_disposed || _state == ControllerState.Idle)
            return;
        var generation = Volatile.Read(ref _generation);
        var phase = _state.ToString().ToUpperInvariant();
        Interlocked.Increment(ref _generation);
        _hook.CancelCapture();
        HideCore();
        Log.Info($"EVENT CANCELLED gen={generation} phase={phase} reason=esc-or-right-click");
    }

    private void OnNextWheelRequested()
    {
        if (_disposed || _state != ControllerState.Showing || _currentPages.Count == 0)
            return;
        var previous = _currentPageIndex;
        var next = WheelPageCycle.Next(previous, _currentPages.Count);
        if (next < 0)
            return;
        _currentPageIndex = next;
        _selectedIndex = -1;
        _joystick.Reset();
        var page = _currentPages[next];
        _wheelWindow.UpdatePage(page, next, _currentPages.Count);
        _wheelWindow.SetSelectedIndex(-1);
        Log.Info($"EVENT WHEEL_PAGE_SWITCH gen={Volatile.Read(ref _generation)} from={previous} to={next} count={_currentPages.Count} key={page.Key} title={page.Title.Replace(' ', '_')} trigger=left-click");
        if (IsScreenCenterMode)
            UpdateVectorSelection(logInitial: true);
        else
            UpdateCursorSelection(logInitial: true);
    }

    private void OnPointerMoved(int dx, int dy)
    {
        if (_disposed || !_pointerCaptured || _state != ControllerState.Showing || !IsScreenCenterMode)
            return;
        if (!_joystick.Add(dx, dy))
            return;
        UpdateVectorSelection(logInitial: false);
    }

    private void UpdateVectorSelection(bool logInitial)
    {
        if (_state != ControllerState.Showing)
            return;
        var count = CurrentPageItems.Count;
        var deadZonePx = _config.DeadZoneDip * _dpiScale;
        var vx = _joystick.X;
        var vy = _joystick.Y;
        var index = WheelMath.GetSelectionIndex(vx, vy, count, deadZonePx);
        ApplySelection(index, vx, vy, logInitial, "joystick");
    }

    private void UpdateCursorSelection(bool logInitial)
    {
        if (_state != ControllerState.Showing)
            return;
        var cursor = GetCursorPosition();
        var dx = (double)cursor.X - _anchorPx.X;
        var dy = (double)cursor.Y - _anchorPx.Y;
        var count = CurrentPageItems.Count;
        var deadZonePx = _config.DeadZoneDip * _dpiScale;
        var index = WheelMath.GetSelectionIndex(dx, dy, count, deadZonePx);
        ApplySelection(index, dx, dy, logInitial, "cursor");
    }

    private void ApplySelection(int index, double dx, double dy, bool logInitial, string source)
    {
        var items = CurrentPageItems;
        var count = items.Count;
        if (index == _selectedIndex)
        {
            if (logInitial)
            {
                var initialName = index >= 0 && index < count ? items[index].DisplayName : "(none)";
                Log.Info($"EVENT SELECTION gen={Volatile.Read(ref _generation)} mode={source} index={index} name={initialName.Replace(' ', '_')} dx={dx:0} dy={dy:0} initial");
            }
            return;
        }

        _selectedIndex = index;
        _wheelWindow.SetSelectedIndex(index);
        var name = index >= 0 && index < count ? items[index].DisplayName : "(none)";
        var angle = dx == 0 && dy == 0 ? 0 : WheelMath.NormalizeAngle(Math.Atan2(dy, dx) * 180.0 / Math.PI);
        Log.Info($"EVENT SELECTION gen={Volatile.Read(ref _generation)} mode={source} index={index} name={name.Replace(' ', '_')} dx={dx:0} dy={dy:0} angle={angle:0.0}");
    }

    private async Task ActivateSelectedAsync(WheelItem item, string pageKey, int generation)
    {
        ActivationResult result;
        try
        {
            if (item.App is not null)
                result = await _activator.ActivateAsync(item.App).ConfigureAwait(true);
            else if (item.Shortcut is not null)
                result = await _shortcutLauncher.LaunchAsync(item.Shortcut).ConfigureAwait(true);
            else
                result = new ActivationResult(ActivationOutcome.Failed, $"「{item.DisplayName}」没有可用的启动动作。", "none");
        }
        catch (Exception ex)
        {
            result = new ActivationResult(ActivationOutcome.Failed, $"启动「{item.DisplayName}」失败：{ex.Message}", "exception");
            Log.Error("启动所选项目时发生异常", ex);
        }

        Log.Info($"EVENT ACTIVATE gen={generation} page={pageKey} outcome={result.Outcome} method={result.Method} name={item.DisplayName.Replace(' ', '_')}");
        ActivationCompleted?.Invoke(result);
    }

    private void HideCore()
    {
        _state = ControllerState.Idle;
        CancelHoldDelay();
        _selectionTimer.Stop();
        _showSequence++;
        EndPointerCapture();
        _wheelWindow.HideWheel();
        _selectedIndex = -1;
        _currentApps = Array.Empty<TaskbarAppInfo>();
        _currentPages = Array.Empty<WheelPage>();
        _currentPageIndex = 0;
    }

    private void CancelHoldDelay()
    {
        var cancellation = _holdCancellation;
        _holdCancellation = null;
        if (cancellation is null)
            return;
        try
        {
            cancellation.Cancel();
        }
        catch
        {
            // Already disposed.
        }
        cancellation.Dispose();
    }

    private static NativeMethods.NativePoint GetCursorPosition()
    {
        NativeMethods.GetCursorPos(out var point);
        return point;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _hook.TriggerPressed -= OnTriggerPressed;
        _hook.TriggerReleased -= OnTriggerReleased;
        _hook.CancelRequested -= OnCancelRequested;
        _hook.NextWheelRequested -= OnNextWheelRequested;
        _hook.PointerMoved -= OnPointerMoved;
        _selectionTimer.Stop();
        CancelHoldDelay();
        EndPointerCapture();
        if (_wheelWindow.IsVisible)
            _wheelWindow.HideWheel();
    }
}
