using RoseOnlineTool.Core.Actions;
using RoseOnlineTool.Core.Vision;

namespace RoseOnlineTool.Core.Engine;

public sealed class QuickSkillSlot
{
    public bool Enabled { get; set; }
    public string Key { get; set; } = "F2";
    public int CooldownSeconds { get; set; } = 5;
    public DateTime LastSentUtc { get; set; } = DateTime.MinValue;
}

public sealed class SimpleActionConfig
{
    // Combat & Target Detection
    public bool AutoTargetEnabled { get; set; } = true;
    public string TargetKey { get; set; } = "Tab";
    public int TargetIntervalMs { get; set; } = 1200;

    public bool AutoAttackEnabled { get; set; } = true;
    public string AttackKey { get; set; } = "F1";
    public int AttackIntervalMs { get; set; } = 600;

    // Auto-Loot on Kill
    public bool AutoLootEnabled { get; set; } = true;
    public string LootKey { get; set; } = "Space";
    public int LootPressCount { get; set; } = 5;
    public int LootDropDelayMs { get; set; } = 650;
    public int LootIntervalMs { get; set; } = 380;

    // 5-20 Radius Circle Roaming
    public bool CircleRoamEnabled { get; set; } = true;
    public int RoamRadius { get; set; } = 12; // 5 to 20
    public int RoamStepWaitMs { get; set; } = 1200;

    // Vision & Target List Filtering
    public bool ReadMonsterHpAndName { get; set; } = true;
    public int StuckTimeoutSeconds { get; set; } = 15;

    // Recovery & Buffs (HP/MP % threshold when HUD bar detected, or interval fallback)
    public bool AutoHpPotionEnabled { get; set; }
    public string HpPotionKey { get; set; } = "F9";
    public int HpPotionThresholdPercent { get; set; } = 65;
    public int HpPotionCooldownSec { get; set; } = 4;

    public bool AutoMpPotionEnabled { get; set; }
    public string MpPotionKey { get; set; } = "F10";
    public int MpPotionThresholdPercent { get; set; } = 40;
    public int MpPotionCooldownSec { get; set; } = 4;

    public bool AutoBuffEnabled { get; set; }
    public string BuffKey { get; set; } = "F8";
    public int BuffIntervalSec { get; set; } = 120;

    public List<QuickSkillSlot> SkillSlots { get; set; } = new()
    {
        new QuickSkillSlot { Enabled = true,  Key = "F2", CooldownSeconds = 4 },
        new QuickSkillSlot { Enabled = false, Key = "F3", CooldownSeconds = 8 },
        new QuickSkillSlot { Enabled = false, Key = "F4", CooldownSeconds = 12 },
        new QuickSkillSlot { Enabled = false, Key = "F5", CooldownSeconds = 20 }
    };
}

/// <summary>
/// Vision-assisted Smart Hunt & 5-20 Radius Circle Roam runner:
/// 1. Targets a monster -> reads Monster HP% & Name via ScreenVisionReader
/// 2. Verifies the monster matches the user's Target List (e.g. Choropy)
/// 3. Attacks + casts skills while Monster HP > 0%, using HP/MP potions when low
/// 4. Immediately Auto-Loots when Monster HP hits 0% / target dies
/// 5. Orbits in a 5-20 radius circle around the starting anchor to find new targets
/// </summary>
public sealed class SimpleActionRunner : IDisposable
{
    private readonly WindowInputBackend _input;
    private readonly ScreenVisionReader _vision;
    private readonly Func<IReadOnlyCollection<string>> _getTargetListNames;

    public SimpleActionConfig Config { get; set; } = new();
    public bool IsRunning => _cts != null && !_cts.IsCancellationRequested;
    public string CurrentPhase { get; private set; } = "Idle";
    public long ActionsSent { get; private set; }
    public int KillsCount { get; private set; }
    public DateTime StartedAtUtc { get; private set; }
    public HudVisionSnapshot? LastHud { get; private set; }

