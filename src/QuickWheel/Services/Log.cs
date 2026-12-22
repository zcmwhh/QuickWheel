using System;
using System.IO;
using System.Text;
using QuickWheel.Core;

namespace QuickWheel.Services;

internal static class Log
{
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static string? _path;

    public static void Initialize(string logDirectory)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(logDirectory);
                _path = Path.Combine(logDirectory, "quickwheel.log");
                RotateIfNeeded(_path);
            }
            catch
            {
                // Logging is best-effort and must never block startup.
                _path = null;
            }
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex is null ? message : $"{message} :: {ex}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
        lock (Gate)
        {
            if (_path is null)
                return;
            try
            {
                RotateIfNeeded(_path);
                File.AppendAllText(_path, line, Utf8NoBom);
            }
            catch
            {
                // Never allow logging failures to break input handling.
            }
        }
    }

    /// <summary>
    /// Rotates at startup and while the app is running. One previous file (quickwheel.log.old)
    /// is kept; failures are swallowed so logging can never break input handling.
    /// </summary>
    private static void RotateIfNeeded(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && LogRotationPolicy.ShouldRotate(info.Length))
                File.Move(path, path + ".old", overwrite: true);
        }
        catch
        {
            // Best-effort: keep appending to the current file if rotation is blocked.
        }
    }
}
