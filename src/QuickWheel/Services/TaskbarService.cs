using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Interop.UIAutomationClient;
using QuickWheel.Core;
using QuickWheel.Models;
using QuickWheel.Native;

namespace QuickWheel.Services;

/// <summary>
/// Reads the primary taskbar's app buttons through UI Automation. On Windows 11 these
/// buttons carry an AutomationId of "Appid: ..." and appear in pinned + running order.
/// Every refresh resolves fresh metadata; a failed refresh falls back to the last good list.
/// </summary>
internal sealed class TaskbarService
{
    private readonly AppResolver _resolver;
    private readonly object _gate = new();
    private Task<TaskbarSnapshot>? _inflight;
    private TaskbarSnapshot? _lastGood;

    public TaskbarService(AppResolver resolver)
    {
        _resolver = resolver;
    }

    public TaskbarSnapshot? LastGood => _lastGood;

    public Task<TaskbarSnapshot> RefreshAsync()
    {
        lock (_gate)
        {
            if (_inflight is null || _inflight.IsCompleted)
            {
                _inflight = Task.Run(CollectSafely);
            }
            return _inflight;
        }
    }

    private TaskbarSnapshot CollectSafely()
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var apps = Collect();
            var snapshot = new TaskbarSnapshot(apps, DateTimeOffset.Now, null, FromCache: false);
            _lastGood = snapshot;
            Log.Info($"任务栏读取完成：{apps.Count} 个应用，耗时 {stopwatch.ElapsedMilliseconds} ms；" +
                     string.Join(" | ", apps.Select(a => $"{a.DisplayName} [{(a.IsRunning ? "运行" : "固定")}{(a.IsPinned ? "+固定" : "")}]")));
            return snapshot;
        }
        catch (Exception ex)
        {
            Log.Error("读取任务栏应用失败", ex);
            var cached = _lastGood;
            if (cached is not null)
                return new TaskbarSnapshot(cached.Apps, cached.CapturedAt, ex.Message, FromCache: true);
            return new TaskbarSnapshot([], DateTimeOffset.Now, ex.Message, FromCache: false);
        }
    }

    private List<TaskbarAppInfo> Collect()
    {
        var debug = string.Equals(Environment.GetEnvironmentVariable("QUICKWHEEL_DEBUG_UIA"), "1", StringComparison.Ordinal);
        if (debug)
            Log.Info($"UIA_DEBUG framework={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} 64bit={Environment.Is64BitProcess} process={Environment.ProcessPath}");
        var shell = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (shell == IntPtr.Zero)
            throw new InvalidOperationException("没有找到 Windows 任务栏窗口（Shell_TrayWnd）。");

        IUIAutomation? automation = null;
        IUIAutomationElement? root = null;
        IUIAutomationElementArray? all = null;
        IUIAutomationCondition? condition = null;
        try
        {
            automation = new CUIAutomation();
            root = automation.ElementFromHandle(shell);
            if (root is null)
                throw new InvalidOperationException("无法从任务栏窗口取得 UI Automation 根元素。");
            condition = automation.CreateTrueCondition();
            if (debug)
            {
                try
                {
                    Log.Info($"UIA_DEBUG root class='{root.CurrentClassName}' name='{root.CurrentName}' type={root.CurrentControlType}");
                    var debugChildren = root.FindAll(TreeScope.TreeScope_Children, condition);
                    Log.Info($"UIA_DEBUG children={debugChildren?.Length}");
                    if (debugChildren is not null)
                        Marshal.ReleaseComObject(debugChildren);
                }
                catch (Exception dbgEx)
                {
                    Log.Info("UIA_DEBUG root query failed: " + dbgEx);
                }
            }
            all = root.FindAll(TreeScope.TreeScope_Descendants, condition);
            if (all is null)
                throw new InvalidOperationException("未能读取任务栏的元素列表。");
            if (debug)
                Log.Info($"UIA_DEBUG descendants={all.Length}");
            var raw = new List<(string AppId, string Name)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < all.Length; i++)
            {
                IUIAutomationElement? element = null;
                try
                {
                    element = all.GetElement(i);
                    var automationId = element.CurrentAutomationId;
                    if (string.IsNullOrEmpty(automationId) ||
                        !automationId.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var appId = automationId[6..].Trim();
                    if (appId.Length == 0 || !seen.Add(appId))
                        continue;
                    raw.Add((appId, element.CurrentName ?? string.Empty));
                }
                catch (COMException)
                {
                    // A stale or custom button must not discard the rest of the list.
                }
                catch (InvalidOperationException)
                {
                    // The taskbar changed while we were reading it. Keep what we already got.
                }
                finally
                {
                    if (element is not null)
                        Marshal.ReleaseComObject(element);
                }
            }

            var result = new List<TaskbarAppInfo>(raw.Count);
            foreach (var (appId, name) in raw)
            {
                var parsed = TaskbarNameParser.Parse(name);
                try
                {
                    result.Add(_resolver.Resolve(appId, parsed));
                }
                catch (Exception ex)
                {
                    Log.Warn($"解析任务栏应用失败 '{appId}'：{ex.Message}");
                    result.Add(_resolver.CreateFallback(appId, parsed));
                }
            }

            return result;
        }
        finally
        {
            if (all is not null)
                Marshal.ReleaseComObject(all);
            if (condition is not null)
                Marshal.ReleaseComObject(condition);
            if (root is not null)
                Marshal.ReleaseComObject(root);
            if (automation is not null)
                Marshal.ReleaseComObject(automation);
        }
    }
}