    private CancellationTokenSource? _cts;
    private DateTime _lastHpUtc = DateTime.MinValue;
    private DateTime _lastMpUtc = DateTime.MinValue;
    private DateTime _lastBuffUtc = DateTime.MinValue;

    // Virtual 2D circle-orbit state (keeps roaming bounded within [5..20] radius around anchor 0,0)
    private double _orbitAngleRad;
    private double _virtualX;
    private double _virtualY;

    public event Action<string>? Log;

    public SimpleActionRunner(
        WindowInputBackend input,
        ScreenVisionReader vision,
        Func<IReadOnlyCollection<string>> getTargetListNames)
    {
        _input = input;
        _vision = vision;
        _getTargetListNames = getTargetListNames;
    }

    public bool Start()
    {
        if (IsRunning) return true;
        if (!_input.HasValidWindow)
        {
            Log?.Invoke("Cannot start: connect to a running trose.exe window first.");
            return false;
        }

        ActionsSent = 0;
        KillsCount = 0;
        _orbitAngleRad = 0;
        _virtualX = 0;
        _virtualY = 0;
        StartedAtUtc = DateTime.UtcNow;
        CurrentPhase = "Scanning";

        _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(_cts.Token));

        var targets = _getTargetListNames();
        string targetSummary = targets.Count > 0 ? string.Join(", ", targets) : "Any Monster";
        Log?.Invoke($"Smart Hunt started | Targets: [{targetSummary}] | Circle Roam: {(Config.CircleRoamEnabled ? $"Radius {Config.RoamRadius}" : "Off")}");
        return true;
    }

    public void Stop()
    {
        if (!IsRunning) return;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        CurrentPhase = "Idle";
        Log?.Invoke($"Smart Hunt stopped ({KillsCount} kills, {ActionsSent} actions).");
    }

    public async Task<HudVisionSnapshot> PollHudOnceAsync()
    {
        if (!_input.HasValidWindow)
            return new HudVisionSnapshot(false, 0f, string.Empty, 100f, 100f, false, DateTime.UtcNow);

        var snap = await _vision.ReadHudAsync(_input.TargetWindowHandle, readMonsterName: true).ConfigureAwait(false);
        LastHud = snap;
        return snap;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        int missedTargetCycles = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_input.HasValidWindow)
                {
                    Log?.Invoke("Game window closed. Stopping Smart Hunt.");
                    Stop();
                    break;
                }

                // 1. Read HUD & maintain potions/buffs
                var hud = await PollHudOnceAsync().ConfigureAwait(false);
                HandleSupportActions(hud);

                var whitelist = _getTargetListNames();

                // 2. Scan for a monster using Live Monster HP key (only active when Attack Key is also enabled)
                if (!hud.HasTarget && Config.AutoTargetEnabled && Config.AutoAttackEnabled)
                {
                    CurrentPhase = "Scanning Live HP";
                    if (_input.SendKey(Config.TargetKey)) ActionsSent++;
                    await Task.Delay(320, ct).ConfigureAwait(false);
                    hud = await PollHudOnceAsync().ConfigureAwait(false);
                }

                // 3. Strictly gate Attack + Skills to monsters on the Target List (whitelist) with Live HP > 0%
                if (hud.HasTarget && hud.MonsterHpPercent > 0f)
                {
                    bool allowed = whitelist.Count == 0 ||
                                   ScreenVisionReader.MatchesTargetList(hud.MonsterName, whitelist);

                    if (!allowed)
                    {
                        missedTargetCycles++;
                        Log?.Invoke($"Skipped \"{(string.IsNullOrWhiteSpace(hud.MonsterName) ? "Unknown" : hud.MonsterName)}\" (not on Target List — Attack blocked).");
                        if (Config.AutoTargetEnabled && Config.AutoAttackEnabled && _input.SendKey(Config.TargetKey))
                            ActionsSent++;
                        await Task.Delay(250, ct).ConfigureAwait(false);

                        if (missedTargetCycles >= 3 && Config.CircleRoamEnabled)
                        {
                            missedTargetCycles = 0;
                            await PerformCircleRoamStepAsync(ct).ConfigureAwait(false);
                        }
                        continue;
                    }

                    missedTargetCycles = 0;
                    if (Config.AutoAttackEnabled)
                        await EngageTargetUntilDeadAsync(hud, ct).ConfigureAwait(false);
                    else
                        await Task.Delay(350, ct).ConfigureAwait(false);
                }
                else
                {
                    missedTargetCycles++;
                    if (Config.CircleRoamEnabled && missedTargetCycles >= 2)
                    {
                        missedTargetCycles = 0;
                        await PerformCircleRoamStepAsync(ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Delay(Math.Max(250, Config.TargetIntervalMs / 2), ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"Smart Hunt error: {ex.Message}");
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task EngageTargetUntilDeadAsync(HudVisionSnapshot initialHud, CancellationToken ct)
    {
        string targetLabel = string.IsNullOrWhiteSpace(initialHud.MonsterName) ? "Monster" : initialHud.MonsterName;
        CurrentPhase = $"Locked: {targetLabel}";
        Log?.Invoke($"Locked onto {targetLabel} (HP {initialHud.MonsterHpPercent:F0}%) — fighting until dead.");

        float lastHp = initialHud.MonsterHpPercent;
        DateTime lastHpDropUtc = DateTime.UtcNow;
        bool killed = false;
        int consecutiveZeroReads = 0;
        const int RequiredDeathConfirmReads = 3;

        while (!ct.IsCancellationRequested && _input.HasValidWindow)
        {
            // Never press TargetKey while locked onto an active target — only Attack + Skills
            if (Config.AutoAttackEnabled && _input.SendKey(Config.AttackKey))
                ActionsSent++;

            var now = DateTime.UtcNow;
            foreach (var slot in Config.SkillSlots)
            {
                if (slot.Enabled && (now - slot.LastSentUtc).TotalSeconds >= Math.Max(1, slot.CooldownSeconds))
                {
                    if (_input.SendKey(slot.Key))
                    {
                        ActionsSent++;
                        slot.LastSentUtc = now;
                        await Task.Delay(120, ct).ConfigureAwait(false);
                    }
                }
            }

            await Task.Delay(Math.Clamp(Config.AttackIntervalMs, 250, 3000), ct).ConfigureAwait(false);

            // Poll monster HP bar (fast, no OCR needed while locked)
            var hud = await _vision.ReadHudAsync(_input.TargetWindowHandle, readMonsterName: false).ConfigureAwait(false);
            LastHud = hud with { MonsterName = hud.HasTarget ? targetLabel : string.Empty };
            HandleSupportActions(hud);

            if (!hud.HasTarget || hud.MonsterHpPercent <= 0.5f)
            {
                consecutiveZeroReads++;
                // Confirm death across multiple consecutive frames so a 1-frame HUD flicker never drops target lock
                if (consecutiveZeroReads >= RequiredDeathConfirmReads)
                {
                    killed = true;
                    break;
                }

                await Task.Delay(220, ct).ConfigureAwait(false);
                continue;
            }

            // Target is still alive — reset death debounce counter
            consecutiveZeroReads = 0;

            if (hud.MonsterHpPercent < lastHp - 0.5f)
            {
                lastHp = hud.MonsterHpPercent;
                lastHpDropUtc = DateTime.UtcNow;
            }
            else if ((DateTime.UtcNow - lastHpDropUtc).TotalSeconds >= Math.Max(8, Config.StuckTimeoutSeconds))
            {
                Log?.Invoke($"Target {targetLabel} HP stuck at {hud.MonsterHpPercent:F0}% for {Config.StuckTimeoutSeconds}s — disengaging.");
                break;
            }
        }

        if (killed)
        {
            KillsCount++;
            Log?.Invoke($"Killed {targetLabel}! (Kills: {KillsCount})");
            await PerformPostKillLootSweepAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits for monster death animation / ground drops to spawn, then performs an uninterrupted
    /// loot sweep before allowing the bot to target the next monster.
    /// </summary>
    private async Task PerformPostKillLootSweepAsync(CancellationToken ct)
    {
        if (!Config.AutoLootEnabled) return;

        CurrentPhase = "Looting Ground";
        Log?.Invoke($"Waiting {Config.LootDropDelayMs}ms for drops, then looting ({Config.LootPressCount}x {Config.LootKey})...");

        // Wait for item drops to finish spawning onto the ground
        await Task.Delay(Math.Clamp(Config.LootDropDelayMs, 250, 2000), ct).ConfigureAwait(false);

        int presses = Math.Clamp(Config.LootPressCount, 1, 10);
        int interval = Math.Clamp(Config.LootIntervalMs, 200, 1500);
        for (int i = 0; i < presses && !ct.IsCancellationRequested && _input.HasValidWindow; i++)
        {
            if (_input.SendKey(Config.LootKey)) ActionsSent++;
            await Task.Delay(interval, ct).ConfigureAwait(false);
        }

        // Brief settle delay before scanning for the next target
        await Task.Delay(350, ct).ConfigureAwait(false);
    }

    private async Task PerformCircleRoamStepAsync(CancellationToken ct)
    {
        int radius = Math.Clamp(Config.RoamRadius, 5, 20);
        CurrentPhase = $"Roaming (r={radius})";

        // Advance 45 degrees along the circle of radius R around anchor (0, 0)
        _orbitAngleRad = (_orbitAngleRad + Math.PI / 4.0) % (Math.PI * 2.0);
        double goalX = radius * Math.Cos(_orbitAngleRad);
        double goalY = radius * Math.Sin(_orbitAngleRad);

        double dx = goalX - _virtualX;
        double dy = goalY - _virtualY;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 0.01) return;

        // Normalize click offset around screen center (0.50, 0.50), scaled cleanly by radius (5..20)
        // Radius 5 -> ~14% from center; Radius 20 -> ~34% from center (stays safely inside viewport)
        double screenSpan = 0.10 + ((radius - 5) / 15.0) * 0.24;
        float clickX = (float)Math.Clamp(0.50 + (dx / dist) * screenSpan, 0.14, 0.86);
        float clickY = (float)Math.Clamp(0.50 + (dy / dist) * (screenSpan * 0.78), 0.18, 0.82);

        if (_input.SendClickNormalized(clickX, clickY))
        {
            ActionsSent++;
            _virtualX = goalX;
            _virtualY = goalY;
            Log?.Invoke($"Circle roam step (radius {radius}, angle {(int)(_orbitAngleRad * 180 / Math.PI)}°)");
        }

        await Task.Delay(Math.Clamp(Config.RoamStepWaitMs, 400, 4000), ct).ConfigureAwait(false);
    }

    private void HandleSupportActions(HudVisionSnapshot hud)
    {
        var now = DateTime.UtcNow;

        if (Config.AutoHpPotionEnabled && (now - _lastHpUtc).TotalSeconds >= Math.Max(1, Config.HpPotionCooldownSec))
        {
            bool lowHp = hud.PlayerBarDetected ? hud.PlayerHpPercent <= Config.HpPotionThresholdPercent : true;
            if (lowHp && _input.SendKey(Config.HpPotionKey))
            {
                ActionsSent++;
                _lastHpUtc = now;
            }
        }

        if (Config.AutoMpPotionEnabled && (now - _lastMpUtc).TotalSeconds >= Math.Max(1, Config.MpPotionCooldownSec))
        {
            bool lowMp = hud.PlayerBarDetected ? hud.PlayerMpPercent <= Config.MpPotionThresholdPercent : true;
            if (lowMp && _input.SendKey(Config.MpPotionKey))
            {
                ActionsSent++;
                _lastMpUtc = now;
            }
        }

        if (Config.AutoBuffEnabled && (now - _lastBuffUtc).TotalSeconds >= Math.Max(5, Config.BuffIntervalSec))
        {
            if (_input.SendKey(Config.BuffKey))
            {
                ActionsSent++;
                _lastBuffUtc = now;
            }
        }
    }

    public void Dispose() => Stop();
}
