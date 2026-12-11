using System.Diagnostics;
namespace Flooxfluid;
internal sealed class SettingsForm : Form
{
    private AppSettings settings;
    private readonly Label artworkColorLabel;
    private readonly ComboBox mode = Choice(AppSettings.Modes);
    private readonly NumericUpDown count = Number(6, 10, 1, 0), duration = Number(2, 10, .5m, 1), interval = Number(.5m, 60, .5m, 1);
    private readonly CheckBox show = new() { Text = "Show Now Playing when media is available", AutoSize = true };
    private readonly ComboBox display = Choice(["Primary", "Selected", "All"]), selected = Choice([]), size = Choice(["Small", "Medium", "Large"]);
    private readonly CheckBox progress = new() { Text = "Show playback progress and times", AutoSize = true };
    private readonly CheckBox blockMediaKeys = new() { Text = "Block dedicated media and volume keys while running", AutoSize = true };
    private readonly CheckBox hideCursor = new() { Text = "Hide pointer in the screensaver and preview", AutoSize = true };
    private readonly ComboBox mediaFilter = Choice(["Off", "Block list", "Allow list"]);
    private readonly TextBox preferredMedia = new() { MaxLength = 512 };
    private readonly TextBox mediaApps = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Height = 92, MaxLength = 24000 };
    private readonly NumericUpDown transitionColors = Number(6, 10, 1, 0);
    private readonly ComboBox multi = Choice(["Simultaneous", "Alternate"]);
    private readonly CheckBox random = new() { Text = "Randomize order (no immediate repeats)", AutoSize = true };
    private readonly CheckBox diagnostic = new() { Text = "Enable detailed diagnostics", AutoSize = true };
    private readonly CheckedListBox palettes = new() { CheckOnClick = true, Height = 145, Width = 260, IntegralHeight = false };
    private readonly Dictionary<string, NumericUpDown> advanced = new();
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    public SettingsForm(AppSettings? value = null)
    {
        settings = value?.Clone() ?? SettingsStore.Load(); settings.Normalize();
        Text = "Flooxfluid — Settings";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        Font = new Font("Segoe UI", 10); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 630); MinimumSize = new Size(700, 590); StartPosition = FormStartPosition.CenterScreen;
        var general = Page("Appearance");
        Row(general, "Flux color mode", mode); artworkColorLabel = Row(general, "Artwork colors", count); Row(general, "", hideCursor); Row(general, "", blockMediaKeys); Row(general, "Shared transition duration (seconds)", duration);
        Note(general, "The duration applies to Dynamic Album Art and Transitions Palette.");
        Row(general, "", show); Row(general, "Now Playing display", display);
        foreach (var screen in Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.DeviceName))
            selected.Items.Add(new DisplayItem(screen.DeviceName, $"{screen.DeviceName} — {screen.Bounds.Width} × {screen.Bounds.Height}{(screen.Primary ? " (primary)" : "")}"));
        if (settings.SelectedDisplay.Length > 0 && !selected.Items.Cast<DisplayItem>().Any(d => d.Id == settings.SelectedDisplay))
            selected.Items.Add(new DisplayItem(settings.SelectedDisplay, settings.SelectedDisplay + " (disconnected)"));
        Row(general, "Selected display", selected); Row(general, "Widget size", size);
        Note(general, "Flux fills every connected display. If the selected display is disconnected, Now Playing falls back to the primary display. Esc, ordinary keys, clicks and mouse movement exit. Dedicated media and volume keys never dismiss the saver. The checkbox controls whether their actions are blocked.");
        var widget = Page("Now Playing");
        Row(widget, "", progress); Row(widget, "App filter", mediaFilter); Row(widget, "Windows media app IDs (one per line)", mediaApps);
        Row(widget, "Preferred app ID (optional)", preferredMedia);
        Note(widget, "Now Playing and Dynamic Album Art share this source. After filtering, playing wins over paused. The preferred app breaks ties, then Windows' current app. Use exact Windows app IDs; apps sharing an ID cannot be filtered separately.");
        var discover = new Button { Text = "Find active media app IDs…", AutoSize = true };
        discover.Click += async (_, _) => {
            discover.Enabled = false;
            try {
                var manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                var ids = manager.GetSessions().Select(s => s.SourceAppUserModelId).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Order().ToArray();
                if (IsDisposed) return;
                if (ids.Length == 0) MessageBox.Show(this, "No media apps found. Start playback and try again.", Text);
                else using (var picker = new Form { Text = "Active media app IDs (copy any lines)", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(600, 230) }) {
                    picker.Controls.Add(new TextBox { Text = string.Join(Environment.NewLine, ids), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill });
                    picker.ShowDialog(this);
                }
            } catch (Exception e) { if (!IsDisposed) MessageBox.Show(this, "Could not read media apps. " + e.Message, Text); }
            finally { if (!IsDisposed) discover.Enabled = true; }
        };
        Row(widget, "", discover);
        var transitions = Page("Transitions Palette");
        Row(transitions, "Colors per palette", transitionColors);
        Note(transitions, "6 retains the original palette images. 7–10 use that many color stops throughout the transition and while the palette is shown.");

        Row(transitions, "Change interval (minutes)", interval); Row(transitions, "Across displays", multi); Row(transitions, "", random);
        Note(transitions, "Simultaneous uses the same palette on every display. Alternate assigns each display a slot in the randomized sequence, matching macOS v92.");
        Row(transitions, "Enabled palettes / custom order", palettes);
        var arrows = new FlowLayoutPanel { AutoSize = true };
        var up = new Button { Text = "Move up", AutoSize = true }; up.Click += (_, _) => MovePalette(-1);
        var down = new Button { Text = "Move down", AutoSize = true }; down.Click += (_, _) => MovePalette(1);
        arrows.Controls.AddRange([up, down]); Row(transitions, "", arrows);
        Note(transitions, "Choose at least two palettes. Uncheck randomization to follow the order above. Alternate requires randomization. Interval includes the transition.");
        var fluid = Page("Advanced fluid");
        Note(fluid, "Shared by all color modes. High simulation settings may increase GPU usage.");
        foreach (var spec in AdvancedSetting.All)
        { var input = Number((decimal)spec.Min, (decimal)spec.Max, (decimal)spec.Step, spec.Decimals); advanced[spec.Key] = input; Row(fluid, spec.Title, input); }
        var support = Page("Diagnostics"); Row(support, "", diagnostic);
        Note(support, "Normal mode records warnings and errors only. Diagnostics include track titles, artists, artwork fingerprints and renderer events. No artwork image or Base64 payload is logged. Logs rotate automatically.");
        var logs = new Button { Text = "Open log folder", AutoSize = true };
        logs.Click += (_, _) => { Directory.CreateDirectory(DebugLog.LogDirectory); Process.Start(new ProcessStartInfo(DebugLog.LogDirectory) { UseShellExecute = true }); };
        Row(support, "", logs);
        Note(support, "Settings: " + SettingsStore.FilePath + "\nVersion 1.0.0 • Windows x64\nChanges take effect the next time the screensaver or preview starts.");
        if (SettingsStore.LoadWarning is { } warning) Note(support, warning);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var ok = new Button { Text = "OK", AutoSize = true }; ok.Click += (_, _) => { if (Save()) Close(); };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        cancel.Click += (_, _) => Close();
        var apply = new Button { Text = "Apply", AutoSize = true }; apply.Click += (_, _) => Save();
        var reset = new Button { Text = "Restore defaults", AutoSize = true }; reset.Click += (_, _) => { settings = new(); settings.Normalize(); LoadControls(); };
        footer.Controls.AddRange([ok, cancel, apply, reset]); Controls.Add(tabs); Controls.Add(footer); AcceptButton = ok; CancelButton = cancel;
        mode.SelectedIndexChanged += (_, _) => UpdateEnabled();
        mediaFilter.SelectedIndexChanged += (_, _) => UpdateEnabled();
        show.CheckedChanged += (_, _) => UpdateEnabled(); display.SelectedIndexChanged += (_, _) => UpdateEnabled();
        multi.SelectedIndexChanged += (_, _) => { if (multi.Text == "Alternate") random.Checked = true; random.Enabled = multi.Text != "Alternate"; };
        LoadControls();
    }
    private TableLayoutPanel Page(string title)
    {
        var page = new TabPage(title) { AutoScroll = true, Padding = new Padding(14) };
        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46)); table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        page.Controls.Add(table); tabs.TabPages.Add(page); return table;
    }
    private static Label Row(TableLayoutPanel t, string label, Control c)
    {
        int row = t.RowCount++; t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var caption = new Label { Text = label, AutoSize = true, MaximumSize = new Size(290, 0), Margin = new Padding(0, 9, 8, 9) }; t.Controls.Add(caption, 0, row);
        c.Margin = new Padding(0, 5, 0, 7); c.Anchor = AnchorStyles.Left | AnchorStyles.Right; t.Controls.Add(c, 1, row); return caption;
    }
    private static void Note(TableLayoutPanel t, string text)
    { int row = t.RowCount++; var label = new Label { Text = text, AutoSize = true, MaximumSize = new Size(660, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 10, 0, 16) }; t.Controls.Add(label, 0, row); t.SetColumnSpan(label, 2); }
    private static ComboBox Choice(string[] values) { var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290 }; c.Items.AddRange(values); return c; }
    private static NumericUpDown Number(decimal min, decimal max, decimal step, int decimals) => new() { Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = 140 };
    private void UpdateEnabled() {
        artworkColorLabel.Visible = count.Visible = mode.Text == "Dynamic Album Art";
        display.Enabled = size.Enabled = progress.Enabled = show.Checked;
        preferredMedia.Enabled = mediaFilter.Enabled = show.Checked || mode.Text == "Dynamic Album Art";
        mediaApps.Enabled = mediaFilter.Enabled && mediaFilter.Text != "Off";
        selected.Enabled = show.Checked && display.Text == "Selected";
    }
    private void LoadControls()
    {
        mode.SelectedItem = settings.ColorMode; count.Value = settings.ArtworkColorCount; duration.Value = (decimal)settings.TransitionSeconds;
        transitionColors.Value = settings.TransitionColorCount ?? settings.ArtworkColorCount;
        progress.Checked = settings.ShowProgressBar; hideCursor.Checked = settings.HideMousePointer; blockMediaKeys.Checked = settings.BlockMediaKeys;
        mediaFilter.SelectedItem = settings.MediaFilterMode; mediaApps.Lines = settings.MediaFilterApps; preferredMedia.Text = settings.PreferredMediaApp;
        show.Checked = settings.ShowNowPlaying; display.SelectedItem = settings.NowPlayingDisplay; size.SelectedItem = settings.WidgetSize;
        selected.SelectedIndex = selected.Items.Cast<DisplayItem>().ToList().FindIndex(x => x.Id == settings.SelectedDisplay);
        if (selected.SelectedIndex < 0 && selected.Items.Count > 0) selected.SelectedIndex = 0;
        interval.Value = (decimal)settings.ChangeMinutes; multi.SelectedItem = settings.TransitionDisplayMode; random.Checked = settings.RandomOrder;
        palettes.Items.Clear(); foreach (var id in settings.PaletteOrder) palettes.Items.Add(id, settings.EnabledPalettes.Contains(id));
        diagnostic.Checked = settings.DiagnosticLogging;
        foreach (var item in advanced) item.Value.Value = (decimal)settings.Advanced[item.Key]; UpdateEnabled();
    }
    private void MovePalette(int delta)
    { int from = palettes.SelectedIndex, to = from + delta; if (from < 0 || to < 0 || to >= palettes.Items.Count) return; var item = palettes.Items[from]; bool enabled = palettes.GetItemChecked(from); palettes.Items.RemoveAt(from); palettes.Items.Insert(to, item); palettes.SetItemChecked(to, enabled); palettes.SelectedIndex = to; }
    private bool Save()
    {
        if (palettes.CheckedItems.Count < 2) { MessageBox.Show(this, "Select at least two transition palettes.", Text); return false; }
        var next = settings.Clone(); next.ColorMode = mode.Text; next.ArtworkColorCount = (int)count.Value; next.TransitionSeconds = (double)duration.Value;
        next.TransitionColorCount = (int)transitionColors.Value; next.ShowProgressBar = progress.Checked; next.HideMousePointer = hideCursor.Checked; next.BlockMediaKeys = blockMediaKeys.Checked;
        next.MediaFilterMode = mediaFilter.Text; next.MediaFilterApps = mediaApps.Lines; next.PreferredMediaApp = preferredMedia.Text;
        if (next.MediaFilterMode == "Allow list" && !next.MediaFilterApps.Any(s => !string.IsNullOrWhiteSpace(s))) {
            MessageBox.Show(this, "Add at least one app ID to the allow list, or select Off.", Text);
            return false;
        }
        next.ShowNowPlaying = show.Checked; next.NowPlayingDisplay = display.Text; next.SelectedDisplay = (selected.SelectedItem as DisplayItem)?.Id ?? ""; next.WidgetSize = size.Text;
        next.ChangeMinutes = (double)interval.Value; next.TransitionDisplayMode = multi.Text; next.RandomOrder = random.Checked;
        next.PaletteOrder = palettes.Items.Cast<string>().ToArray(); next.EnabledPalettes = palettes.CheckedItems.Cast<string>().ToArray();
        next.DiagnosticLogging = diagnostic.Checked; next.Advanced = advanced.ToDictionary(p => p.Key, p => (double)p.Value.Value);
        try { SettingsStore.Save(next); settings = next; return true; }
        catch (Exception e) { MessageBox.Show(this, "Could not save settings.\n" + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); return false; }
    }
    private sealed record DisplayItem(string Id, string Label) { public override string ToString() => Label; }
}
