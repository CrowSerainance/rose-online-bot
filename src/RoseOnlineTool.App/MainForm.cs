using System.Diagnostics;
using System.Text.Json;
using RoseOnlineTool.Core.Actions;
using RoseOnlineTool.Core.Data;
using RoseOnlineTool.Core.Engine;
using RoseOnlineTool.Core.Engine.Navigation;
using RoseOnlineTool.Core.Models;
using RoseOnlineTool.Core.Offsets;
using RoseOnlineTool.Core.Vision;
using RoseOnlineTool.Core.Web;

namespace RoseOnlineTool.App;

public sealed class MainForm : Form
{
    private readonly string _dataDir;
    private readonly OffsetConfig _offsets;
    private readonly GameDatabase _database;
    private readonly GameSession _session;
    private readonly BotEngine _memoryEngine;
    private readonly WindowInputBackend _inputBackend;
    private readonly ScreenVisionReader _visionReader;
    private readonly SimpleActionRunner _actionRunner;
    private readonly RemoteControlServer _webServer;
    private readonly WaypointRecorder _recorder = new();
    private readonly System.Windows.Forms.Timer _uiTimer;
    private AdvancedWindow? _advancedWindow;
    private bool _pollingHud;

    // Connection & Primary Controls
    private ComboBox _cmbProcesses = null!;
    private Button _btnStart = null!;
    private Button _btnStop = null!;
    private Label _lblStatusBanner = null!;
    private TextBox _txtActivity = null!;

    // Live Vision HUD Strip (Quick Actions)
    private Label _lblMonsterReadout = null!;
    private ProgressBar _barMonsterHp = null!;
    private Label _lblPlayerReadout = null!;
    private ProgressBar _barPlayerHp = null!;
    private Label _lblTargetFilterSummary = null!;

    // Simple Action Dashboard Controls
    private CheckBox _chkTarget = null!;
    private ComboBox _cmbTargetKey = null!;
    private NumericUpDown _numTargetMs = null!;

    private CheckBox _chkAttack = null!;
    private ComboBox _cmbAttackKey = null!;
    private NumericUpDown _numAttackMs = null!;

    private CheckBox _chkLoot = null!;
    private ComboBox _cmbLootKey = null!;
    private NumericUpDown _numLootCount = null!;

    private CheckBox _chkCircleRoam = null!;
    private TrackBar _trkRoamRadius = null!;
    private Label _lblRoamRadiusVal = null!;
    private CheckBox _chkVisionTargetFilter = null!;

    private readonly CheckBox[] _chkSkill = new CheckBox[4];
    private readonly ComboBox[] _cmbSkillKey = new ComboBox[4];
    private readonly NumericUpDown[] _numSkillCd = new NumericUpDown[4];

    private CheckBox _chkHpPot = null!;
    private ComboBox _cmbHpKey = null!;
    private NumericUpDown _numHpPct = null!;

    private CheckBox _chkMpPot = null!;
    private ComboBox _cmbMpKey = null!;
    private NumericUpDown _numMpPct = null!;

    private CheckBox _chkBuff = null!;
    private ComboBox _cmbBuffKey = null!;
    private NumericUpDown _numBuffSec = null!;

    // Catalog & Party Controls
    private TextBox _txtMonsterSearch = null!;
    private ListBox _lstMonsterCatalog = null!;
    private ListBox _lstMonsterWhitelist = null!;
    private TextBox _txtSkillSearch = null!;
    private ListBox _lstSkillCatalog = null!;
    private ListBox _lstWaypoints = null!;
    private TextBox _txtFollowPlayer = null!;
    private CheckBox _chkFollow = null!;
    private TextBox _txtHealPlayer = null!;
    private ListBox _lstHealPlayers = null!;

