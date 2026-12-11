using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Flooxfluid;

internal sealed class FluxScreenForm : Form
{
    private readonly AppSettings settings;
    private readonly int displaySlot;
    private System.Windows.Forms.Timer? previewTimer;
    private readonly Screen targetScreen;
    private readonly bool isPreview;
    private readonly Action exitApplication;
    private readonly nint previewParent;
    private readonly WindowsMediaSessionService media;

    private WebView2? webView;
    private LocalDistServer? server;
    private System.Windows.Forms.Timer? mouseGuardTimer;
    private System.Windows.Forms.Timer? nativeFrameTimer;
    private bool suppressMouseExit = true;
    private bool frameCallPending;
    private bool closing;
    private bool cursorHidden;
    private Point initialMousePosition;

    private const int GWL_STYLE = -16;
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_VISIBLE = 0x10000000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetParent(nint child, nint parent);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll")]
    private static extern uint SetWindowLong(nint hwnd, int index, uint value);

    [DllImport("user32.dll")]
    private static extern nint SetCursor(nint cursor);

    public FluxScreenForm(Screen screen, bool isPreview, Action exitApplication, nint previewParent, WindowsMediaSessionService media, AppSettings settings, int displaySlot = 0)
    {
        this.settings = settings;
        this.displaySlot = displaySlot;
        Text = "Flooxfluid";
        targetScreen = screen;
        DebugLog.Write("Form", $"Construct screen={screen.DeviceName}, bounds={screen.Bounds}, primary={screen.Primary}, preview={isPreview}");
        this.isPreview = isPreview;
        this.exitApplication = exitApplication;
        this.previewParent = previewParent;
        this.media = media;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        KeyPreview = true;
        ControlBox = false;
        MinimizeBox = false;
        MaximizeBox = false;

        if (!isPreview)
        {
            Bounds = targetScreen.Bounds;
            TopMost = true;
        }

        initialMousePosition = Cursor.Position;

        KeyDown += (_, e) => { if (!isPreview && !IsMediaKey(e.KeyCode)) exitApplication(); };
        MouseEnter += (_, _) => UpdateCursor();
        MouseLeave += (_, _) => RestoreCursor();
        MouseDown += (_, _) => { if (!isPreview) exitApplication(); };
        MouseMove += OnMouseMove;
        Shown += OnShown;
        FormClosing += OnFormClosing;

        mouseGuardTimer = new System.Windows.Forms.Timer { Interval = 700 };
        mouseGuardTimer.Tick += (_, _) =>
        {
            suppressMouseExit = false;
            mouseGuardTimer?.Stop();
        };
        mouseGuardTimer.Start();
    }

