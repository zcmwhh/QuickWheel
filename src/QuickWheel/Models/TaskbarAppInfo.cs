using System;
using System.Collections.Generic;

namespace QuickWheel.Models;

internal sealed class TaskbarAppInfo
{
    public string AppId { get; init; } = string.Empty;
    public string RawName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsPinned { get; init; }
    public bool IsRunning { get; init; }
    public int WindowCount { get; init; }
    public string? ExecutablePath { get; init; }
    public string? ShortcutPath { get; init; }
    public byte[]? IconPng { get; init; }
    public string IconSource { get; init; } = string.Empty;
    public bool IsPathStyleAppId { get; init; }
}

internal sealed record TaskbarSnapshot(
    IReadOnlyList<TaskbarAppInfo> Apps,
    DateTimeOffset CapturedAt,
    string? Error,
    bool FromCache);
