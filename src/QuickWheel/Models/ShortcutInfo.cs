namespace QuickWheel.Models;

internal sealed record ShortcutInfo(
    string ShortcutPath,
    string TargetPath,
    string Arguments,
    string WorkingDirectory,
    string IconLocation,
    string Description,
    string AppUserModelId);