    private async void OnShown(object? sender, EventArgs e)
    {
        DebugLog.Write("Form", $"Shown screen={targetScreen.DeviceName}, preview={isPreview}");
        if (isPreview)
        {
            if (!Win32.IsWindow(previewParent)) { Close(); return; }
            ConfigureAsPreviewChild();
            previewTimer = new System.Windows.Forms.Timer { Interval = 250 };
            previewTimer.Tick += (_, _) => {
                if (!Win32.IsWindow(previewParent)) { Close(); return; }
                if (Win32.GetClientRect(previewParent, out var r))
                    Bounds = new Rectangle(0, 0, Math.Max(1, r.Right-r.Left), Math.Max(1, r.Bottom-r.Top));
            };
            previewTimer.Start();
        }

        try
        {
            UpdateCursor();
            await StartRendererAsync();
        }
        catch (Exception ex)
        {
            if (closing || IsDisposed) return;
            DebugLog.Exception("Renderer.Start", ex);
            if (isPreview) { exitApplication(); return; }
            MessageBox.Show(
                ex.ToString(),
                "Flooxfluid — Renderer error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            exitApplication();
        }
    }

    private void ConfigureAsPreviewChild()
    {
        if (previewParent == 0) return;

        nint hwnd = Handle;
        uint style = GetWindowLong(hwnd, GWL_STYLE);
        SetWindowLong(hwnd, GWL_STYLE, (style & ~0x80000000u) | WS_CHILD | WS_VISIBLE);
        SetParent(hwnd, previewParent);

        if (Win32.GetClientRect(previewParent, out Win32.RECT r))
        {
            Bounds = new Rectangle(
                0, 0,
                Math.Max(1, r.Right - r.Left),
                Math.Max(1, r.Bottom - r.Top));
        }
    }

    private async Task StartRendererAsync()
    {
        var viewport = await WaitForStableViewportAsync();
        if (viewport is null) { if (!closing) exitApplication(); return; }
        string dist = ResolveDistPath();
        DebugLog.Write("Renderer", $"Resolved dist={dist}");
        ValidateDist(dist);
        DebugLog.Write("Renderer", "dist validation succeeded");

        server = new LocalDistServer(dist, media);
        await server.StartAsync();
        DebugLog.Write("Renderer", $"Local server started at {server.BaseUrl}");

        string userData = Path.Combine(SettingsStore.DirectoryPath, "WebView2");
        Directory.CreateDirectory(userData);

        var environment = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: userData);

        if (closing || IsDisposed) return;
        // A previous Control Panel preview may still be shutting its browser
        // process down. Retry only WebView2's explicit initialization abort.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (closing || IsDisposed) return;
            webView = new WebView2 { Dock = DockStyle.Fill, BackColor = Color.Black };
            Controls.Add(webView);
            try { await webView.EnsureCoreWebView2Async(environment); break; }
            catch (COMException ex) when (ex.HResult == unchecked((int)0x80004004) && attempt < 2 && !closing)
            {
                DebugLog.Write("WebView2", "Retrying aborted preview initialization");
                Controls.Remove(webView); webView.Dispose(); webView = null;
                await Task.Delay(750);
            }
        }
        if (closing || IsDisposed) return;
        if (webView?.CoreWebView2 is null) throw new InvalidOperationException("WebView2 initialization did not complete.");
        DebugLog.Write("WebView2", $"Core initialized; browser={webView.CoreWebView2.Environment.BrowserVersionString}");

        webView.MouseEnter += (_, _) => UpdateCursor();
        webView.MouseLeave += (_, _) => RestoreCursor();
        webView.CoreWebView2.WebMessageReceived += (_, messageArgs) =>
        {
            try
            {
                string message = messageArgs.TryGetWebMessageAsString();
                if ((message.StartsWith("[WARN]") && !message.Contains("[FLOOX-DIAG]")) || message.StartsWith("[ERROR]") || message.StartsWith("[WINDOW-ERROR]") || message.StartsWith("[UNHANDLED-PROMISE]"))
                    DebugLog.Warning($"JS {targetScreen.DeviceName}", message);
                else DebugLog.Write($"JS {targetScreen.DeviceName}", message);

                if (message.StartsWith("[VIEWPORT-FAIL]", StringComparison.Ordinal))
                {
                    DebugLog.Warning("Viewport", message);
                    BeginInvoke(exitApplication);
                }

                if (!isPreview && message.StartsWith("[SCREENSAVER-EXIT]", StringComparison.Ordinal))
                {
                    DebugLog.Write("Input", $"WebView requested screensaver exit: {message}");
                    BeginInvoke(exitApplication);
                }
            }
            catch (Exception ex)
            {
                DebugLog.Exception("WebView2.WebMessageReceived", ex);
            }
        };

        webView.CoreWebView2.ProcessFailed += (_, processArgs) =>
            DebugLog.Warning("WebView2.ProcessFailed", $"Kind={processArgs.ProcessFailedKind}");

