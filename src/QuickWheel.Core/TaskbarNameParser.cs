using System.Text.RegularExpressions;

namespace QuickWheel.Core;

public sealed record ParsedTaskbarName(
    string DisplayName,
    bool IsPinned,
    bool IsRunning,
    int WindowCount,
    string RawName);

/// <summary>
/// Windows 11 exposes taskbar state as localized text appended to the button's UI Automation
/// name, for example "微信 - 1 个运行窗口 已固定" or "File Explorer 已固定".
/// The parser strips those status suffixes while keeping the app's own name.
/// </summary>
public static class TaskbarNameParser
{
    private static readonly Regex PinnedSuffix = new(
        @"\s*(?:已固定到任务栏|已固定到工作列|固定到任务栏|固定到工作列|已固定|已釘選|已钉选|Pinned)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex RunningSuffix = new(
        @"\s*[-–—·:：]\s*(?<count>\d+)\s*(?:个运行窗口|個執行中視窗|个运行中的窗口|个正在运行的窗口|running\s+windows?|running\s+window\(s\)|windows?\s+running|open\s+windows?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static ParsedTaskbarName Parse(string? accessibleName)
    {
        var raw = (accessibleName ?? string.Empty).Trim();
        if (raw.Length == 0)
            return new ParsedTaskbarName("任务栏应用", false, false, 0, raw);

        var work = raw;
        var isPinned = false;
        var pinMatch = PinnedSuffix.Match(work);
        if (pinMatch.Success)
        {
            isPinned = true;
            work = work[..pinMatch.Index].TrimEnd(' ', '\t', '-', '–', '—', '·', ':', '：');
        }

        var isRunning = false;
        var windowCount = 0;
        var runMatch = RunningSuffix.Match(work);
        if (runMatch.Success)
        {
            isRunning = true;
            if (!int.TryParse(runMatch.Groups["count"].Value, out windowCount) || windowCount < 0)
                windowCount = 0;
            work = work[..runMatch.Index].TrimEnd(' ', '\t', '-', '–', '—', '·', ':', '：');
        }

        // Some future/alternate shell builds may place the pinned marker after the running marker.
        // Try one more time for robustness.
        if (!isPinned)
        {
            pinMatch = PinnedSuffix.Match(work);
            if (pinMatch.Success)
            {
                isPinned = true;
                work = work[..pinMatch.Index].TrimEnd(' ', '\t', '-', '–', '—', '·', ':', '：');
            }
        }

        if (work.Length == 0)
            work = raw;

        return new ParsedTaskbarName(work, isPinned, isRunning, windowCount, raw);
    }
}
