using System.Globalization;
using System.Runtime.InteropServices;
namespace Flooxfluid;
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var settings = SettingsStore.Load();
        DebugLog.Diagnostic = settings.DiagnosticLogging || args.Any(a => a.Equals("--diagnostic", StringComparison.OrdinalIgnoreCase));
        DebugLog.Start(args);
        if (SettingsStore.LoadWarning is { } warning) DebugLog.Warning("Settings", warning);
        Application.ThreadException += (_, e) => DebugLog.Exception("Application", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => DebugLog.Warning("Unhandled", e.ExceptionObject.ToString() ?? "Unknown error");
        ApplicationConfiguration.Initialize();
        var command = ScreenSaverCommand.Parse(args);
        if (command.Mode == ScreenSaverMode.Invalid) return;
        if (command.Mode == ScreenSaverMode.Configuration)
        {
            using var form = new SettingsForm(settings);
            if (command.ParentHwnd != 0 && Win32.IsWindow(command.ParentHwnd)) form.ShowDialog(new WindowOwner(command.ParentHwnd));
            else Application.Run(form);
            return;
        }
        if (command.Mode == ScreenSaverMode.Preview)
        {
            if (!Win32.IsWindow(command.ParentHwnd)) return;
            // The preview child and its external parent must use the same units.
            nint parentDpiContext = GetWindowDpiAwarenessContext(command.ParentHwnd);
            if (parentDpiContext != 0) SetThreadDpiAwarenessContext(parentDpiContext);
        }
        using var mutex = new Mutex(false, @"Local\Flooxfluid.FullScreen");
        bool owned = false;
        try
        {
            if (command.Mode == ScreenSaverMode.ScreenSaver)
            {
                try { owned = mutex.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
                if (!owned) return;
            }
            using var context = new ScreenSaverApplicationContext(command.Mode == ScreenSaverMode.Preview ? ScreenSaverDisplayMode.Preview : ScreenSaverDisplayMode.AllDisplays, command.ParentHwnd, settings);
            Application.Run(context);
            DebugLog.Write("Program", "Screensaver message loop returned");
        }
        catch (Exception e)
        {
            DebugLog.Exception("Startup", e);
            if (command.Mode != ScreenSaverMode.Preview) MessageBox.Show("Flooxfluid could not start. Check the diagnostics log.\n" + e.Message, "Flooxfluid", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { if (owned) mutex.ReleaseMutex(); DebugLog.Write("Program", "Screensaver exit complete"); }
    }
    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint hwnd);
    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint dpiContext);

    private sealed record WindowOwner(nint Handle) : IWin32Window;
}
internal enum ScreenSaverMode { ScreenSaver, Configuration, Preview, Invalid }
internal enum ScreenSaverDisplayMode { AllDisplays, Preview }
internal sealed record ScreenSaverCommand(ScreenSaverMode Mode, nint ParentHwnd = 0)
{
    public static ScreenSaverCommand Parse(string[] args)
    {
        var values = args.Where(a => !a.Equals("--diagnostic", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (values.Length == 0) return new(ScreenSaverMode.Configuration);
        string option = values[0].Trim().ToLowerInvariant().Replace('-', '/');
        int colon = option.IndexOf(':');
        string verb = colon < 0 ? option : option[..colon];
        string handle = colon >= 0 ? option[(colon + 1)..] : values.Length > 1 ? values[1] : "";
        nint hwnd = ParseHandle(handle);
        return verb switch {
            "/s" => new(ScreenSaverMode.ScreenSaver),
            "/c" => new(ScreenSaverMode.Configuration, hwnd),
            "/p" when hwnd != 0 => new(ScreenSaverMode.Preview, hwnd),
            _ => new(ScreenSaverMode.Invalid)
        };
    }
    private static nint ParseHandle(string value)
    {
        bool hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!long.TryParse(hex ? value[2..] : value, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out long number) || number <= 0) return 0;
        return IntPtr.Size == 8 || number <= int.MaxValue ? (nint)number : 0;
    }
}