        var runtimeSettings = System.Text.Json.JsonSerializer.SerializeToNode(settings, AppSettings.Json)!;
        viewport = await WaitForStableViewportAsync();
        if (viewport is null || closing || IsDisposed) { if (!closing) exitApplication(); return; }
        var effectiveScreen = Screen.FromHandle(Handle);
        runtimeSettings["viewportWidth"] = viewport.Value.Width;
        runtimeSettings["viewportHeight"] = viewport.Value.Height;
        runtimeSettings["viewportScale"] = viewport.Value.Dpi / 96.0;
        runtimeSettings["isPreview"] = isPreview;
        runtimeSettings["showOnThisDisplay"] = settings.ShowOnDisplay(effectiveScreen.DeviceName, effectiveScreen.Primary, Screen.AllScreens.Select(s => s.DeviceName));
        runtimeSettings["displaySlot"] = displaySlot;
        runtimeSettings["diagnosticLogging"] = DebugLog.Diagnostic;
        await webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("window.__flooxfluidWindowsSettings = " + runtimeSettings.ToJsonString() + ";");
        await webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(JavaScriptDiagnosticBridge);
        DebugLog.Write("WebView2", "Installed JS console/error capture bridge");

        webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
        webView.CoreWebView2.Settings.IsZoomControlEnabled = false;
        webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        webView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;

        webView.CoreWebView2.NavigationStarting += (_, nav) =>
            DebugLog.Write("WebView2", $"NavigationStarting uri={nav.Uri}");
        webView.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
        webView.CoreWebView2.Navigate(server.BaseUrl);
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        DebugLog.Write("WebView2", $"NavigationCompleted success={e.IsSuccess}, status={e.HttpStatusCode}, webError={e.WebErrorStatus}");
        if (!e.IsSuccess || webView?.CoreWebView2 is null)
            return;

