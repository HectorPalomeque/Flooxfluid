using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Flooxfluid;

internal sealed class ScreenSaverApplicationContext : ApplicationContext
{
    private readonly List<FluxScreenForm> forms = new();
    private readonly WindowsMediaSessionService media;
    private System.Windows.Forms.Timer? previewLifetime;
    private bool exiting;
    private MediaKeyBlocker? mediaKeyBlocker;

    public ScreenSaverApplicationContext(ScreenSaverDisplayMode mode, nint previewHwnd, AppSettings settings)
    {
        DebugLog.Write("AppContext", $"Construct mode={mode}, previewHwnd=0x{previewHwnd.ToInt64():X}, screens={Screen.AllScreens.Length}");
        media = new WindowsMediaSessionService(settings);
        // Fire-and-forget initialization is deliberate: renderer startup should not wait on media.
        _ = InitializeMediaAsync();

        if (mode == ScreenSaverDisplayMode.Preview)
        {
            if (previewHwnd == 0)
            {
                ExitThread();
                return;
            }
            AddForm(new FluxScreenForm(
                Screen.PrimaryScreen!, true, ExitApplication, previewHwnd, media, settings));
            previewLifetime = new System.Windows.Forms.Timer { Interval = 250 };
            previewLifetime.Tick += (_, _) => { if (!Win32.IsWindow(previewHwnd)) ExitApplication(); };
            previewLifetime.Start();
        }
        else
        {
            if (settings.BlockMediaKeys) mediaKeyBlocker = new MediaKeyBlocker();
            int slot = 0;
            foreach (Screen screen in Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.DeviceName, StringComparer.Ordinal))
                AddForm(new FluxScreenForm(screen, false, ExitApplication, 0, media, settings, slot++));
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
        }

        if (forms.Count == 0 && !exiting)
            ExitThread();
    }

    private void DisplaySettingsChanged(object? sender, EventArgs e)
    {
        // End cleanly on docking/rotation; Windows can start a fresh layout next time.
        var form = forms.FirstOrDefault(f => !f.IsDisposed && f.IsHandleCreated);
        if (form is not null) form.BeginInvoke(ExitApplication);
    }

    private async Task InitializeMediaAsync()
    {
        DebugLog.Write("Media", "InitializeMediaAsync begin");
        try
        {
            await media.InitializeAsync();
            DebugLog.Write("Media", $"InitializeMediaAsync end; LastError={media.LastError ?? "<none>"}");
        }
        catch (Exception ex)
        {
            DebugLog.Exception("Media.InitializeMediaAsync", ex);
        }
    }

    private void AddForm(FluxScreenForm form)
    {
        DebugLog.Write("AppContext", "Adding FluxScreenForm");
        forms.Add(form);
        form.FormClosed += FormClosed;
        form.Show();
    }

    private void FormClosed(object? sender, FormClosedEventArgs e)
    {
        // FormClosed precedes disposal; IsDisposed is still false in this event.
        if (sender is FluxScreenForm closed) forms.Remove(closed);
        if (forms.Count == 0 && !exiting)
            ExitThread();
    }

    private void ExitApplication()
    {
        if (exiting) return;
        exiting = true;
        mediaKeyBlocker?.Dispose();
        mediaKeyBlocker = null;
        previewLifetime?.Stop();
        DebugLog.Write("AppContext", "ExitApplication requested");
        foreach (var form in forms.ToArray())
        {
            try { form.Close(); } catch { }
        }
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        DebugLog.Write("AppContext", $"Dispose disposing={disposing}");
        if (disposing)
        {
            mediaKeyBlocker?.Dispose();
            mediaKeyBlocker = null;
            previewLifetime?.Stop();
            previewLifetime?.Dispose();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            foreach (var form in forms.ToArray())
            {
                try { form.Dispose(); } catch { }
            }
            forms.Clear();
        }
        try { media.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
        base.Dispose(disposing);
    }
}
