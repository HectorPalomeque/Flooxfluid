using System.Text;
namespace Flooxfluid;
internal static class DebugLog
{
    private static readonly object Gate = new();
    private static bool started;
    public static bool Diagnostic { get; set; }
    public static string LogDirectory => Path.Combine(SettingsStore.DirectoryPath, "Logs");
    public static string LatestLogPath => Path.Combine(LogDirectory, "latest.log");
    public static string SessionLogPath { get; private set; } = "";
    private const long Limit = 5 * 1024 * 1024;
    public static void Start(string[]? args = null)
    {
        lock (Gate)
        {
            if (started) return; started = true;
            if (!Diagnostic) return;
            try
            {
                Directory.CreateDirectory(LogDirectory);
                SessionLogPath = Path.Combine(LogDirectory, $"Flooxfluid-{DateTime.Now:yyyyMMdd-HHmmss}-pid{Environment.ProcessId}.log");
                foreach (var old in new DirectoryInfo(LogDirectory).GetFiles("Flooxfluid-*.log*").OrderByDescending(f => f.LastWriteTimeUtc).Skip(9)) old.Delete();
                string header = $"Flooxfluid {typeof(DebugLog).Assembly.GetName().Version?.ToString(3)} diagnostics | {DateTimeOffset.Now:O} | PID {Environment.ProcessId}\n";
                File.WriteAllText(SessionLogPath, header); File.WriteAllText(LatestLogPath, header);
            }
            catch { }
        }
    }
    public static void Write(string component, string message) { if (Diagnostic) Append(component, message); }
    public static void Warning(string component, string message) => Append(component, message);
    public static void Exception(string component, Exception ex) => Append(component, ex.ToString());
    private static void Append(string component, string message)
    {
        Start();
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                string line = $"{DateTimeOffset.Now:O} [{component}] {message}\n";
                if (Diagnostic && SessionLogPath.Length > 0) AppendBounded(SessionLogPath, line);
                AppendBounded(Diagnostic ? LatestLogPath : Path.Combine(LogDirectory, "warnings.log"), line);
            }
        }
        catch { }
    }
    private static void AppendBounded(string path, string line)
    {
        if (File.Exists(path) && new FileInfo(path).Length >= Limit) File.Move(path, path + ".1", true);
        File.AppendAllText(path, line, Encoding.UTF8);
    }
}