    public MainForm()
    {
        Text = "Rose Online Tool";
        Size = new Size(1060, 720);
        MinimumSize = new Size(940, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(22, 25, 34);
        ForeColor = Color.FromArgb(234, 238, 246);
        Font = new Font("Segoe UI", 9.5f);

        var appAsm = typeof(MainForm).Assembly;
        LoadEmbeddedWindowIcon(appAsm);

        _dataDir = ResolveDataDirectory();
        _offsets = OffsetConfig.LoadOrEmbedded(Path.Combine(_dataDir, "offsets.json"), appAsm);
        _database = GameDatabase.LoadFromDirectory(_dataDir, appAsm);
        _session = new GameSession(_offsets, _database);
        _memoryEngine = new BotEngine(_session, new BotProfile());
        _inputBackend = new WindowInputBackend();
        _visionReader = new ScreenVisionReader();
        _actionRunner = new SimpleActionRunner(_inputBackend, _visionReader, GetWhitelistedMonsterCoreNames);
        _webServer = new RemoteControlServer(_memoryEngine, 2458);

        _session.Log += LogMessage;
        _memoryEngine.Log += LogMessage;
        _inputBackend.Log += LogMessage;
        _actionRunner.Log += LogMessage;
        _webServer.Log += LogMessage;

        BuildLayout();
        RefreshProcessList();
        PopulateMonsterCatalog("");
        PopulateSkillCatalog("");

        LogMessage($"Ready — {_database.TotalLoadedRecords:N0} game records loaded. Select trose.exe and click Connect to Game.");

        _uiTimer = new System.Windows.Forms.Timer { Interval = 600 };
        _uiTimer.Tick += OnUiTick;
        _uiTimer.Start();
    }

    private IReadOnlyCollection<string> GetWhitelistedMonsterCoreNames()
    {
        var names = new List<string>();
        foreach (int id in _memoryEngine.Profile.MonsterWhitelistIds)
        {
            if (_database.Monsters.TryGetValue(id, out var entry))
            {
                string core = ScreenVisionReader.ExtractCoreMonsterName(entry.BestName);
                if (!string.IsNullOrWhiteSpace(core))
                    names.Add(core);
            }
        }
        return names;
    }

    private static string ResolveDataDirectory()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "Data");
        if (Directory.Exists(local)) return local;
        string parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Data"));
        return Directory.Exists(parent) ? parent : local;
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

    private void BuildLayout()
    {
        var mainContainer = new Panel { Dock = DockStyle.Fill };

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildDashboardTab());
        tabs.TabPages.Add(BuildCatalogTab());
        tabs.TabPages.Add(BuildPartyWaypointsTab());

        _txtActivity = new TextBox
        {
            Dock = DockStyle.Bottom,
            Height = 100,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(15, 17, 23),
            ForeColor = Color.FromArgb(165, 225, 180),
            Font = new Font("Consolas", 9f),
            BorderStyle = BorderStyle.FixedSingle
        };

        mainContainer.Controls.Add(tabs);
        mainContainer.Controls.Add(_txtActivity);

