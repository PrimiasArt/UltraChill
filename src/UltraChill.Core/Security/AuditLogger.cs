using System.Text;

namespace UltraChill.Core.Security;

/// <summary>
/// Thread-safe persistent audit logger for both incoming (host) and outgoing (controller) sessions.
/// </summary>
public static class AuditLogger
{
    private static readonly object _lock = new();

    public static string LogDirectory
    {
        get
        {
            string primary = Path.Combine(ConfigStore.DefaultDataDirectory, "logs");
            try
            {
                Directory.CreateDirectory(primary);
                return primary;
            }
            catch
            {
                string fallback = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "UltraChill",
                    "logs");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }
    }

    public static string CurrentLogFilePath =>
        Path.Combine(LogDirectory, $"audit-{DateTime.Now:yyyy-MM-dd}.log");

    public static event EventHandler<string>? EntryLogged;

    public static void Log(string direction, string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{direction}] {message}";
        lock (_lock)
        {
            try
            {
                File.AppendAllText(CurrentLogFilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Ignore disk write errors to avoid disrupting active sessions
            }
        }
        EntryLogged?.Invoke(null, line);
    }

    public static List<string> ReadRecentEntries(int maxLines = 100)
    {
        string path = CurrentLogFilePath;
        if (!File.Exists(path))
            return [];

        lock (_lock)
        {
            try
            {
                var lines = File.ReadAllLines(path, Encoding.UTF8);
                return lines.Length <= maxLines
                    ? lines.ToList()
                    : lines.Skip(lines.Length - maxLines).ToList();
            }
            catch
            {
                return [];
            }
        }
    }
}
