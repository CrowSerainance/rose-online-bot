using System.Diagnostics;
using RoseOnlineTool.Core.Actions;
using RoseOnlineTool.Core.Data;
using RoseOnlineTool.Core.Engine;
using RoseOnlineTool.Core.Memory;
using RoseOnlineTool.Core.Models;
using RoseOnlineTool.Core.Offsets;
using RoseOnlineTool.Core.Web;

namespace RoseOnlineTool.App;

/// <summary>
/// Dedicated technical/diagnostics window for power users:
/// AOB signature scanner, raw memory telemetry, DLL injector, packet pipe bridge,
/// shop price scanner, STB parser, remote web UI, and full debug console.
/// </summary>
public sealed class AdvancedWindow : Form
{
    private readonly GameSession _session;
    private readonly BotEngine _memoryEngine;
    private readonly RemoteControlServer _webServer;
    private readonly GameDatabase _database;
    private readonly string _dataDir;
    private readonly Func<Process?> _getSelectedProcess;

    private DataGridView _gridSignatures = null!;
    private Label _lblRawTelemetry = null!;
    private Button _btnTogglePipe = null!;
    private Button _btnToggleWeb = null!;
    private Button _btnMemStart = null!;
    private Button _btnMemStop = null!;
    private DataGridView _gridShops = null!;
    private ComboBox _cmbItemCategory = null!;
    private TextBox _txtItemSearch = null!;
    private ListBox _lstItemCatalog = null!;
    private TextBox _txtDebugLog = null!;

    public AdvancedWindow(
        GameSession session,
        BotEngine memoryEngine,
        RemoteControlServer webServer,
        GameDatabase database,
        string dataDir,
        Func<Process?> getSelectedProcess,
        Icon? appIcon)
    {
        _session = session;
        _memoryEngine = memoryEngine;
        _webServer = webServer;
        _database = database;
        _dataDir = dataDir;
        _getSelectedProcess = getSelectedProcess;

        Text = "Rose Online Tool — Advanced & Technical Tools";
        Size = new Size(1060, 680);
        MinimumSize = new Size(860, 540);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(20, 23, 31);
        ForeColor = Color.FromArgb(232, 236, 245);
        Font = new Font("Segoe UI", 9.2f);
        if (appIcon != null) Icon = appIcon;

        BuildLayout();
        PopulateSignatureDefaults();
        PopulateItemCatalog();
    }

