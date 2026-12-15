using System.Text;
using System.Text.RegularExpressions;

namespace DshWslTray;

internal static partial class Log
{
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static string _logDirectory = "";
    private static string _logFile = "";

    public static string LogDirectory => _logDirectory;
    public static string LogFile => _logFile;

    public static void Initialize(string appDataDirectory)
    {
        _logDirectory = Path.Combine(appDataDirectory, "logs");
        _logFile = Path.Combine(_logDirectory, "tray.log");
        Directory.CreateDirectory(_logDirectory);
        try
        {
            var file = new FileInfo(_logFile);
            if (file.Exists && file.Length > 2 * 1024 * 1024)
            {
                File.Move(_logFile, _logFile + ".1", overwrite: true);
            }
        }
        catch
        {
            // Logging must never prevent the tray from starting.
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        return TokenRegex().Replace(text, "$1***");
    }

    private static void Write(string level, string message)
    {
        if (string.IsNullOrEmpty(_logFile))
        {
            return;
        }
        lock (Gate)
        {
            try
            {
                var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {Redact(message)}{Environment.NewLine}";
                File.AppendAllText(_logFile, line, Utf8NoBom);
            }
            catch
            {
                // Ignore log write failures (disk full, permissions, etc.).
            }
        }
    }

    [GeneratedRegex(@"(?i)([?&]token=)[^&\s""'<>]+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
