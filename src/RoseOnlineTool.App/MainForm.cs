using System.Diagnostics;
using System.Text.Json;
using RoseOnlineTool.Core.Actions;
using RoseOnlineTool.Core.Data;
using RoseOnlineTool.Core.Engine;
using RoseOnlineTool.Core.Engine.Navigation;
using RoseOnlineTool.Core.Memory;
using RoseOnlineTool.Core.Models;
using RoseOnlineTool.Core.Offsets;
using RoseOnlineTool.Core.Web;

namespace RoseOnlineTool.App;

public sealed class MainForm : Form
{
    private readonly string _dataDir;
    private readonly OffsetConfig _offsets;
    private readonly GameDatabase _database;
    private readonly GameSession _session;
    private readonly BotEngine _engine;
    private readonly RemoteControlServer _webServer;
    private readonly WaypointRecorder _recorder = new();
    private readonly System.Windows.Forms.Timer _uiTimer;

    // Process & Diagnostics controls
    private ComboBox _cmbProcesses = null!;
    private DataGridView _gridSignatures = null!;
    private Label _lblTelemetry = null!;
    private Button _btnStartBot = null!;
    private Button _btnStopBot = null!;
    private Button _btnTogglePipe = null!;
    private Button _btnToggleWeb = null!;
    private TextBox _txtLog = null!;

    // Combat controls
    private ComboBox _cmbHuntMode = null!;
    private TextBox _txtMonsterSearch = null!;
    private ListBox _lstMonsterCatalog = null!;
    private ListBox _lstMonsterWhitelist = null!;
    private TextBox _txtSkillSearch = null!;
    private ListBox _lstSkillCatalog = null!;
    private ListBox _lstSkillRotation = null!;
    private ComboBox _cmbSkillRole = null!;
    private NumericUpDown _numSkillSlot = null!;
    private NumericUpDown _numSkillCooldown = null!;
    private NumericUpDown _numRadius = null!;
    private NumericUpDown _numRestHp = null!;
    private CheckBox _chkAutoRest = null!;
    private CheckBox _chkNormalAttack = null!;

    // Loot & Catalog controls
    private CheckedListBox _chkLootCategories = null!;
    private ComboBox _cmbItemCategory = null!;
    private TextBox _txtItemSearch = null!;
    private ListBox _lstItemCatalog = null!;
    private CheckBox _chkAutoLoot = null!;

    // Navigation & Party controls
    private ListBox _lstWaypoints = null!;
    private TextBox _txtFollowPlayer = null!;
    private CheckBox _chkFollow = null!;
    private TextBox _txtHealPlayer = null!;
    private ListBox _lstHealPlayers = null!;

    // Packet & Shop controls
    private DataGridView _gridShops = null!;

    public MainForm()
    {
        Text = "Rose Online Tool — Consolidated Suite (WineBotRose + RoseOnlineBot)";
        Size = new Size(1180, 760);
        MinimumSize = new Size(980, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 27, 36);
        ForeColor = Color.FromArgb(232, 236, 245);
        Font = new Font("Segoe UI", 9.5f);

        var appAsm = typeof(MainForm).Assembly;
        LoadEmbeddedWindowIcon(appAsm);

        _dataDir = ResolveDataDirectory();
        _offsets = OffsetConfig.LoadOrEmbedded(Path.Combine(_dataDir, "offsets.json"), appAsm);
        _database = GameDatabase.LoadFromDirectory(_dataDir, appAsm);
        _session = new GameSession(_offsets, _database);
        _engine = new BotEngine(_session, new BotProfile());
        _webServer = new RemoteControlServer(_engine, 2458);

        _session.Log += AppendLog;
        _engine.Log += AppendLog;
        _webServer.Log += AppendLog;

        BuildLayout();
        RefreshProcessList();
        PopulateMonsterCatalog("");
        PopulateSkillCatalog("");
        PopulateItemCatalog();

        AppendLog($"Loaded {_database.TotalLoadedRecords:N0} catalog records from {_dataDir}");
        AppendLog($"Loaded {_offsets.Signatures.Count} consolidated AOB signatures (WineBotRose + RoseOnlineBot).");

        _uiTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _uiTimer.Tick += OnUiTick;
        _uiTimer.Start();
    }