    private void BuildLayout()
    {
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildMemoryTab());
        tabs.TabPages.Add(BuildBridgeAndToolsTab());
        tabs.TabPages.Add(BuildShopTab());
        tabs.TabPages.Add(BuildCatalogTab());
        tabs.TabPages.Add(BuildDebugLogTab());
        Controls.Add(tabs);
    }

    private TabPage BuildMemoryTab()
    {
        var page = CreateDarkTab("Signatures & Memory");

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            Padding = new Padding(8),
            BackColor = Color.FromArgb(28, 32, 44)
        };

        var btnRescan = CreateButton("Rescan Signatures", (_, _) => RescanSignatures(), Color.FromArgb(46, 134, 222));
        var btnNoClip = CreateButton("Patch NoClip", (_, _) => _session.EnableNoClip());
        var btnOpenOffsets = CreateButton("Open offsets.json", (_, _) => OpenOffsetsFile());
        _btnMemStart = CreateButton("Start Memory Engine", (_, _) => StartMemoryEngine(), Color.FromArgb(46, 160, 67));
        _btnMemStop = CreateButton("Stop Memory Engine", (_, _) => StopMemoryEngine(), Color.FromArgb(218, 54, 51));
        _btnMemStop.Enabled = false;

        bar.Controls.AddRange(new Control[] { btnRescan, btnNoClip, btnOpenOffsets, _btnMemStart, _btnMemStop });

        _lblRawTelemetry = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Text = "Raw Memory: Not attached. (Note: Memory/Packet mode requires current-patch offsets in Data/offsets.json)",
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            BackColor = Color.FromArgb(16, 19, 26),
            ForeColor = Color.FromArgb(135, 200, 255)
        };

        _gridSignatures = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BackgroundColor = Color.FromArgb(22, 25, 34),
            ForeColor = Color.Black,
            RowHeadersVisible = false
        };
        _gridSignatures.Columns.Add("Name", "Signature");
        _gridSignatures.Columns.Add("Source", "Origin");
        _gridSignatures.Columns.Add("Kind", "Resolution");
        _gridSignatures.Columns.Add("Status", "Found");
        _gridSignatures.Columns.Add("Rva", "Resolved RVA");
        _gridSignatures.Columns.Add("Addr", "Address");

        page.Controls.Add(_gridSignatures);
        page.Controls.Add(_lblRawTelemetry);
        page.Controls.Add(bar);
        return page;
    }

    private TabPage BuildBridgeAndToolsTab()
    {
        var page = CreateDarkTab("Injector, Pipe & Web UI");

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(16)
        };

        var lblDesc = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(900, 0),
            ForeColor = Color.FromArgb(185, 195, 215),
            Text = "Technical integrations for packet-hook DLLs, optional CLR injection, and remote browser control."
        };

        var row1 = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 8) };
        var btnInject = CreateButton("Inject DLL into Game...", (_, _) => InjectCustomDll(), Color.FromArgb(95, 80, 190));
        _btnTogglePipe = CreateButton("Start Packet Pipe", (_, _) => TogglePipe());
        _btnToggleWeb = CreateButton("Start Remote Web UI (:2458)", (_, _) => ToggleWeb());
        var btnOpenWeb = CreateButton("Open Web UI in Browser", (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(_webServer.BaseUrl) { UseShellExecute = true }); } catch { }
        });
        row1.Controls.AddRange(new Control[] { btnInject, _btnTogglePipe, _btnToggleWeb, btnOpenWeb });

        var row2 = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 8) };
        var btnStb = CreateButton("Parse LIST_USEITEM.STB...", (_, _) => ParseStb());
        row2.Controls.Add(btnStb);

        panel.Controls.AddRange(new Control[] { lblDesc, row1, row2 });
        page.Controls.Add(panel);
        return page;
    }

    private TabPage BuildShopTab()
    {
        var page = CreateDarkTab("Shop Scanner (0x7C4)");
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8), BackColor = Color.FromArgb(28, 32, 44) };
        bar.Controls.Add(CreateButton("Export Shop Prices CSV...", (_, _) => ExportShopsCsv()));

        _gridShops = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BackgroundColor = Color.FromArgb(22, 25, 34),
            ForeColor = Color.Black,
            RowHeadersVisible = false
        };
        _gridShops.Columns.Add("Time", "Observed");
        _gridShops.Columns.Add("Mode", "Type");
        _gridShops.Columns.Add("ItemId", "Item ID");
        _gridShops.Columns.Add("Name", "Name");
        _gridShops.Columns.Add("Price", "Price (Zulie)");
        _gridShops.Columns.Add("Pos", "Shop Coords");

        page.Controls.Add(_gridShops);
        page.Controls.Add(bar);
        return page;
    }

    private TabPage BuildCatalogTab()
    {
        var page = CreateDarkTab("Full Item Catalog");
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8), BackColor = Color.FromArgb(28, 32, 44) };
        _cmbItemCategory = new ComboBox { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var cat in _database.ItemsByCategory.Keys) _cmbItemCategory.Items.Add(cat);
        if (_cmbItemCategory.Items.Count > 0) _cmbItemCategory.SelectedIndex = 0;
        _cmbItemCategory.SelectedIndexChanged += (_, _) => PopulateItemCatalog();

        _txtItemSearch = new TextBox { Width = 280, PlaceholderText = "Search embedded item catalog..." };
        _txtItemSearch.TextChanged += (_, _) => PopulateItemCatalog();
        bar.Controls.AddRange(new Control[] { _cmbItemCategory, _txtItemSearch });

        _lstItemCatalog = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(16, 19, 26),
            ForeColor = Color.FromArgb(228, 232, 240),
            BorderStyle = BorderStyle.None
        };

        page.Controls.Add(_lstItemCatalog);
        page.Controls.Add(bar);
        return page;
    }

    private TabPage BuildDebugLogTab()
    {
        var page = CreateDarkTab("Full Debug Log");
        _txtDebugLog = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(14, 16, 22),
            ForeColor = Color.FromArgb(160, 225, 175),
            Font = new Font("Consolas", 9f),
            BorderStyle = BorderStyle.None
        };
        page.Controls.Add(_txtDebugLog);
        return page;
    }

    public void UpdateSignatures(IEnumerable<SignatureScanResult> results)
    {
        if (InvokeRequired) { BeginInvoke(() => UpdateSignatures(results)); return; }
        _gridSignatures.Rows.Clear();
        foreach (var r in results)
        {
            _gridSignatures.Rows.Add(
                r.Name,
                r.Source,
                r.Kind.ToString(),
                r.Found ? "YES" : "NO",
                r.Found ? $"0x{r.ResolvedRva:X}" : "-",
                r.Found ? $"0x{r.ResolvedAddress.ToInt64():X}" : "-");
        }
    }

    public void UpdateLiveTelemetry(PlayerState? p)
    {
        if (InvokeRequired) { BeginInvoke(() => UpdateLiveTelemetry(p)); return; }

        if (!_session.IsAttached)
        {
            _lblRawTelemetry.ForeColor = Color.FromArgb(160, 170, 190);
            _lblRawTelemetry.Text = "Raw Memory: Detached";
        }
        else if (p == null)
        {
            _lblRawTelemetry.ForeColor = Color.FromArgb(240, 185, 85);
            _lblRawTelemetry.Text = $"PID {_session.AttachedProcess?.Id} | Player pointer not resolved (offsets need update for this build)";
        }
        else if (!p.HasSaneStats)
        {
            _lblRawTelemetry.ForeColor = Color.FromArgb(245, 130, 110);
            _lblRawTelemetry.Text =
                $"PID {_session.AttachedProcess?.Id} | Offset mismatch detected (Raw HP={p.Hp}/{p.MaxHp}, MP={p.Mp}/{p.MaxMp}) — Use Main Window Hotkey Mode or calibrate offsets.json";
        }
        else
        {
            _lblRawTelemetry.ForeColor = Color.FromArgb(110, 225, 150);
            _lblRawTelemetry.Text =
                $"PID {_session.AttachedProcess?.Id} | {p.Name} | HP: {p.Hp}/{p.MaxHp} ({p.HpPercent:F0}%) | MP: {p.Mp}/{p.MaxMp} | Pos: ({p.Position.X:F0}, {p.Position.Y:F0}, {p.Position.Z:F0}) | Anim: {p.Animation}";
        }

        if (_session.ShopPrices.Count > _gridShops.Rows.Count)
        {
            _gridShops.Rows.Clear();
            foreach (var s in _session.ShopPrices)
                _gridShops.Rows.Add(s.ObservedAtUtc.ToLocalTime().ToString("HH:mm:ss"), s.Mode, s.ItemId, s.ItemName, s.Price.ToString("N0"), $"{s.ShopX:F0},{s.ShopY:F0}");
        }
    }

    public void AppendDebugLog(string line)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => AppendDebugLog(line)); return; }
        _txtDebugLog.AppendText(line + Environment.NewLine);
    }

    private void PopulateSignatureDefaults()
    {
        _gridSignatures.Rows.Clear();
        foreach (var sig in _session.Offsets.Signatures)
            _gridSignatures.Rows.Add(sig.Name, sig.Source, sig.Kind.ToString(), "Pending", "-", "-");
    }

    private void RescanSignatures()
    {
        var proc = _getSelectedProcess();
        if (proc == null) { AppendDebugLog("No process selected."); return; }
        try
        {
            var results = _session.Attach(proc);
            UpdateSignatures(results);
        }
        catch (Exception ex)
        {
            AppendDebugLog($"Rescan error: {ex.Message}");
        }
    }

    private void OpenOffsetsFile()
    {
        string path = Path.Combine(_dataDir, "offsets.json");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(_dataDir);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(_session.Offsets, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void StartMemoryEngine()
    {
        _memoryEngine.Start();
        _btnMemStart.Enabled = false;
        _btnMemStop.Enabled = true;
    }

    private void StopMemoryEngine()
    {
        _memoryEngine.Stop();
        _btnMemStart.Enabled = true;
        _btnMemStop.Enabled = false;
    }

    private void InjectCustomDll()
    {
        var proc = _getSelectedProcess();
        if (proc == null) { AppendDebugLog("Connect to a game process first."); return; }
        using var dlg = new OpenFileDialog { Filter = "DLL files (*.dll)|*.dll" };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            DllInjector.InjectDll(proc, dlg.FileName, out string msg);
            AppendDebugLog(msg);
        }
    }

    private void TogglePipe()
    {
        if (_session.PacketBridge.IsRunning)
        {
            _session.PacketBridge.Stop();
            _btnTogglePipe.Text = "Start Packet Pipe";
        }
        else
        {
            _session.PacketBridge.Start();
            _btnTogglePipe.Text = "Stop Packet Pipe";
        }
    }

    private void ToggleWeb()
    {
        if (_webServer.IsRunning)
        {
            _webServer.Stop();
            _btnToggleWeb.Text = "Start Remote Web UI (:2458)";
        }
        else
        {
            _webServer.Start();
            _btnToggleWeb.Text = "Stop Remote Web UI (:2458)";
        }
    }

    private void ParseStb()
    {
        using var dlg = new OpenFileDialog { Filter = "Rose Online STB (*.stb)|*.stb" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var items = StbReader.ReadUsableRecoveryItems(dlg.FileName);
        AppendDebugLog($"Parsed {items.Count} recovery items from {Path.GetFileName(dlg.FileName)}.");
    }

    private void PopulateItemCatalog()
    {
        if (_cmbItemCategory.SelectedItem is not ItemCategory cat) return;
        _lstItemCatalog.BeginUpdate();
        _lstItemCatalog.Items.Clear();
        foreach (var item in _database.SearchItems(cat, _txtItemSearch.Text, 300))
            _lstItemCatalog.Items.Add(item);
        _lstItemCatalog.EndUpdate();
    }

    private void ExportShopsCsv()
    {
        using var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "shop_prices.csv" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var lines = new List<string> { "ObservedUtc,Mode,ItemId,ItemName,Price,ShopX,ShopY" };
        foreach (var s in _session.ShopPrices)
            lines.Add($"{s.ObservedAtUtc:O},{s.Mode},{s.ItemId},\"{s.ItemName.Replace("\"", "\"\"")}\",{s.Price},{s.ShopX},{s.ShopY}");
        File.WriteAllLines(dlg.FileName, lines);
        AppendDebugLog($"Exported {_session.ShopPrices.Count} shop prices to {dlg.FileName}");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    private static TabPage CreateDarkTab(string title) => new(title)
    {
        BackColor = Color.FromArgb(20, 23, 31),
        ForeColor = Color.FromArgb(232, 236, 245)
    };

    private static Button CreateButton(string text, EventHandler onClick, Color? bg = null)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = bg ?? Color.FromArgb(45, 51, 68),
            ForeColor = Color.White,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(4, 2, 4, 2)
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.Click += onClick;
        return btn;
    }
}
