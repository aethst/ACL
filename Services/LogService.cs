using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace ACL.Services;

public sealed record LogEntry(DateTime Time, string Level, string Message)
{
    public string Text => $"[{Time:HH:mm:ss}] {Message}";
    public string ColorKey => Level switch
    {
        "ERR" => "ErrorBrush",
        "WARN" => "TertiaryBrush",
        "OK" => "PrimaryBrush",
        _ => "OnSurfaceVariantBrush"
    };
}

/// <summary>Global, UI-thread-safe log buffer shared by all pages.</summary>
public static class LogService
{
    private const int MaxEntries = 600;
    private static readonly Dispatcher Ui = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

    public static ObservableCollection<LogEntry> Entries { get; } = new();

    public static event Action<LogEntry>? EntryAdded;

    public static void Log(string message) => Add("INFO", message);
    public static void Ok(string message) => Add("OK", message);
    public static void Warn(string message) => Add("WARN", message);
    public static void Error(string message) => Add("ERR", message);

    private static void Add(string level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, message);
        if (Ui.CheckAccess())
        {
            Append(entry);
        }
        else
        {
            Ui.BeginInvoke(() => Append(entry));
        }
    }

    private static void Append(LogEntry entry)
    {
        Entries.Add(entry);
        while (Entries.Count > MaxEntries) Entries.RemoveAt(0);
        EntryAdded?.Invoke(entry);
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "acl-launcher.log"),
                entry.Text + Environment.NewLine);
        }
        catch { /* logging must never crash the app */ }
    }
}