        nativeFrameTimer = new System.Windows.Forms.Timer { Interval = 16 };
        nativeFrameTimer.Tick += NativeFrameTimer_Tick;
        nativeFrameTimer.Start();
    }

    private async void NativeFrameTimer_Tick(object? sender, EventArgs e)
    {
        if (frameCallPending || webView?.CoreWebView2 is null)
            return;

        frameCallPending = true;
        try
        {
            await webView.CoreWebView2.ExecuteScriptAsync(
                "window.__flooxfluidFluxNativeAnimate && window.__flooxfluidFluxNativeAnimate(performance.now());");
        }
        catch
        {
            // The page may be shutting down; the closing path stops the timer.
        }
        finally
        {
            frameCallPending = false;
        }
    }

    internal static bool IsMediaKey(Keys key) =>
        key is Keys.MediaNextTrack or Keys.MediaPreviousTrack or Keys.MediaStop or Keys.MediaPlayPause
            or Keys.VolumeMute or Keys.VolumeDown or Keys.VolumeUp;

    protected override void WndProc(ref Message m)
    {
        const int wmSetCursor = 0x0020;
        const int wmAppCommand = 0x0319;
        // A miniature preview is embedded in another app. Never use Cursor.Hide()
        // there: this only changes the cursor for our window's next client hit.
        if (m.Msg == wmSetCursor && isPreview && !closing && settings.HideMousePointer &&
            (m.LParam.ToInt64() & 0xffff) == 1)
        {
            SetCursor(0);
            m.Result = 1;
            return;
        }
        // APPCOMMAND 8-14: volume + track/stop/toggle. 46/47: play/pause.
        if (!isPreview && settings.BlockMediaKeys && m.Msg == wmAppCommand &&
            (((int)(m.LParam.ToInt64() >> 16) & 0x0fff) is (>= 8 and <= 14) or 46 or 47))
        {
            m.Result = 1;
            return;
        }
        base.WndProc(ref m);
    }

    private void UpdateCursor()
    {
        if (isPreview || closing || cursorHidden || !settings.HideMousePointer || !Bounds.Contains(Cursor.Position)) return;
        Cursor.Hide();
        cursorHidden = true;
    }

    private void RestoreCursor()
    {
        if (!cursorHidden) return;
        cursorHidden = false;
        Cursor.Show();
    }

    private async Task<(int Width, int Height, int Dpi)?> WaitForStableViewportAsync()
    {
        (int Width, int Height, int Dpi)? last = null;
        for (int attempt = 1; attempt <= 20 && !closing && !IsDisposed; attempt++)
        {
            var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == targetScreen.DeviceName);
            if (screen is null && !isPreview) break;
            var expected = screen?.Bounds.Size ?? Size.Empty;
            if (isPreview)
            {
                if (!Win32.IsWindow(previewParent) || !Win32.GetClientRect(previewParent, out var rect)) break;
                expected = new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
                if (expected.Width > 0 && expected.Height > 0 && ClientSize != expected)
                    Bounds = new Rectangle(Point.Empty, expected);
            }
            else if (Bounds != screen!.Bounds)
            {
                Bounds = screen.Bounds;
            }

            var sample = (Width: ClientSize.Width, Height: ClientSize.Height, Dpi: isPreview ? (int)GetDpiForWindow(Handle) : DeviceDpi);
            bool valid = sample.Width > 0 && sample.Height > 0 && sample.Dpi > 0 &&
                         ClientSize == expected &&
                         (isPreview || Screen.FromHandle(Handle).DeviceName == targetScreen.DeviceName) &&
                         (webView is null || webView.ClientSize == ClientSize);
            DebugLog.Write("Viewport", $"Attempt {attempt}: target={targetScreen.DeviceName}, preview={isPreview}, expected={expected}, measured={sample}, valid={valid}");
            if (valid && last == sample) { DebugLog.Write("Viewport", $"PASS {sample}"); return sample; }
            last = valid ? sample : null;
            await Task.Delay(50);
        }
        if (!closing) DebugLog.Warning("Viewport", $"Could not validate a stable viewport for {targetScreen.DeviceName}.");
        return null;
    }

    private const string JavaScriptDiagnosticBridge = """
(() => {
  try {
    const stringify = (value) => {
      try {
        if (value instanceof Error) {
          return `${value.name}: ${value.message}${value.stack ? `\n${value.stack}` : ''}`;
        }
        if (typeof value === 'string') return value;
        if (typeof value === 'undefined') return 'undefined';
        if (typeof value === 'function') return `[Function ${value.name || 'anonymous'}]`;
        return JSON.stringify(value, (key, v) => {
          if (typeof v === 'function') return `[Function ${v.name || 'anonymous'}]`;
          if (v instanceof Error) return { name: v.name, message: v.message, stack: v.stack };
          return v;
        });
      } catch (_) {
        try { return String(value); } catch (_) { return '<unprintable>'; }
      }
    };

    const send = (level, args) => {
      try {
        if (!window.__flooxfluidWindowsSettings?.diagnosticLogging && !['WARN','ERROR','WINDOW-ERROR','UNHANDLED-PROMISE'].includes(level)) return;
        const message = Array.from(args || []).map(stringify).join(' ');
        window.chrome.webview.postMessage(`[${level}] ${message}`);
      } catch (_) { }
    };

    for (const level of ['log', 'info', 'warn', 'error', 'debug']) {
      const original = console[level] ? console[level].bind(console) : console.log.bind(console);
      console[level] = (...args) => {
        try { original(...args); } catch (_) { }
        send(level.toUpperCase(), args);
      };
    }

    window.addEventListener('error', event => {
      send('WINDOW-ERROR', [
        event.message,
        `${event.filename || '<unknown>'}:${event.lineno || 0}:${event.colno || 0}`,
        event.error || ''
      ]);
    });

    window.addEventListener('unhandledrejection', event => {
      send('UNHANDLED-PROMISE', [event.reason]);
    });

    // WebView2 owns keyboard/mouse focus, so WinForms Form events do not
    // reliably receive screensaver-exit input. Relay it explicitly.
    const exitArmedAt = performance.now() + 700;
    let exitSent = false;
    const requestScreensaverExit = (reason) => {
      if (exitSent || performance.now() < exitArmedAt) return;
      exitSent = true;
      try { window.chrome.webview.postMessage(`[SCREENSAVER-EXIT] ${reason}`); } catch (_) { }
    };

    const mediaKeys = new Set(['MediaTrackNext','MediaTrackPrevious','MediaStop','MediaPlayPause','MediaPlay','MediaPause',
      'AudioVolumeMute','AudioVolumeDown','AudioVolumeUp','VolumeMute','VolumeDown','VolumeUp']);
    window.addEventListener('keydown', event => {
      if (mediaKeys.has(event.key) || mediaKeys.has(event.code) || (event.keyCode >= 173 && event.keyCode <= 179)) {
        if (!window.__flooxfluidWindowsSettings?.isPreview && window.__flooxfluidWindowsSettings?.blockMediaKeys) {
          event.preventDefault();
          event.stopImmediatePropagation();
        }
        return;
      }
      requestScreensaverExit(`keydown:${event.key || event.code || 'unknown'}`);
    }, true);
    window.addEventListener('pointerdown', event => {
      requestScreensaverExit(`pointerdown:${event.pointerType || 'mouse'}`);
    }, true);
    window.addEventListener('mousedown', () => {
      requestScreensaverExit('mousedown');
    }, true);
    window.addEventListener('pointermove', event => {
      if (event.pointerType === 'mouse' || !event.pointerType) requestScreensaverExit('pointermove');
    }, true);
    window.addEventListener('mousemove', () => {
      requestScreensaverExit('mousemove');
    }, true);

    send('BOOT', ['JavaScript diagnostic bridge installed', location.href]);
  } catch (_) { }
})();
""";

    private string ResolveDistPath()
    {
        string besideExe = Path.Combine(AppContext.BaseDirectory, "dist");
        if (Directory.Exists(besideExe))
            return besideExe;

        return Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "dist"));
    }

    private static void ValidateDist(string dist)
    {
        if (!Directory.Exists(dist))
            throw new DirectoryNotFoundException($"Flux dist not found: {dist}");

        string[] required = { "index.html", "index.js", "windows-bootstrap.js", "windows-settings.js", "advanced-settings.js", "dynamic-palette.js", "transition-palette.js", "now-playing.js", "now-playing.css" };
        foreach (string f in required)
            if (!File.Exists(Path.Combine(dist, f)))
                throw new FileNotFoundException($"Missing Flux renderer file: {f}");

        if (!Directory.Exists(Path.Combine(dist, "colors")))
            throw new DirectoryNotFoundException("Missing Flux colors directory.");
        if (!Directory.Exists(Path.Combine(dist, "fonts")))
            throw new DirectoryNotFoundException("Missing Flux fonts directory.");
    }

    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (isPreview || suppressMouseExit)
            return;

        Point p = Cursor.Position;
        if (Math.Abs(p.X - initialMousePosition.X) > 8 ||
            Math.Abs(p.Y - initialMousePosition.Y) > 8)
        {
            exitApplication();
        }
    }

    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        closing = true;
        RestoreCursor();
        DebugLog.Write("Form", $"Closing screen={targetScreen.DeviceName}, reason={e.CloseReason}");
        previewTimer?.Stop();
        previewTimer?.Dispose();
        mouseGuardTimer?.Stop();
        mouseGuardTimer?.Dispose();
        mouseGuardTimer = null;

        nativeFrameTimer?.Stop();
        nativeFrameTimer?.Dispose();
        nativeFrameTimer = null;

        frameCallPending = false;

        DebugLog.Write("Form", "Stopping and disposing WebView2");
        try { webView?.CoreWebView2?.Stop(); } catch { }
        try { webView?.Dispose(); } catch { }
        webView = null;
        DebugLog.Write("Form", "WebView2 disposed");

        try
        {
            if (server is not null)
                await server.DisposeAsync();
        }
        catch { }
        server = null;
    }
}

internal static class Win32
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindow(nint hwnd);
}