        Controls.Add(mainContainer);
        Controls.Add(BuildControlStrip());
        Controls.Add(BuildBrandHeader());
    }

    private Panel BuildBrandHeader()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 54,
            BackColor = Color.FromArgb(16, 19, 27),
            Padding = new Padding(12, 6, 12, 6)
        };

        var pic = new PictureBox
        {
            Dock = DockStyle.Left,
            Width = 84,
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
            Width = 340,
            Text = "  ROSE ONLINE TOOL",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI Semibold", 13f),
            ForeColor = Color.FromArgb(238, 244, 255)
        };

        var btnAdvanced = CreateButton("Advanced / Technical...", (_, _) => OpenAdvancedWindow(), Color.FromArgb(52, 60, 82));
        btnAdvanced.Dock = DockStyle.Right;
        btnAdvanced.Width = 175;
        btnAdvanced.Height = 36;

        bool isAdmin = new System.Security.Principal.WindowsPrincipal(
            System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

        var badge = new Label
        {
            Dock = DockStyle.Right,
            Width = 155,
            Text = isAdmin ? "● Administrator   " : "○ Standard User   ",
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font("Segoe UI", 8.8f),
            ForeColor = isAdmin ? Color.FromArgb(95, 220, 135) : Color.FromArgb(240, 185, 85)
        };

        header.Controls.Add(title);
        header.Controls.Add(pic);
        header.Controls.Add(badge);
        header.Controls.Add(btnAdvanced);
        return header;
    }

    private Panel BuildControlStrip()
    {
        var strip = new Panel
        {
            Dock = DockStyle.Top,
            Height = 80,
            BackColor = Color.FromArgb(28, 32, 44),
            Padding = new Padding(12, 8, 12, 6)
        };

        var row = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false };

        _cmbProcesses = new ComboBox { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 4, 6, 0) };
        var btnRefresh = CreateButton("Refresh", (_, _) => RefreshProcessList());
        var btnConnect = CreateButton("Connect to Game", (_, _) => ConnectSelectedProcess(), Color.FromArgb(46, 134, 222));

        _btnStart = CreateButton("Start Hunt", (_, _) => StartSimpleBot(), Color.FromArgb(46, 160, 67));
        _btnStart.Width = 110;
        _btnStop = CreateButton("Stop", (_, _) => StopSimpleBot(), Color.FromArgb(218, 54, 51));
        _btnStop.Width = 90;
        _btnStop.Enabled = false;

        var btnSave = CreateButton("Save Setup", (_, _) => SaveSetup());
        var btnLoad = CreateButton("Load Setup", (_, _) => LoadSetup());

        row.Controls.AddRange(new Control[] { _cmbProcesses, btnRefresh, btnConnect, _btnStart, _btnStop, btnSave, btnLoad });

        _lblStatusBanner = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 22,
            Text = "Disconnected — Launch Rose Online (trose.exe) and click Connect to Game.",
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(165, 185, 215),
            Font = new Font("Segoe UI", 9f)
        };

        strip.Controls.Add(row);
        strip.Controls.Add(_lblStatusBanner);
        return strip;
    }

    private TabPage BuildDashboardTab()
    {
        var page = CreateDarkTab("Quick Actions");

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 3,
            Padding = new Padding(10)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33f));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        // Row 0: Live HUD Vision Strip (Monster HP + Player HP + Target List Summary)
        var hudStrip = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            BackColor = Color.FromArgb(18, 22, 32),
            Padding = new Padding(10, 6, 10, 6)
        };
        hudStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
        hudStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));
        hudStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        var monBox = new Panel { Dock = DockStyle.Fill };
        _lblMonsterReadout = new Label { Dock = DockStyle.Top, Height = 20, Text = "Target Monster: None (0%)", ForeColor = Color.FromArgb(255, 155, 145), Font = new Font("Segoe UI Semibold", 9f) };
        _barMonsterHp = new ProgressBar { Dock = DockStyle.Bottom, Height = 16, Minimum = 0, Maximum = 100, Value = 0 };
        monBox.Controls.Add(_lblMonsterReadout);
        monBox.Controls.Add(_barMonsterHp);

        var plyBox = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 0) };
        _lblPlayerReadout = new Label { Dock = DockStyle.Top, Height = 20, Text = "Your HP: --%  |  MP: --%", ForeColor = Color.FromArgb(135, 220, 165), Font = new Font("Segoe UI Semibold", 9f) };
        _barPlayerHp = new ProgressBar { Dock = DockStyle.Bottom, Height = 16, Minimum = 0, Maximum = 100, Value = 100 };
        plyBox.Controls.Add(_lblPlayerReadout);
        plyBox.Controls.Add(_barPlayerHp);

        var filterBox = new Panel { Dock = DockStyle.Fill };
        _lblTargetFilterSummary = new Label { Dock = DockStyle.Top, Height = 22, Text = "Target List: Any Monster", ForeColor = Color.FromArgb(150, 195, 255), Font = new Font("Segoe UI", 8.8f) };
        var btnReadHud = CreateButton("Read Monster HP Now", async (_, _) => await PollHudToUiAsync(), Color.FromArgb(58, 72, 105));
        btnReadHud.Dock = DockStyle.Bottom;
        btnReadHud.Height = 24;
        filterBox.Controls.Add(_lblTargetFilterSummary);
        filterBox.Controls.Add(btnReadHud);

        hudStrip.Controls.Add(monBox, 0, 0);
        hudStrip.Controls.Add(plyBox, 1, 0);
        hudStrip.Controls.Add(filterBox, 2, 0);

        // Card 1: Combat, Auto-Loot & Circle Roam
        var cardCombat = CreateCard("1. Hunt, Auto-Loot & Circle Roam");
        var flCombat = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8, 4, 8, 4) };

        (_chkTarget, _cmbTargetKey, _numTargetMs) = AddActionRow(flCombat, "Target Key", true, "Tab", 1200, 200, 15000, "ms");
        (_chkAttack, _cmbAttackKey, _numAttackMs) = AddActionRow(flCombat, "Attack Key", true, "F1", 600, 150, 5000, "ms");
        (_chkLoot, _cmbLootKey, _numLootCount) = AddActionRow(flCombat, "Loot on Kill", true, "Space", 3, 1, 8, "x");

        _chkVisionTargetFilter = new CheckBox
        {
            Text = "Read Monster HP & Match Target List",
            Checked = true,
            AutoSize = true,
            ForeColor = Color.FromArgb(220, 232, 250),
            Margin = new Padding(2, 6, 2, 2)
        };
        flCombat.Controls.Add(_chkVisionTargetFilter);

        var roamRow = new FlowLayoutPanel { Width = 300, Height = 36, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        _chkCircleRoam = new CheckBox { Text = "Circle Roam", Checked = true, Width = 96, Margin = new Padding(2, 6, 4, 0) };
        _trkRoamRadius = new TrackBar { Minimum = 5, Maximum = 20, Value = 12, TickFrequency = 5, Width = 125, Height = 28 };
        _lblRoamRadiusVal = new Label { Text = "r = 12", Width = 48, Margin = new Padding(4, 7, 0, 0), ForeColor = Color.FromArgb(145, 215, 255) };
        _trkRoamRadius.ValueChanged += (_, _) => _lblRoamRadiusVal.Text = $"r = {_trkRoamRadius.Value}";
        roamRow.Controls.AddRange(new Control[] { _chkCircleRoam, _trkRoamRadius, _lblRoamRadiusVal });
        flCombat.Controls.Add(roamRow);
        cardCombat.Controls.Add(flCombat);

        // Card 2: Skill Rotation
        var cardSkills = CreateCard("2. Skill Rotation");
        var flSkills = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8, 4, 8, 4) };
        string[] defaultKeys = { "F2", "F3", "F4", "F5" };
        int[] defaultCds = { 4, 8, 12, 20 };
        for (int i = 0; i < 4; i++)
        {
            (_chkSkill[i], _cmbSkillKey[i], _numSkillCd[i]) = AddActionRow(flSkills, $"Skill {i + 1}", i == 0, defaultKeys[i], defaultCds[i], 1, 300, "sec");
        }
        cardSkills.Controls.Add(flSkills);

        // Card 3: Potions & Buffs (HP/MP % based)
        var cardSupport = CreateCard("3. Potions (HP/MP %) & Buff");
        var flSupport = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8, 4, 8, 4) };
        (_chkHpPot, _cmbHpKey, _numHpPct) = AddActionRow(flSupport, "HP Pot <", false, "F9", 65, 10, 95, "%");
        (_chkMpPot, _cmbMpKey, _numMpPct) = AddActionRow(flSupport, "MP Pot <", false, "F10", 40, 10, 95, "%");
        (_chkBuff, _cmbBuffKey, _numBuffSec) = AddActionRow(flSupport, "Auto-Buff", false, "F8", 120, 5, 1800, "sec");
        cardSupport.Controls.Add(flSupport);

        // Row 2: Quick Test Strip
        var testBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(26, 30, 40),
            Padding = new Padding(8, 5, 8, 5)
        };
        testBar.Controls.Add(new Label { Text = "Quick Test:", AutoSize = true, Margin = new Padding(4, 7, 8, 0), ForeColor = Color.FromArgb(165, 180, 205) });
        testBar.Controls.Add(CreateButton("Send Target", (_, _) => TestKey(_cmbTargetKey.Text, "Target")));
        testBar.Controls.Add(CreateButton("Send Attack", (_, _) => TestKey(_cmbAttackKey.Text, "Attack")));
        testBar.Controls.Add(CreateButton("Send Skill 1", (_, _) => TestKey(_cmbSkillKey[0].Text, "Skill 1")));
        testBar.Controls.Add(CreateButton("Send Loot", (_, _) => TestKey(_cmbLootKey.Text, "Loot")));
        testBar.Controls.Add(CreateButton("Test Roam Step", (_, _) =>
        {
            if (!_inputBackend.HasValidWindow) { LogMessage("Connect to game first."); return; }
            _inputBackend.SendClickNormalized(0.62f, 0.50f);
            LogMessage("Sent test circle roam click.");
        }));

        grid.Controls.Add(hudStrip, 0, 0);
        grid.SetColumnSpan(hudStrip, 3);
        grid.Controls.Add(cardCombat, 0, 1);
        grid.Controls.Add(cardSkills, 1, 1);
        grid.Controls.Add(cardSupport, 2, 1);
        grid.Controls.Add(testBar, 0, 2);
        grid.SetColumnSpan(testBar, 3);

        page.Controls.Add(grid);
        return page;
    }

    private TabPage BuildCatalogTab()
    {
        var page = CreateDarkTab("Monsters & Skills");
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Padding = new Padding(10) };
        for (int i = 0; i < 3; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _txtMonsterSearch = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Search monsters..." };
        _txtMonsterSearch.TextChanged += (_, _) => PopulateMonsterCatalog(_txtMonsterSearch.Text);
        _lstMonsterCatalog = CreateDarkListBox();
        _lstMonsterWhitelist = CreateDarkListBox();

        _lstMonsterCatalog.DoubleClick += (_, _) =>
        {
            if (_lstMonsterCatalog.SelectedItem is CatalogEntry m && _memoryEngine.Profile.MonsterWhitelistIds.Add(m.ID))
            {
                _lstMonsterWhitelist.Items.Add(m);
                UpdateTargetFilterSummary();
            }
        };
        _lstMonsterWhitelist.DoubleClick += (_, _) =>
        {
            if (_lstMonsterWhitelist.SelectedItem is CatalogEntry m)
            {
                _memoryEngine.Profile.MonsterWhitelistIds.Remove(m.ID);
                _lstMonsterWhitelist.Items.Remove(m);
                UpdateTargetFilterSummary();
            }
        };

        _txtSkillSearch = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Search skills..." };
        _txtSkillSearch.TextChanged += (_, _) => PopulateSkillCatalog(_txtSkillSearch.Text);
        _lstSkillCatalog = CreateDarkListBox();

        table.Controls.Add(_txtMonsterSearch, 0, 0);
        table.Controls.Add(new Label { Text = "Target List (double-click to add/remove)", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 1, 0);
        table.Controls.Add(_txtSkillSearch, 2, 0);
        table.Controls.Add(_lstMonsterCatalog, 0, 1);
        table.Controls.Add(_lstMonsterWhitelist, 1, 1);
        table.Controls.Add(_lstSkillCatalog, 2, 1);

        page.Controls.Add(table);
        return page;
    }

    private TabPage BuildPartyWaypointsTab()
    {
        var page = CreateDarkTab("Party & Waypoints");

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8), BackColor = Color.FromArgb(28, 32, 44) };
        top.Controls.Add(CreateButton("Record Waypoints", (_, _) => { _recorder.Start(); LogMessage("Waypoint recording started."); }));
        top.Controls.Add(CreateButton("Stop Recording", (_, _) => { _recorder.Stop(); SyncWaypoints(); LogMessage($"Saved {_recorder.Waypoints.Count} waypoints."); }));
        top.Controls.Add(CreateButton("Save Waypoints", (_, _) => SaveWaypoints()));
        top.Controls.Add(CreateButton("Load Waypoints", (_, _) => LoadWaypoints()));

        _chkFollow = new CheckBox { Text = "Follow:", AutoSize = true, Margin = new Padding(12, 7, 4, 0) };
        _txtFollowPlayer = new TextBox { Width = 140, PlaceholderText = "Leader name" };
        top.Controls.Add(_chkFollow);
        top.Controls.Add(_txtFollowPlayer);

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 480 };
        _lstWaypoints = CreateDarkListBox();

        var healPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        var healBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38 };
        _txtHealPlayer = new TextBox { Width = 180, PlaceholderText = "Party member to heal" };
        healBar.Controls.Add(_txtHealPlayer);
        healBar.Controls.Add(CreateButton("Add Ally", (_, _) =>
        {
            string name = _txtHealPlayer.Text.Trim();
            if (!string.IsNullOrEmpty(name) && !_memoryEngine.Profile.PlayersToHeal.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                _memoryEngine.Profile.PlayersToHeal.Add(name);
                _lstHealPlayers.Items.Add(name);
                _txtHealPlayer.Clear();
            }
        }));
        _lstHealPlayers = CreateDarkListBox();
        healPanel.Controls.Add(_lstHealPlayers);
        healPanel.Controls.Add(healBar);

        split.Panel1.Controls.Add(_lstWaypoints);
        split.Panel2.Controls.Add(healPanel);

        page.Controls.Add(split);
        page.Controls.Add(top);
        return page;
    }

    private (CheckBox chk, ComboBox keyBox, NumericUpDown num) AddActionRow(
        FlowLayoutPanel parent, string label, bool enabled, string defaultKey, int defaultVal, int min, int max, string unit)
    {
        var row = new FlowLayoutPanel { Width = 300, Height = 32, WrapContents = false, Margin = new Padding(0, 3, 0, 3) };
        var chk = new CheckBox { Text = label, Checked = enabled, Width = 104, Margin = new Padding(0, 5, 4, 0) };
        var cmb = new ComboBox { Width = 68, DropDownStyle = ComboBoxStyle.DropDownList };
        cmb.Items.AddRange(WindowInputBackend.CommonKeys);
        cmb.SelectedItem = defaultKey;
        if (cmb.SelectedIndex < 0) cmb.SelectedIndex = 0;

        var num = new NumericUpDown { Minimum = min, Maximum = max, Value = defaultVal, Width = 64 };
        var lblUnit = new Label { Text = unit, AutoSize = true, Margin = new Padding(3, 6, 0, 0), ForeColor = Color.FromArgb(160, 175, 200) };

        row.Controls.AddRange(new Control[] { chk, cmb, num, lblUnit });
        parent.Controls.Add(row);
        return (chk, cmb, num);
    }

    private void UpdateTargetFilterSummary()
    {
        var names = GetWhitelistedMonsterCoreNames();
        _lblTargetFilterSummary.Text = names.Count == 0
            ? "Target List: Any Monster"
            : $"Target List ({names.Count}): {string.Join(", ", names.Take(3))}";
    }

    private void OpenAdvancedWindow()
    {
        if (_advancedWindow == null || _advancedWindow.IsDisposed)
        {
            _advancedWindow = new AdvancedWindow(
                _session, _memoryEngine, _webServer, _database, _dataDir,
                () => (_cmbProcesses.SelectedItem as ProcessItem)?.Process,
                Icon);
        }
        _advancedWindow.Show();
        _advancedWindow.BringToFront();
    }

    private void RefreshProcessList()
    {
        _cmbProcesses.Items.Clear();
        foreach (var p in Process.GetProcessesByName(_offsets.ProcessName))
            _cmbProcesses.Items.Add(new ProcessItem(p));

        if (_cmbProcesses.Items.Count > 0)
            _cmbProcesses.SelectedIndex = 0;
    }

    private void ConnectSelectedProcess()
    {
        if (_cmbProcesses.SelectedItem is not ProcessItem item)
        {
            LogMessage($"No '{_offsets.ProcessName}.exe' running. Start the game and click Refresh.");
            return;
        }

        _inputBackend.BindToProcess(item.Process);

        try
        {
            var sigResults = _session.Attach(item.Process);
            _advancedWindow?.UpdateSignatures(sigResults);
        }
        catch (Exception ex)
        {
            LogMessage($"Memory attach note: {ex.Message} (Vision + Hotkey Hunt still works!)");
        }

        UpdateStatusBanner();
        _ = PollHudToUiAsync();
    }

    private void StartSimpleBot()
    {
        SyncSimpleConfigFromUi();
        if (_actionRunner.Start())
        {
            _btnStart.Enabled = false;
            _btnStop.Enabled = true;
            UpdateStatusBanner();
        }
    }

    private void StopSimpleBot()
    {
        _actionRunner.Stop();
        _btnStart.Enabled = true;
        _btnStop.Enabled = false;
        UpdateStatusBanner();
    }

    private void SyncSimpleConfigFromUi()
    {
        var c = _actionRunner.Config;
        c.AutoTargetEnabled = _chkTarget.Checked;
        c.TargetKey = _cmbTargetKey.Text;
        c.TargetIntervalMs = (int)_numTargetMs.Value;

        c.AutoAttackEnabled = _chkAttack.Checked;
        c.AttackKey = _cmbAttackKey.Text;
        c.AttackIntervalMs = (int)_numAttackMs.Value;

        c.AutoLootEnabled = _chkLoot.Checked;
        c.LootKey = _cmbLootKey.Text;
        c.LootPressCount = (int)_numLootCount.Value;

        c.ReadMonsterHpAndName = _chkVisionTargetFilter.Checked;
        c.CircleRoamEnabled = _chkCircleRoam.Checked;
        c.RoamRadius = _trkRoamRadius.Value;

        c.AutoHpPotionEnabled = _chkHpPot.Checked;
        c.HpPotionKey = _cmbHpKey.Text;
        c.HpPotionThresholdPercent = (int)_numHpPct.Value;

        c.AutoMpPotionEnabled = _chkMpPot.Checked;
        c.MpPotionKey = _cmbMpKey.Text;
        c.MpPotionThresholdPercent = (int)_numMpPct.Value;

        c.AutoBuffEnabled = _chkBuff.Checked;
        c.BuffKey = _cmbBuffKey.Text;
        c.BuffIntervalSec = (int)_numBuffSec.Value;

        for (int i = 0; i < 4; i++)
        {
            c.SkillSlots[i].Enabled = _chkSkill[i].Checked;
            c.SkillSlots[i].Key = _cmbSkillKey[i].Text;
            c.SkillSlots[i].CooldownSeconds = (int)_numSkillCd[i].Value;
        }
    }

    private void ApplySimpleConfigToUi(SimpleActionConfig c)
    {
        _chkTarget.Checked = c.AutoTargetEnabled; _cmbTargetKey.SelectedItem = c.TargetKey; _numTargetMs.Value = Math.Clamp(c.TargetIntervalMs, 200, 15000);
        _chkAttack.Checked = c.AutoAttackEnabled; _cmbAttackKey.SelectedItem = c.AttackKey; _numAttackMs.Value = Math.Clamp(c.AttackIntervalMs, 150, 5000);
        _chkLoot.Checked = c.AutoLootEnabled; _cmbLootKey.SelectedItem = c.LootKey; _numLootCount.Value = Math.Clamp(c.LootPressCount, 1, 8);
        _chkVisionTargetFilter.Checked = c.ReadMonsterHpAndName;
        _chkCircleRoam.Checked = c.CircleRoamEnabled;
        _trkRoamRadius.Value = Math.Clamp(c.RoamRadius, 5, 20);

        _chkHpPot.Checked = c.AutoHpPotionEnabled; _cmbHpKey.SelectedItem = c.HpPotionKey; _numHpPct.Value = Math.Clamp(c.HpPotionThresholdPercent, 10, 95);
        _chkMpPot.Checked = c.AutoMpPotionEnabled; _cmbMpKey.SelectedItem = c.MpPotionKey; _numMpPct.Value = Math.Clamp(c.MpPotionThresholdPercent, 10, 95);
        _chkBuff.Checked = c.AutoBuffEnabled; _cmbBuffKey.SelectedItem = c.BuffKey; _numBuffSec.Value = Math.Clamp(c.BuffIntervalSec, 5, 1800);

        for (int i = 0; i < Math.Min(4, c.SkillSlots.Count); i++)
        {
            _chkSkill[i].Checked = c.SkillSlots[i].Enabled;
            _cmbSkillKey[i].SelectedItem = c.SkillSlots[i].Key;
            _numSkillCd[i].Value = Math.Clamp(c.SkillSlots[i].CooldownSeconds, 1, 300);
        }
    }

    private async Task PollHudToUiAsync()
    {
        if (_pollingHud || !_inputBackend.HasValidWindow) return;
        _pollingHud = true;
        try
        {
            var snap = await _actionRunner.PollHudOnceAsync();
            ApplyHudSnapshot(snap);
        }
        finally
        {
            _pollingHud = false;
        }
    }

    private void ApplyHudSnapshot(HudVisionSnapshot snap)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => ApplyHudSnapshot(snap)); return; }

        if (snap.HasTarget)
        {
            string name = string.IsNullOrWhiteSpace(snap.MonsterName) ? "Targeted Monster" : snap.MonsterName;
            var whitelist = GetWhitelistedMonsterCoreNames();
            bool ok = ScreenVisionReader.MatchesTargetList(snap.MonsterName, whitelist);
            string tag = whitelist.Count == 0 ? "" : (ok ? " [MATCH]" : " [SKIP]");
            _lblMonsterReadout.Text = $"Target: {name} ({snap.MonsterHpPercent:F0}%){tag}";
            _barMonsterHp.Value = Math.Clamp((int)Math.Round(snap.MonsterHpPercent), 0, 100);
        }
        else
        {
            _lblMonsterReadout.Text = "Target Monster: None (0%)";
            _barMonsterHp.Value = 0;
        }

        if (snap.PlayerBarDetected)
        {
            _lblPlayerReadout.Text = $"Your HP: {snap.PlayerHpPercent:F0}%  |  MP: {snap.PlayerMpPercent:F0}%";
            _barPlayerHp.Value = Math.Clamp((int)Math.Round(snap.PlayerHpPercent), 0, 100);
        }
        else
        {
            _lblPlayerReadout.Text = "Your HP: (HUD bar not detected)";
        }
    }

    private void TestKey(string key, string actionName)
    {
        if (!_inputBackend.HasValidWindow)
        {
            LogMessage("Connect to a running trose.exe window first.");
            return;
        }
        bool ok = _inputBackend.SendKey(key);
        LogMessage(ok ? $"Sent test {actionName} ({key}) to game window." : $"Failed to send {key}.");
    }

    private void SaveSetup()
    {
        SyncSimpleConfigFromUi();
        using var dlg = new SaveFileDialog { Filter = "JSON Setup (*.json)|*.json", FileName = "rose-setup.json" };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_actionRunner.Config, new JsonSerializerOptions { WriteIndented = true }));
            LogMessage($"Saved setup to {Path.GetFileName(dlg.FileName)}");
        }
    }

    private void LoadSetup()
    {
        using var dlg = new OpenFileDialog { Filter = "JSON Setup (*.json)|*.json" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var loaded = JsonSerializer.Deserialize<SimpleActionConfig>(File.ReadAllText(dlg.FileName));
        if (loaded == null) return;
        _actionRunner.Config = loaded;
        ApplySimpleConfigToUi(loaded);
        LogMessage($"Loaded setup from {Path.GetFileName(dlg.FileName)}");
    }

    private void PopulateMonsterCatalog(string query)
    {
        _lstMonsterCatalog.BeginUpdate();
        _lstMonsterCatalog.Items.Clear();
        foreach (var m in _database.SearchMonsters(query, 250)) _lstMonsterCatalog.Items.Add(m);
        _lstMonsterCatalog.EndUpdate();
    }

    private void PopulateSkillCatalog(string query)
    {
        _lstSkillCatalog.BeginUpdate();
        _lstSkillCatalog.Items.Clear();
        foreach (var s in _database.SearchSkills(query, 250)) _lstSkillCatalog.Items.Add(s);
        _lstSkillCatalog.EndUpdate();
    }

    private void SyncWaypoints()
    {
        _memoryEngine.Profile.Waypoints = _recorder.Waypoints.ToList();
        _lstWaypoints.Items.Clear();
        foreach (var wp in _memoryEngine.Profile.Waypoints) _lstWaypoints.Items.Add(wp);
    }

    private void SaveWaypoints()
    {
        using var dlg = new SaveFileDialog { Filter = "JSON Waypoints (*.json)|*.json", FileName = "waypoints.json" };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            WaypointRecorder.SaveToFile(_memoryEngine.Profile.Waypoints, dlg.FileName);
            LogMessage($"Saved {_memoryEngine.Profile.Waypoints.Count} waypoints.");
        }
    }

    private void LoadWaypoints()
    {
        using var dlg = new OpenFileDialog { Filter = "JSON Waypoints (*.json)|*.json" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        _memoryEngine.Profile.Waypoints = WaypointRecorder.LoadFromFile(dlg.FileName);
        _lstWaypoints.Items.Clear();
        foreach (var wp in _memoryEngine.Profile.Waypoints) _lstWaypoints.Items.Add(wp);
        LogMessage($"Loaded {_memoryEngine.Profile.Waypoints.Count} waypoints.");
    }

    private void UpdateStatusBanner()
    {
        if (!_inputBackend.HasValidWindow)
        {
            _lblStatusBanner.ForeColor = Color.FromArgb(165, 185, 215);
            _lblStatusBanner.Text = "Disconnected — Launch Rose Online (trose.exe) and click Connect to Game.";
            return;
        }

        if (_actionRunner.IsRunning)
        {
            var elapsed = DateTime.UtcNow - _actionRunner.StartedAtUtc;
            _lblStatusBanner.ForeColor = Color.FromArgb(95, 225, 135);
            _lblStatusBanner.Text = $"● RUNNING [{_actionRunner.CurrentPhase}]  |  Kills: {_actionRunner.KillsCount}  |  Actions: {_actionRunner.ActionsSent:N0}  |  Uptime: {elapsed:hh\\:mm\\:ss}";
        }
        else
        {
            _lblStatusBanner.ForeColor = Color.FromArgb(120, 195, 255);
            _lblStatusBanner.Text = $"● Connected to \"{_inputBackend.WindowTitle}\"  |  Ready — Click Start Hunt.";
        }
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        UpdateStatusBanner();

        if (_actionRunner.IsRunning && _actionRunner.LastHud != null)
        {
            ApplyHudSnapshot(_actionRunner.LastHud);
        }
        else if (_inputBackend.HasValidWindow && !_actionRunner.IsRunning)
        {
            _ = PollHudToUiAsync();
        }

        if (_session.IsAttached && (_advancedWindow is { Visible: true } || _recorder.IsRecording))
        {
            var p = _session.ReadPlayerState();
            _advancedWindow?.UpdateLiveTelemetry(p);
            if (p != null && _recorder.IsRecording && _recorder.TryRecord(p.Position))
                _lstWaypoints.Items.Add(_recorder.Waypoints[^1]);
        }
    }

    private void LogMessage(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (InvokeRequired)
        {
            BeginInvoke(() => LogMessage(message));
            return;
        }
        _txtActivity.AppendText(line + Environment.NewLine);
        _advancedWindow?.AppendDebugLog(line);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _uiTimer.Stop();
        _actionRunner.Dispose();
        _webServer.Dispose();
        _memoryEngine.Dispose();
        _session.Dispose();
        base.OnFormClosing(e);
    }

    private static TabPage CreateDarkTab(string title) => new(title)
    {
        BackColor = Color.FromArgb(22, 25, 34),
        ForeColor = Color.FromArgb(234, 238, 246)
    };

    private static GroupBox CreateCard(string title) => new()
    {
        Text = title,
        Dock = DockStyle.Fill,
        ForeColor = Color.FromArgb(145, 200, 255),
        BackColor = Color.FromArgb(26, 30, 41),
        Font = new Font("Segoe UI Semibold", 9.5f),
        Padding = new Padding(6)
    };

    private static ListBox CreateDarkListBox() => new()
    {
        Dock = DockStyle.Fill,
        BackColor = Color.FromArgb(16, 19, 26),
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
            BackColor = bg ?? Color.FromArgb(46, 52, 70),
            ForeColor = Color.White,
            Padding = new Padding(8, 3, 8, 3),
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
