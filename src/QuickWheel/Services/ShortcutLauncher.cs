using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using QuickWheel.Core;

namespace QuickWheel.Services;

/// <summary>Launches one user-configured system shortcut through the normal shell.</summary>
internal sealed class ShortcutLauncher
{
    public Task<ActivationResult> LaunchAsync(WheelShortcut shortcut)
    {
        var name = string.IsNullOrWhiteSpace(shortcut.Name) ? "快捷方式" : shortcut.Name.Trim();
        try
        {
            var target = Environment.ExpandEnvironmentVariables((shortcut.Target ?? string.Empty).Trim());
            if (target.Length == 0)
                return Task.FromResult(new ActivationResult(ActivationOutcome.Failed, $"「{name}」没有设置启动目标。", "shortcut"));
            var arguments = Environment.ExpandEnvironmentVariables((shortcut.Arguments ?? string.Empty).Trim());
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    Arguments = arguments,
                    UseShellExecute = true,
                });
            }
            catch (Win32Exception) when (arguments.Length == 0 &&
                                         (target.Contains("://", StringComparison.Ordinal) || target.EndsWith(':')))
            {
                // Some URI handlers cannot be started directly from ProcessStartInfo; let Explorer
                // resolve the protocol (for example ms-settings:).
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = target,
                    UseShellExecute = true,
                });
            }
            Log.Info($"已启动系统快捷方式「{name}」（shortcut）：{target} {arguments}".TrimEnd());
            return Task.FromResult(new ActivationResult(ActivationOutcome.Launched, $"已启动「{name}」", "shortcut"));
        }
        catch (Exception ex)
        {
            Log.Warn($"启动系统快捷方式「{name}」失败：{ex.Message}");
            return Task.FromResult(new ActivationResult(ActivationOutcome.Failed, $"启动「{name}」失败：{ex.Message}", "shortcut"));
        }
    }
}
