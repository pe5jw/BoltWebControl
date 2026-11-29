using BoltCat.Core;
using System.Diagnostics;
using System.Net.Http.Json;

namespace BoltWebControl.App;

/// <summary>
/// Het statusvenster van BoltWebControl — toont rigctld-status, freq/mode, verbonden
/// clients en een rolling log. Kan worden geminimaliseerd naar de tray.
/// Bevat ook het rig-instellingen panel (trx-selectie, COM-poort, baudrate).
/// </summary>
public sealed class StatusForm : Form
{
    private readonly AppHost _host;
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };

    // ── Status-controls ───────────────────────────────────────────────────────
    private readonly Label       _lblUrl;
    private readonly Label       _lblRigctldStatus;
    private readonly Label       _lblFreq;
    private readonly Label       _lblMode;
    private readonly Label       _lblPtt;
    private readonly Label       _lblClients;
    private readonly Button      _btnRigctld;
    private readonly Button      _btnOpenBrowser;
    private readonly Button      _btnQuit;
    private readonly RichTextBox _logBox;
    private readonly StatusStrip _statusBar;
    private readonly ToolStripStatusLabel _barLeft;
    private readonly ToolStripStatusLabel _barRight;

    // ── Instellingen-controls ─────────────────────────────────────────────────
    private readonly ComboBox _cmbRig;
    private readonly ComboBox _cmbSerPort;
    private readonly ComboBox _cmbBaud;
    private readonly Button   _btnSaveSettings;
    private readonly Label    _lblSaved;

    // ── Tray ──────────────────────────────────────────────────────────────────
    private readonly NotifyIcon        _tray;
    private readonly ContextMenuStrip  _trayMenu;

    // ── State ─────────────────────────────────────────────────────────────────
    private bool _rigctldRunning;

    public StatusForm(AppHost host)
    {
        _host = host;

        // Formulier-instellingen
        Text            = "BoltWebControl";
        Size            = new Size(640, 660);
        MinimumSize     = new Size(500, 520);
        StartPosition   = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        Icon            = LoadIcon();

        // ── Status-tabel (bovenkant) ──────────────────────────────────────────
        var pTop = new TableLayoutPanel
        {
            Dock        = DockStyle.Top,
            Height      = 170,
            ColumnCount = 2,
            RowCount    = 5,
            Padding     = new Padding(8),
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
        };
        pTop.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        pTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,  100));

        // Rij 0: URL
        pTop.Controls.Add(MkLabel("Web interface:"), 0, 0);
        _lblUrl = MkValue("http://localhost:5090");
        _lblUrl.ForeColor = Color.DodgerBlue;
        _lblUrl.Cursor    = Cursors.Hand;
        _lblUrl.Click    += (_, _) => OpenBrowser();
        pTop.Controls.Add(_lblUrl, 1, 0);

        // Rij 1: rigctld status
        pTop.Controls.Add(MkLabel("rigctld:"), 0, 1);
        _lblRigctldStatus = MkValue("●  gestopt");
        _lblRigctldStatus.ForeColor = Color.OrangeRed;
        pTop.Controls.Add(_lblRigctldStatus, 1, 1);

        // Rij 2: frequentie
        pTop.Controls.Add(MkLabel("Frequentie:"), 0, 2);
        _lblFreq = MkValue("—");
        _lblFreq.Font = new Font("Consolas", 11, FontStyle.Bold);
        pTop.Controls.Add(_lblFreq, 1, 2);

        // Rij 3: mode + PTT
        pTop.Controls.Add(MkLabel("Mode / PTT:"), 0, 3);
        var pMode = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _lblMode = MkValue("—");
        _lblPtt  = MkValue("");
        _lblPtt.ForeColor = Color.OrangeRed;
        pMode.Controls.Add(_lblMode);
        pMode.Controls.Add(_lblPtt);
        pTop.Controls.Add(pMode, 1, 3);

        // Rij 4: verbonden clients
        pTop.Controls.Add(MkLabel("Clients:"), 0, 4);
        _lblClients = MkValue("0");
        pTop.Controls.Add(_lblClients, 1, 4);

        // ── Instellingen-panel ────────────────────────────────────────────────
        var pSettings = new Panel
        {
            Dock      = DockStyle.Top,
            Height    = 185,
            Padding   = new Padding(8, 4, 8, 4),
            BackColor = Color.FromArgb(24, 24, 32),
        };

        var lblSettingsTitle = new Label
        {
            Text      = "Transceiver instellingen",
            Dock      = DockStyle.Top,
            Height    = 24,
            ForeColor = Color.Silver,
            Font      = new Font(SystemFonts.DefaultFont.FontFamily, 9, FontStyle.Bold),
            Padding   = new Padding(0, 4, 0, 0),
        };

        var pSettingsGrid = new TableLayoutPanel
        {
            Dock        = DockStyle.Top,
            Height      = 150,
            ColumnCount = 2,
            RowCount    = 4,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
            Padding     = new Padding(0, 4, 0, 0),
        };
        pSettingsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        pSettingsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,  100));

        // Rij 0: Rig-model
        pSettingsGrid.Controls.Add(MkLabel("Transceiver:"), 0, 0);
        _cmbRig = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Anchor        = AnchorStyles.Left | AnchorStyles.Right,
            Width         = 320,
        };
        // Vul rig-lijst uit RigSettings.KnownRigs — geen netwerkrequest nodig
        _cmbRig.Items.Add(new RigItem(0, "Auto (rigctld detecteert)"));
        foreach (var (model, name) in BoltWebControl.Services.RigSettings.KnownRigs)
            _cmbRig.Items.Add(new RigItem(model, name));
        _cmbRig.SelectedIndex = 0;
        pSettingsGrid.Controls.Add(_cmbRig, 1, 0);

        // Rij 1: COM-poort
        pSettingsGrid.Controls.Add(MkLabel("COM-poort:"), 0, 1);
        _cmbSerPort = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDown,
            Anchor        = AnchorStyles.Left | AnchorStyles.Right,
            Width         = 200,
        };
        pSettingsGrid.Controls.Add(_cmbSerPort, 1, 1);

        // Rij 2: Baudrate
        pSettingsGrid.Controls.Add(MkLabel("Baudrate:"), 0, 2);
        _cmbBaud = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Anchor        = AnchorStyles.Left | AnchorStyles.Right,
            Width         = 120,
        };
        foreach (var b in BoltWebControl.Services.RigSettings.KnownBaudRates)
            _cmbBaud.Items.Add(b);
        _cmbBaud.SelectedItem = 9600;
        pSettingsGrid.Controls.Add(_cmbBaud, 1, 2);

        // Rij 3: Knoppen
        var pSaveBtns = new FlowLayoutPanel
        {
            AutoSize      = true,
            FlowDirection = FlowDirection.LeftToRight,
        };
        _btnSaveSettings = new Button
        {
            Text      = "💾  Opslaan",
            Width     = 120,
            Height    = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(0, 100, 180),
            ForeColor = Color.White,
        };
        _btnSaveSettings.FlatAppearance.BorderSize = 0;
        _btnSaveSettings.Click += OnSaveSettings;

        _lblSaved = new Label
        {
            Text      = "✔ Opgeslagen",
            AutoSize  = true,
            ForeColor = Color.LimeGreen,
            Visible   = false,
            Padding   = new Padding(6, 6, 0, 0),
        };

        pSaveBtns.Controls.Add(_btnSaveSettings);
        pSaveBtns.Controls.Add(_lblSaved);
        pSettingsGrid.Controls.Add(new Label { Width = 1 }, 0, 3); // lege cel links
        pSettingsGrid.Controls.Add(pSaveBtns, 1, 3);

        pSettings.Controls.Add(pSettingsGrid);
        pSettings.Controls.Add(lblSettingsTitle);

        // ── Knoppen-balk ──────────────────────────────────────────────────────
        var pBtns = new FlowLayoutPanel
        {
            Dock          = DockStyle.Top,
            Height        = 42,
            Padding       = new Padding(6, 4, 6, 0),
            FlowDirection = FlowDirection.LeftToRight,
        };

        _btnRigctld = new Button
        {
            Text      = "▶  rigctld starten",
            Width     = 160,
            Height    = 32,
            BackColor = Color.FromArgb(0, 140, 0),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
        };
        _btnRigctld.FlatAppearance.BorderSize = 0;
        _btnRigctld.Click += OnRigctldClick;

        _btnOpenBrowser = new Button
        {
            Text      = "🌐  Open browser",
            Width     = 140,
            Height    = 32,
            FlatStyle = FlatStyle.Flat,
        };
        _btnOpenBrowser.Click += (_, _) => OpenBrowser();

        _btnQuit = new Button
        {
            Text      = "✕  Afsluiten",
            AutoSize  = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(80, 0, 0),
            ForeColor = Color.White,
            Cursor    = Cursors.Hand,
            Margin    = new Padding(4, 0, 0, 0),
        };
        _btnQuit.FlatAppearance.BorderSize = 0;
        _btnQuit.Click += (_, _) => OnQuit(null, EventArgs.Empty);

        pBtns.Controls.Add(_btnRigctld);
        pBtns.Controls.Add(new Label { Width = 8 }); // spacer
        pBtns.Controls.Add(_btnOpenBrowser);
        pBtns.Controls.Add(new Label { Width = 8 }); // spacer
        pBtns.Controls.Add(_btnQuit);

        // ── Log-box ───────────────────────────────────────────────────────────
        _logBox = new RichTextBox
        {
            Dock      = DockStyle.Fill,
            ReadOnly  = true,
            BackColor = Color.FromArgb(16, 16, 20),
            ForeColor = Color.LightGray,
            Font      = new Font("Consolas", 8.5f),
            BorderStyle = BorderStyle.None,
            ScrollBars  = RichTextBoxScrollBars.Vertical,
        };

        // ── Statusbalk ────────────────────────────────────────────────────────
        _barLeft  = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _barRight = new ToolStripStatusLabel { TextAlign = ContentAlignment.MiddleRight };
        _statusBar = new StatusStrip();
        _statusBar.Items.AddRange(new ToolStripItem[] { _barLeft, _barRight });

        // Volgorde: Fill vullt de rest; Top-controls bovenaan in omgekeerde volgorde
        Controls.Add(_logBox);        // Fill
        Controls.Add(pBtns);         // Top (knoppen)
        Controls.Add(pSettings);     // Top (instellingen)
        Controls.Add(pTop);          // Top (status)
        Controls.Add(_statusBar);    // Bottom

        // ── Tray icon ─────────────────────────────────────────────────────────
        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add("Open browser",   null, (_, _) => OpenBrowser());
        _trayMenu.Items.Add("Status venster", null, (_, _) => ShowForm());
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("rigctld starten/stoppen", null, OnRigctldClick);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("Afsluiten", null, OnQuit);

        _tray = new NotifyIcon
        {
            Text             = "BoltWebControl",
            Icon             = LoadIcon(),
            ContextMenuStrip = _trayMenu,
            Visible          = true,
        };
        _tray.DoubleClick += (_, _) => ShowForm();

        // ── App-host events ───────────────────────────────────────────────────
        _host.LogLine            += OnLogLine;
        _host.RigctldStateChanged += OnRigctldStateChanged;
        _host.RigStateChanged    += OnRigStateChanged;
        _host.ClientCountChanged += OnClientCountChanged;

        // Minimaliseren → tray
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized)
                HideToTray();
        };

        FormClosing += OnFormClosing;

        // COM-poorten ophalen en huidige instellingen laden zodra form zichtbaar is
        Load += async (_, _) => await LoadSettingsAsync();
    }

    // ── Publiek API ───────────────────────────────────────────────────────────

    /// <summary>Voeg een log-regel toe vanuit elke thread.</summary>
    public void AppendLog(string msg) => OnLogLine(msg);

    // ── Instellingen laden/opslaan ────────────────────────────────────────────

    private async Task LoadSettingsAsync()
    {
        // COM-poorten ophalen van het OS
        try
        {
            var ports = System.IO.Ports.SerialPort.GetPortNames()
                              .OrderBy(p => p)
                              .ToArray();
            _cmbSerPort.Items.Clear();
            _cmbSerPort.Items.Add(""); // geen poort (TCP-only)
            foreach (var p in ports)
                _cmbSerPort.Items.Add(p);
        }
        catch { /* geen seriële poorten beschikbaar */ }

        // Huidige instellingen ophalen van de web API
        try
        {
            var s = await _http.GetFromJsonAsync<SettingsDto>("http://localhost:5090/api/settings");
            if (s is null) return;

            // Rig selecteren op basis van model-naam/nummer
            for (int i = 0; i < _cmbRig.Items.Count; i++)
            {
                if (_cmbRig.Items[i] is RigItem r && r.ModelName == s.Rig)
                {
                    _cmbRig.SelectedIndex = i;
                    break;
                }
            }

            // COM-poort selecteren (of invullen als niet in lijst)
            if (!string.IsNullOrWhiteSpace(s.SerialPort))
            {
                int idx = _cmbSerPort.Items.IndexOf(s.SerialPort);
                if (idx >= 0)
                    _cmbSerPort.SelectedIndex = idx;
                else
                {
                    _cmbSerPort.Items.Add(s.SerialPort);
                    _cmbSerPort.SelectedItem = s.SerialPort;
                }
            }
            else
            {
                _cmbSerPort.SelectedIndex = 0; // leeg
            }

            // Baudrate selecteren
            var baudIdx = _cmbBaud.Items.IndexOf(s.BaudRate);
            if (baudIdx >= 0) _cmbBaud.SelectedIndex = baudIdx;
        }
        catch (Exception ex)
        {
            OnLogLine($"WARN: instellingen laden mislukt — {ex.Message}");
        }
    }

    private async void OnSaveSettings(object? s, EventArgs e)
    {
        _btnSaveSettings.Enabled = false;
        try
        {
            var rig        = (_cmbRig.SelectedItem as RigItem)?.ModelName ?? "Auto";
            var serialPort = (_cmbSerPort.SelectedItem as string) ?? "";
            var baudRate   = (_cmbBaud.SelectedItem is int b) ? b : 9600;

            var dto = new
            {
                host       = "localhost",
                port       = 4532,
                rig,
                serialPort,
                baudRate
            };

            var r = await _http.PostAsJsonAsync("http://localhost:5090/api/settings", dto);
            if (r.IsSuccessStatusCode)
            {
                _lblSaved.Visible = true;
                OnLogLine($"INFO: instellingen opgeslagen — {rig}, {serialPort}, {baudRate} baud");
                await Task.Delay(2500);
                if (!IsDisposed) _lblSaved.Visible = false;
            }
            else
            {
                OnLogLine($"FOUT: opslaan mislukt (HTTP {(int)r.StatusCode})");
            }
        }
        catch (Exception ex)
        {
            OnLogLine($"FOUT: opslaan mislukt — {ex.Message}");
        }
        finally
        {
            if (!IsDisposed) _btnSaveSettings.Enabled = true;
        }
    }

    // ── Event-handlers (mogen vanuit andere threads komen) ────────────────────

    private void OnLogLine(string msg)
    {
        if (InvokeRequired) { BeginInvoke(() => OnLogLine(msg)); return; }

        // Kleur op basis van sleutelwoorden
        var color = msg.Contains("FOUT", StringComparison.OrdinalIgnoreCase)   ? Color.Tomato
                  : msg.Contains("ERROR", StringComparison.OrdinalIgnoreCase)  ? Color.Tomato
                  : msg.Contains("WARN",  StringComparison.OrdinalIgnoreCase)  ? Color.Gold
                  : msg.Contains("INFO",  StringComparison.OrdinalIgnoreCase)  ? Color.LightGreen
                  : Color.LightGray;

        _logBox.SelectionStart  = _logBox.TextLength;
        _logBox.SelectionLength = 0;
        _logBox.SelectionColor  = color;
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\n");

        // Maximaal 500 regels bewaren
        if (_logBox.Lines.Length > 500)
        {
            _logBox.Select(0, _logBox.GetFirstCharIndexFromLine(100));
            _logBox.SelectedText = "";
        }

        _logBox.ScrollToCaret();
        _barLeft.Text = msg.Length > 80 ? msg[..80] + "…" : msg;
    }

    private void OnRigctldStateChanged(bool running)
    {
        if (InvokeRequired) { BeginInvoke(() => OnRigctldStateChanged(running)); return; }

        _rigctldRunning = running;

        _lblRigctldStatus.Text      = running ? "●  actief" : "●  gestopt";
        _lblRigctldStatus.ForeColor = running ? Color.LimeGreen : Color.OrangeRed;

        _btnRigctld.Text      = running ? "■  rigctld stoppen" : "▶  rigctld starten";
        _btnRigctld.BackColor = running ? Color.FromArgb(160, 0, 0) : Color.FromArgb(0, 140, 0);

        // Tray-tooltip bijwerken
        _tray.Text = running ? "BoltWebControl — rigctld actief" : "BoltWebControl — gestopt";
    }

    private void OnRigStateChanged(RigState state)
    {
        if (InvokeRequired) { BeginInvoke(() => OnRigStateChanged(state)); return; }

        _lblFreq.Text = FormatFreq(state.FrequencyHz ?? 0);
        _lblMode.Text = state.Mode ?? "—";
        _lblPtt.Text  = state.Ptt ? "  🔴 TX" : "";
        _barRight.Text = $"{FormatFreq(state.FrequencyHz ?? 0)}  {state.Mode}";
    }

    private void OnClientCountChanged(int count)
    {
        if (InvokeRequired) { BeginInvoke(() => OnClientCountChanged(count)); return; }
        _lblClients.Text = count.ToString();
    }

    // ── Acties ────────────────────────────────────────────────────────────────

    private void OnRigctldClick(object? s, EventArgs e)
    {
        _btnRigctld.Enabled = false;
        Task.Run(() =>
        {
            if (_rigctldRunning)
                OnLogLine("rigctld stoppen…");
            else
                OnLogLine("rigctld starten…");
            var url = _rigctldRunning
                ? "http://localhost:5090/api/rigctld/stop"
                : "http://localhost:5090/api/rigctld/start";
            try { _http.PostAsync(url, null).Wait(); }
            catch (Exception ex) { OnLogLine($"FOUT: {ex.Message}"); }
            BeginInvoke(() => _btnRigctld.Enabled = true);
        });
    }

    private static void OpenBrowser()
        => Process.Start(new ProcessStartInfo("http://localhost:5090") { UseShellExecute = true });

    private void OnQuit(object? s, EventArgs e)
    {
        _tray.Visible = false;
        // Stop de host op een achtergrond-thread zodat de UI niet blokkeert
        Task.Run(() =>
        {
            try { _host.Stop(); } catch { }
            Environment.Exit(0);
        });
    }

    private void HideToTray()
    {
        Hide();
        WindowState = FormWindowState.Minimized;
        _tray.ShowBalloonTip(1500, "BoltWebControl", "Actief in systeemvak", ToolTipIcon.Info);
    }

    private void ShowForm()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OnFormClosing(object? s, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string FormatFreq(long hz)
    {
        if (hz <= 0) return "—";
        double mhz = hz / 1_000_000.0;
        return $"{mhz:F6} MHz";
    }

    private static Label MkLabel(string text) => new()
    {
        Text      = text,
        AutoSize  = true,
        Anchor    = AnchorStyles.Left,
        Padding   = new Padding(0, 4, 0, 0),
        ForeColor = Color.Gray,
    };

    private static Label MkValue(string text) => new()
    {
        Text     = text,
        AutoSize = true,
        Anchor   = AnchorStyles.Left,
        Padding  = new Padding(0, 4, 0, 0),
    };

    private static Icon LoadIcon()
    {
        // Probeer bolt.ico uit Resources; val terug op system-info icon
        var path = Path.Combine(AppContext.BaseDirectory, "Resources", "bolt.ico");
        return File.Exists(path) ? new Icon(path) : SystemIcons.Application;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _host.LogLine            -= OnLogLine;
            _host.RigctldStateChanged -= OnRigctldStateChanged;
            _host.RigStateChanged    -= OnRigStateChanged;
            _host.ClientCountChanged -= OnClientCountChanged;
            _tray.Dispose();
            _trayMenu.Dispose();
        }
        base.Dispose(disposing);
    }

    // ── Hulpklassen ───────────────────────────────────────────────────────────

    /// <summary>ComboBox-item dat een Hamlib rig-model vertegenwoordigt.</summary>
    private sealed class RigItem(int model, string displayName)
    {
        public int    Model       { get; } = model;
        public string DisplayName { get; } = displayName;

        /// <summary>
        /// De waarde die naar de API gestuurd wordt als 'rig'.
        /// Model 0 = "Auto", anders numeriek als string (Hamlib model-nr).
        /// </summary>
        public string ModelName => Model == 0 ? "Auto" : Model.ToString();

        public override string ToString() => DisplayName;
    }

    /// <summary>DTO voor /api/settings GET-response.</summary>
    private sealed class SettingsDto
    {
        public string? Rig        { get; set; }
        public string? SerialPort { get; set; }
        public int     BaudRate   { get; set; } = 9600;
    }
}