    private static string ResolveDataDirectory()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "Data");
        if (Directory.Exists(local)) return local;
        string parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Data"));
        return Directory.Exists(parent) ? parent : local;
    }

    private void BuildLayout()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterDistance = 540,
            BackColor = Color.FromArgb(34, 38, 50)
        };

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildProcessTab());
        tabs.TabPages.Add(BuildCombatTab());
        tabs.TabPages.Add(BuildLootTab());
        tabs.TabPages.Add(BuildNavigationTab());
        tabs.TabPages.Add(BuildShopTab());

        _txtLog = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(16, 18, 24),
            ForeColor = Color.FromArgb(160, 225, 175),
            Font = new Font("Consolas", 9f),
            BorderStyle = BorderStyle.None
        };

        split.Panel1.Controls.Add(tabs);
        split.Panel2.Controls.Add(_txtLog);
        Controls.Add(split);
        Controls.Add(BuildBrandHeader());
    }

    private void LoadEmbeddedWindowIcon(System.Reflection.Assembly asm)
    {
        try
        {
            using var s = asm.GetManifestResourceStream("RoseOnlineTool.Assets.rose-online.ico");
            if (s != null) Icon = new Icon(s);
        }
        catch { }
    }

    private Panel BuildBrandHeader()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 56,
            BackColor = Color.FromArgb(17, 20, 28),
            Padding = new Padding(10, 6, 12, 6)
        };

        var pic = new PictureBox
        {
            Dock = DockStyle.Left,
            Width = 90,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent
        };
        try
        {
            using var s = typeof(MainForm).Assembly.GetManifestResourceStream("RoseOnlineTool.Assets.rose-online-logo.png");
            if (s != null) pic.Image = Image.FromStream(s);
        }
        catch { }

        var title = new Label
        {
            Dock = DockStyle.Left,
            AutoSize = false,
            Width = 420,
            Text = "  ROSE ONLINE TOOL  •  Consolidated Suite v1.0",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI Semibold", 12f),
            ForeColor = Color.FromArgb(235, 242, 255)
        };

        bool isAdmin = new System.Security.Principal.WindowsPrincipal(
            System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

        var badge = new Label
        {
            Dock = DockStyle.Right,
            Width = 210,
            Text = isAdmin ? "● Administrator Mode" : "○ Standard User (Run as Admin to attach)",
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font("Segoe UI", 8.5f),
            ForeColor = isAdmin ? Color.FromArgb(90, 220, 130) : Color.FromArgb(240, 185, 85)
        };

        header.Controls.Add(title);
        header.Controls.Add(pic);
        header.Controls.Add(badge);
        return header;
    }

    private TabPage BuildProcessTab()
    {
        var page = CreateDarkTab("Process & Diagnostics");

        var topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            Padding = new Padding(8),
            BackColor = Color.FromArgb(30, 34, 46)
        };

        _cmbProcesses = new ComboBox { Width = 240, DropDownStyle = ComboBoxStyle.DropDownList };
        var btnRefresh = CreateButton("Refresh", (_, _) => RefreshProcessList());
        var btnAttach = CreateButton("Attach & Scan", (_, _) => AttachSelectedProcess(), Color.FromArgb(46, 134, 222));
        var btnInject = CreateButton("Inject DLL...", (_, _) => InjectCustomDll());
        var btnNoClip = CreateButton("Enable NoClip", (_, _) => _session.EnableNoClip());
        _btnTogglePipe = CreateButton("Start Packet Pipe", (_, _) => TogglePacketPipe());
        _btnToggleWeb = CreateButton("Start Web UI (:2458)", (_, _) => ToggleWebServer());
        _btnStartBot = CreateButton("Start Bot", (_, _) => StartBot(), Color.FromArgb(46, 160, 67));
        _btnStopBot = CreateButton("Stop Bot", (_, _) => StopBot(), Color.FromArgb(218, 54, 51));
        _btnStopBot.Enabled = false;

        topBar.Controls.AddRange(new Control[]
        {
            _cmbProcesses, btnRefresh, btnAttach, btnInject, btnNoClip,
            _btnTogglePipe, _btnToggleWeb, _btnStartBot, _btnStopBot
        });

        _lblTelemetry = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Text = "Status: Detached | State: Standby | HP: -/- | MP: -/- | Pos: (0, 0, 0) | Anim: Stand",
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            BackColor = Color.FromArgb(20, 23, 30),
            ForeColor = Color.FromArgb(130, 200, 255)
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

        foreach (var sig in _offsets.Signatures)
            _gridSignatures.Rows.Add(sig.Name, sig.Source, sig.Kind.ToString(), "Pending", "-", "-");

        page.Controls.Add(_gridSignatures);
        page.Controls.Add(_lblTelemetry);
        page.Controls.Add(topBar);
        return page;
    }

    private TabPage BuildCombatTab()
    {
        var page = CreateDarkTab("Combat & Skills");

        var settingsBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            Padding = new Padding(8),
            BackColor = Color.FromArgb(30, 34, 46)
        };

        _cmbHuntMode = new ComboBox { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbHuntMode.Items.AddRange(Enum.GetNames<HuntMode>());
        _cmbHuntMode.SelectedIndex = 0;

        _chkNormalAttack = new CheckBox { Text = "Normal Attack", Checked = true, AutoSize = true, Margin = new Padding(8, 6, 8, 0) };
        _chkAutoRest = new CheckBox { Text = "Auto-Rest < HP%", Checked = true, AutoSize = true, Margin = new Padding(8, 6, 4, 0) };
        _numRestHp = new NumericUpDown { Minimum = 10, Maximum = 95, Value = 50, Width = 55 };
        _numRadius = new NumericUpDown { Minimum = 200, Maximum = 10000, Increment = 100, Value = 1500, Width = 75 };
        var btnSetCenter = CreateButton("Set Center = Pos", (_, _) =>
        {
            var p = _session.ReadPlayerState();
            if (p != null)
            {
                _engine.Profile.HuntingCenterX = p.Position.X;
                _engine.Profile.HuntingCenterY = p.Position.Y;
                AppendLog($"Hunting center set to ({p.Position.X:F1}, {p.Position.Y:F1})");
            }
        });
        var btnSaveProfile = CreateButton("Save Profile", (_, _) => SaveProfile());
        var btnLoadProfile = CreateButton("Load Profile", (_, _) => LoadProfile());

        settingsBar.Controls.AddRange(new Control[]
        {
            new Label { Text = "Mode:", AutoSize = true, Margin = new Padding(4, 7, 4, 0) },
            _cmbHuntMode, _chkNormalAttack, _chkAutoRest, _numRestHp,
            new Label { Text = "Radius:", AutoSize = true, Margin = new Padding(8, 7, 4, 0) },
            _numRadius, btnSetCenter, btnSaveProfile, btnLoadProfile
        });

        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, Padding = new Padding(8) };
        for (int i = 0; i < 4; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _txtMonsterSearch = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Search monsters (MonsterList.json)..." };
        _txtMonsterSearch.TextChanged += (_, _) => PopulateMonsterCatalog(_txtMonsterSearch.Text);
        _lstMonsterCatalog = CreateDarkListBox();
        _lstMonsterWhitelist = CreateDarkListBox();

        _lstMonsterCatalog.DoubleClick += (_, _) =>
        {
            if (_lstMonsterCatalog.SelectedItem is CatalogEntry m && _engine.Profile.MonsterWhitelistIds.Add(m.ID))
                _lstMonsterWhitelist.Items.Add(m);
        };
        _lstMonsterWhitelist.DoubleClick += (_, _) =>
        {
            if (_lstMonsterWhitelist.SelectedItem is CatalogEntry m)
            {
                _engine.Profile.MonsterWhitelistIds.Remove(m.ID);
                _lstMonsterWhitelist.Items.Remove(m);
            }
        };

        _txtSkillSearch = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Search skills (SkillList.json)..." };
        _txtSkillSearch.TextChanged += (_, _) => PopulateSkillCatalog(_txtSkillSearch.Text);
        _lstSkillCatalog = CreateDarkListBox();
        _lstSkillRotation = CreateDarkListBox();

        var skillAddBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        _cmbSkillRole = new ComboBox { Width = 92, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbSkillRole.Items.AddRange(Enum.GetNames<SkillRole>());
        _cmbSkillRole.SelectedIndex = 0;
        _numSkillSlot = new NumericUpDown { Minimum = 0, Maximum = 999, Value = 1, Width = 52 };
        _numSkillCooldown = new NumericUpDown { Minimum = 200, Maximum = 60000, Increment = 500, Value = 3000, Width = 66 };
        var btnAddSkill = CreateButton("+", (_, _) => AddSelectedSkill());
        skillAddBar.Controls.AddRange(new Control[] { _cmbSkillRole, _numSkillSlot, _numSkillCooldown, btnAddSkill });

        _lstSkillRotation.DoubleClick += (_, _) =>
        {
            int idx = _lstSkillRotation.SelectedIndex;
            if (idx >= 0 && idx < _engine.Profile.Skills.Count)
            {
                _engine.Profile.Skills.RemoveAt(idx);
                _lstSkillRotation.Items.RemoveAt(idx);
            }
        };

        table.Controls.Add(_txtMonsterSearch, 0, 0);
        table.Controls.Add(new Label { Text = "Target Whitelist (dbl-click to remove)", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 1, 0);
        table.Controls.Add(_txtSkillSearch, 2, 0);
        table.Controls.Add(skillAddBar, 3, 0);

        table.Controls.Add(_lstMonsterCatalog, 0, 1);
        table.Controls.Add(_lstMonsterWhitelist, 1, 1);
        table.Controls.Add(_lstSkillCatalog, 2, 1);
        table.Controls.Add(_lstSkillRotation, 3, 1);

        page.Controls.Add(table);
        page.Controls.Add(settingsBar);
        return page;
    }

    private TabPage BuildLootTab()
    {
        var page = CreateDarkTab("Loot & Item Catalog");

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8), BackColor = Color.FromArgb(30, 34, 46) };
        _chkAutoLoot = new CheckBox { Text = "Enable Auto-Loot", Checked = true, AutoSize = true, Margin = new Padding(4, 6, 12, 0) };
        _cmbItemCategory = new ComboBox { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var cat in _database.ItemsByCategory.Keys) _cmbItemCategory.Items.Add(cat);
        if (_cmbItemCategory.Items.Count > 0) _cmbItemCategory.SelectedIndex = 0;
        _cmbItemCategory.SelectedIndexChanged += (_, _) => PopulateItemCatalog();

        _txtItemSearch = new TextBox { Width = 240, PlaceholderText = "Search items..." };
        _txtItemSearch.TextChanged += (_, _) => PopulateItemCatalog();

        var btnLoadStb = CreateButton("Parse LIST_USEITEM.STB...", (_, _) => LoadStbFile());
        top.Controls.AddRange(new Control[] { _chkAutoLoot, _cmbItemCategory, _txtItemSearch, btnLoadStb });

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 260 };
        _chkLootCategories = new CheckedListBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(18, 21, 29),
            ForeColor = Color.White,
            CheckOnClick = true
        };
        foreach (ItemCategory cat in Enum.GetValues<ItemCategory>())
        {
            if (cat == ItemCategory.Unknown) continue;
            _chkLootCategories.Items.Add(cat, _engine.Profile.QuickLootCategories.Contains(cat));
        }

        _lstItemCatalog = CreateDarkListBox();
        split.Panel1.Controls.Add(_chkLootCategories);
        split.Panel2.Controls.Add(_lstItemCatalog);

        page.Controls.Add(split);
        page.Controls.Add(top);
        return page;
    }

    private TabPage BuildNavigationTab()
    {
        var page = CreateDarkTab("Navigation & Party");

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8), BackColor = Color.FromArgb(30, 34, 46) };
        var btnRecStart = CreateButton("Record Waypoints", (_, _) => { _recorder.Start(); AppendLog("Waypoint recording started."); });
        var btnRecStop = CreateButton("Stop Recording", (_, _) => { _recorder.Stop(); SyncWaypointsToProfile(); AppendLog($"Stopped recording ({_recorder.Waypoints.Count} pts)."); });
        var btnSaveWp = CreateButton("Save Waypoints", (_, _) => SaveWaypoints());
        var btnLoadWp = CreateButton("Load Waypoints", (_, _) => LoadWaypoints());

        _chkFollow = new CheckBox { Text = "Follow:", AutoSize = true, Margin = new Padding(12, 6, 4, 0) };
        _txtFollowPlayer = new TextBox { Width = 140, PlaceholderText = "Leader name" };
        top.Controls.AddRange(new Control[] { btnRecStart, btnRecStop, btnSaveWp, btnLoadWp, _chkFollow, _txtFollowPlayer });

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 540 };
        _lstWaypoints = CreateDarkListBox();

        var healPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        var healBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38 };
        _txtHealPlayer = new TextBox { Width = 180, PlaceholderText = "Party member to heal" };
        var btnAddHeal = CreateButton("Add Healer Target", (_, _) =>
        {
            var name = _txtHealPlayer.Text.Trim();
            if (!string.IsNullOrEmpty(name) && !_engine.Profile.PlayersToHeal.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                _engine.Profile.PlayersToHeal.Add(name);
                _lstHealPlayers.Items.Add(name);
                _txtHealPlayer.Clear();
            }
        });
        healBar.Controls.AddRange(new Control[] { _txtHealPlayer, btnAddHeal });
        _lstHealPlayers = CreateDarkListBox();
        healPanel.Controls.Add(_lstHealPlayers);
        healPanel.Controls.Add(healBar);

        split.Panel1.Controls.Add(_lstWaypoints);
        split.Panel2.Controls.Add(healPanel);
        page.Controls.Add(split);
        page.Controls.Add(top);
        return page;
    }

    private TabPage BuildShopTab()
    {
        var page = CreateDarkTab("Shop Scanner (0x7C4)");

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8), BackColor = Color.FromArgb(30, 34, 46) };
        var btnExport = CreateButton("Export CSV...", (_, _) => ExportShopsCsv());
        top.Controls.Add(btnExport);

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
        page.Controls.Add(top);
        return page;
    }

    private void RefreshProcessList()
    {
        _cmbProcesses.Items.Clear();
        var procs = Process.GetProcessesByName(_offsets.ProcessName);
        foreach (var p in procs)
            _cmbProcesses.Items.Add(new ProcessItem(p));

        if (_cmbProcesses.Items.Count > 0)
            _cmbProcesses.SelectedIndex = 0;
    }

    private void AttachSelectedProcess()
    {
        if (_cmbProcesses.SelectedItem is not ProcessItem item)
        {
            AppendLog($"No '{_offsets.ProcessName}.exe' process found. Launch the game and click Refresh.");
            return;
        }

        try
        {
            var results = _session.Attach(item.Process);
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
        catch (Exception ex)
        {
            AppendLog($"Attach failed: {ex.Message}");
        }
    }

    private void InjectCustomDll()
    {
        if (_cmbProcesses.SelectedItem is not ProcessItem item)
        {
            AppendLog("Select a target process first.");
            return;
        }
        using var dlg = new OpenFileDialog { Filter = "DLL files (*.dll)|*.dll" };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            DllInjector.InjectDll(item.Process, dlg.FileName, out string msg);
            AppendLog(msg);
        }
    }

    private void TogglePacketPipe()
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

    private void ToggleWebServer()
    {
        if (_webServer.IsRunning)
        {
            _webServer.Stop();
            _btnToggleWeb.Text = "Start Web UI (:2458)";
        }
        else
        {
            _webServer.Start();
            _btnToggleWeb.Text = "Stop Web UI (:2458)";
        }
    }

    private void StartBot()
    {
        SyncProfileFromUi();
        _engine.Start();
        _btnStartBot.Enabled = false;
        _btnStopBot.Enabled = true;
    }

    private void StopBot()
    {
        _engine.Stop();
        _btnStartBot.Enabled = true;
        _btnStopBot.Enabled = false;
    }

    private void SyncProfileFromUi()
    {
        var p = _engine.Profile;
        if (Enum.TryParse<HuntMode>(_cmbHuntMode.SelectedItem?.ToString(), out var mode))
            p.HuntMode = mode;
        p.UseNormalAttack = _chkNormalAttack.Checked;
        p.AutoRestEnabled = _chkAutoRest.Checked;
        p.RestBelowHpPercent = (float)_numRestHp.Value;
        p.HuntingRadius = (float)_numRadius.Value;
        p.AutoLootEnabled = _chkAutoLoot.Checked;
        p.FollowEnabled = _chkFollow.Checked;
        p.FollowPlayerName = _txtFollowPlayer.Text.Trim();

        p.QuickLootCategories.Clear();
        foreach (var item in _chkLootCategories.CheckedItems)
        {
            if (item is ItemCategory cat) p.QuickLootCategories.Add(cat);
        }
    }

    private void AddSelectedSkill()
    {
        if (_lstSkillCatalog.SelectedItem is not CatalogEntry entry) return;
        Enum.TryParse<SkillRole>(_cmbSkillRole.SelectedItem?.ToString(), out var role);
        var cfg = new SkillConfig
        {
            SkillId = entry.ID,
            Name = entry.BestName,
            Role = role,
            Slot = (short)_numSkillSlot.Value,
            CooldownMs = (int)_numSkillCooldown.Value
        };
        _engine.Profile.Skills.Add(cfg);
        _lstSkillRotation.Items.Add($"[{cfg.Role}] Slot {cfg.Slot}: {cfg.Name} ({cfg.CooldownMs}ms)");
    }

    private void PopulateMonsterCatalog(string query)
    {
        _lstMonsterCatalog.BeginUpdate();
        _lstMonsterCatalog.Items.Clear();
        foreach (var m in _database.SearchMonsters(query, 250))
            _lstMonsterCatalog.Items.Add(m);
        _lstMonsterCatalog.EndUpdate();
    }

    private void PopulateSkillCatalog(string query)
    {
        _lstSkillCatalog.BeginUpdate();
        _lstSkillCatalog.Items.Clear();
        foreach (var s in _database.SearchSkills(query, 250))
            _lstSkillCatalog.Items.Add(s);
        _lstSkillCatalog.EndUpdate();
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

    private void LoadStbFile()
    {
        using var dlg = new OpenFileDialog { Filter = "Rose Online STB (*.stb)|*.stb" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var items = StbReader.ReadUsableRecoveryItems(dlg.FileName);
        AppendLog($"Parsed {items.Count} recovery items from {Path.GetFileName(dlg.FileName)}.");
    }

    private void SaveProfile()
    {
        SyncProfileFromUi();
        using var dlg = new SaveFileDialog { Filter = "JSON Profile (*.json)|*.json", FileName = "profile.json" };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_engine.Profile, new JsonSerializerOptions { WriteIndented = true }));
            AppendLog($"Saved profile to {dlg.FileName}");
        }
    }

    private void LoadProfile()
    {
        using var dlg = new OpenFileDialog { Filter = "JSON Profile (*.json)|*.json" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var loaded = JsonSerializer.Deserialize<BotProfile>(File.ReadAllText(dlg.FileName));
        if (loaded == null) return;
        _engine.UpdateProfile(loaded);
        AppendLog($"Loaded profile '{loaded.ProfileName}' ({loaded.Skills.Count} skills, {loaded.MonsterWhitelistIds.Count} whitelisted mobs).");
    }

    private void SyncWaypointsToProfile()
    {
        _engine.Profile.Waypoints = _recorder.Waypoints.ToList();
        _lstWaypoints.Items.Clear();
        foreach (var wp in _engine.Profile.Waypoints) _lstWaypoints.Items.Add(wp);
    }

    private void SaveWaypoints()
    {
        using var dlg = new SaveFileDialog { Filter = "JSON Waypoints (*.json)|*.json", FileName = "waypoints.json" };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            WaypointRecorder.SaveToFile(_engine.Profile.Waypoints, dlg.FileName);
            AppendLog($"Saved {_engine.Profile.Waypoints.Count} waypoints.");
        }
    }

    private void LoadWaypoints()
    {
        using var dlg = new OpenFileDialog { Filter = "JSON Waypoints (*.json)|*.json" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        _engine.Profile.Waypoints = WaypointRecorder.LoadFromFile(dlg.FileName);
        _lstWaypoints.Items.Clear();
        foreach (var wp in _engine.Profile.Waypoints) _lstWaypoints.Items.Add(wp);
        AppendLog($"Loaded {_engine.Profile.Waypoints.Count} waypoints.");
    }

    private void ExportShopsCsv()
    {
        using var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "shop_prices.csv" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var lines = new List<string> { "ObservedUtc,Mode,ItemId,ItemName,Price,ShopX,ShopY" };
        foreach (var s in _session.ShopPrices)
            lines.Add($"{s.ObservedAtUtc:O},{s.Mode},{s.ItemId},\"{s.ItemName.Replace("\"", "\"\"")}\",{s.Price},{s.ShopX},{s.ShopY}");
        File.WriteAllLines(dlg.FileName, lines);
        AppendLog($"Exported {_session.ShopPrices.Count} shop prices to {dlg.FileName}");
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        if (_session.IsAttached)
        {
            var p = _session.ReadPlayerState();
            if (p != null)
            {
                _lblTelemetry.Text =
                    $"PID {_session.AttachedProcess?.Id} | State: {_engine.CurrentState} | {p.Name} | " +
                    $"HP: {p.Hp}/{p.MaxHp} ({p.HpPercent:F0}%) | MP: {p.Mp}/{p.MaxMp} | " +
                    $"Pos: ({p.Position.X:F0}, {p.Position.Y:F0}, {p.Position.Z:F0}) | Anim: {p.Animation}";

                if (_recorder.IsRecording && _recorder.TryRecord(p.Position))
                    _lstWaypoints.Items.Add(_recorder.Waypoints[^1]);
            }
        }

        if (_session.ShopPrices.Count > _gridShops.Rows.Count)
        {
            _gridShops.Rows.Clear();
            foreach (var s in _session.ShopPrices)
                _gridShops.Rows.Add(s.ObservedAtUtc.ToLocalTime().ToString("HH:mm:ss"), s.Mode, s.ItemId, s.ItemName, s.Price.ToString("N0"), $"{s.ShopX:F0},{s.ShopY:F0}");
        }
    }

    private void AppendLog(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(message));
            return;
        }
        _txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _uiTimer.Stop();
        _webServer.Dispose();
        _engine.Dispose();
        _session.Dispose();
        base.OnFormClosing(e);
    }

    private static TabPage CreateDarkTab(string title) => new(title)
    {
        BackColor = Color.FromArgb(24, 27, 36),
        ForeColor = Color.FromArgb(232, 236, 245)
    };

    private static ListBox CreateDarkListBox() => new()
    {
        Dock = DockStyle.Fill,
        BackColor = Color.FromArgb(18, 21, 29),
        ForeColor = Color.FromArgb(228, 232, 240),
        BorderStyle = BorderStyle.FixedSingle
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
            Padding = new Padding(6, 2, 6, 2),
            Margin = new Padding(4, 2, 4, 2)
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.Click += onClick;
        return btn;
    }

    private sealed record ProcessItem(Process Process)
    {
        public override string ToString() => $"{Process.ProcessName}.exe (PID: {Process.Id})";
    }
}
