using RoseOnlineTool.Core.Actions;
using RoseOnlineTool.Core.Vision;
using System.Linq;

namespace RoseOnlineTool.Core.Engine;

public sealed class QuickSkillSlot
{
    public bool Enabled { get; set; }
    public string Key { get; set; } = "2";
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
    // Hotbar "1" — NOT F1 (ROSE F1 = target self → "Invalid target")
    public string AttackKey { get; set; } = "1";
    public int AttackIntervalMs { get; set; } = 600;

    // Auto-Loot on Kill. ROSE default pickup is T; Space is Jump (conflicts with combat).
    public bool AutoLootEnabled { get; set; } = true;
    public string LootKey { get; set; } = "T";
    public int LootPressCount { get; set; } = 5;
    public int LootDropDelayMs { get; set; } = 280;
    public int LootIntervalMs { get; set; } = 280;

    // 5-20 Radius Circle Roaming
    public bool CircleRoamEnabled { get; set; } = true;
    public int RoamRadius { get; set; } = 12; // 5 to 20
    public int RoamStepWaitMs { get; set; } = 1200;

    // Vision & Target List Filtering
    public bool ReadMonsterHpAndName { get; set; } = true;
    public int StuckTimeoutSeconds { get; set; } = 15;

    // Recovery & Buffs — ONLY fire when checkbox enabled, key bound, and HUD bar is actually read
    public bool AutoHpPotionEnabled { get; set; }
    public string HpPotionKey { get; set; } = WindowInputBackend.NoneKey;
    public int HpPotionThresholdPercent { get; set; } = 65;
    public int HpPotionCooldownSec { get; set; } = 4;

    public bool AutoMpPotionEnabled { get; set; }
    public string MpPotionKey { get; set; } = WindowInputBackend.NoneKey;
    public int MpPotionThresholdPercent { get; set; } = 40;
    public int MpPotionCooldownSec { get; set; } = 4;

    public bool AutoBuffEnabled { get; set; }
    public string BuffKey { get; set; } = WindowInputBackend.NoneKey;
    public int BuffIntervalSec { get; set; } = 120;

    // Skills default OFF — ROSE F2/F3 are "target player" keys, not skills
    public List<QuickSkillSlot> SkillSlots { get; set; } = new()
    {
        new QuickSkillSlot { Enabled = false, Key = "2", CooldownSeconds = 4 },
        new QuickSkillSlot { Enabled = false, Key = "3", CooldownSeconds = 8 },
        new QuickSkillSlot { Enabled = false, Key = "4", CooldownSeconds = 12 },
        new QuickSkillSlot { Enabled = false, Key = "5", CooldownSeconds = 20 }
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

    // Sticky combat lock — once engaged, never Tab to another mob until kill is confirmed.
    private string? _committedTargetName;
    // Survives soft-abandon so empty OCR cannot Tab us off the same still-selected mob.
    private string? _lastEngagedName;
    // Breaks Tab→Attack→"not an enemy"→Tab loops (players/NPCs + stale chat OCR).
    private int _consecutiveNotEnemySkips;
    private DateTime _targetScanCooldownUtc = DateTime.MinValue;
    private string? _blacklistedTargetName;
    private DateTime _blacklistUntilUtc = DateTime.MinValue;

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
        _committedTargetName = null;
        _lastEngagedName = null;
        _consecutiveNotEnemySkips = 0;
        _targetScanCooldownUtc = DateTime.MinValue;
        _blacklistedTargetName = null;
        _blacklistUntilUtc = DateTime.MinValue;
        _vision.ResetTargetBarMemory();
        StartedAtUtc = DateTime.UtcNow;
        CurrentPhase = "Scanning";

        _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(_cts.Token));

        var targets = _getTargetListNames();
        string targetSummary = targets.Count > 0 ? string.Join(", ", targets) : "Any Monster";
        Log?.Invoke($"Smart Hunt started | Targets: [{targetSummary}] | Attack: {Config.AttackKey} | Circle Roam: {(Config.CircleRoamEnabled ? $"Radius {Config.RoamRadius}" : "Off")}");
        if (WindowInputBackend.IsRoseTargetingKey(Config.AttackKey))
            Log?.Invoke($"WARNING: Attack key {Config.AttackKey} is a ROSE targeting key (F1=self, F2/F3=players) — expect \"Invalid target\". Use hotbar 1-0 instead.");
        if (KeysCollide(Config.AttackKey, Config.LootKey))
            Log?.Invoke($"WARNING: Attack and Loot share '{Config.AttackKey}' — loot presses will also attack.");
        if (KeysCollide(Config.AttackKey, Config.TargetKey))
            Log?.Invoke($"WARNING: Attack and Target share '{Config.AttackKey}'.");
        if (Config.AutoHpPotionEnabled && KeysCollide(Config.HpPotionKey, Config.AttackKey))
            Log?.Invoke($"WARNING: HP pot key matches Attack key '{Config.AttackKey}'.");
        foreach (var slot in Config.SkillSlots.Where(s => s.Enabled))
        {
            if (WindowInputBackend.IsRoseTargetingKey(slot.Key))
                Log?.Invoke($"WARNING: Skill key {slot.Key} targets players/self in ROSE — disabled at runtime.");
            else if (KeysCollide(slot.Key, Config.AttackKey))
                Log?.Invoke($"WARNING: Skill key {slot.Key} matches Attack — skill slot skipped so it isn't double-pressed.");
        }
        return true;
    }

    private static bool KeysCollide(string? a, string? b)
        => !WindowInputBackend.IsUnboundKey(a)
           && !WindowInputBackend.IsUnboundKey(b)
           && string.Equals(a!.Trim(), b!.Trim(), StringComparison.OrdinalIgnoreCase);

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
                    break;
                }

                // Cooling down after a not-enemy Tab loop — roam, do not Attack/Tab-spam.
                if (DateTime.UtcNow < _targetScanCooldownUtc)
                {
                    CurrentPhase = "Target Cooldown";
                    HandleSupportActions(await PollHudOnceAsync().ConfigureAwait(false));
                    if (Config.CircleRoamEnabled)
                        await PerformCircleRoamStepAsync(ct).ConfigureAwait(false);
                    else
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                // 1. Read HUD & maintain potions/buffs
                var hud = await PollHudOnceAsync().ConfigureAwait(false);
                HandleSupportActions(hud);

                var whitelist = _getTargetListNames();

                // 2. Scan for a monster ONLY when unlocked and no live target.
                bool canScan = _committedTargetName == null &&
                               !hud.HasTarget &&
                               Config.AutoTargetEnabled &&
                               Config.AutoAttackEnabled;

                if (canScan)
                {
                    _lastEngagedName = null;
                    CurrentPhase = "Scanning Live HP";
                    if (_input.SendKey(Config.TargetKey)) ActionsSent++;
                    await Task.Delay(350, ct).ConfigureAwait(false);
                    hud = await PollHudOnceAsync().ConfigureAwait(false);
                }

                // 3. Gate Attack to whitelist / sticky lock with Live HP > 0%
                if (hud.HasTarget && hud.MonsterHpPercent > 0f)
                {
                    string holdName = _committedTargetName ?? _lastEngagedName ?? string.Empty;
                    string shownName = string.IsNullOrWhiteSpace(hud.MonsterName) ? string.Empty : hud.MonsterName.Trim();

                    // Never re-engage a name we just proved is not an enemy.
                    if (IsBlacklisted(shownName) || IsBlacklisted(holdName))
                    {
                        missedTargetCycles++;
                        Log?.Invoke($"Skipping blacklisted \"{(shownName.Length > 0 ? shownName : holdName)}\" (not an enemy).");
                        await ClearAndRetargetAsync(ct, pressTab: true).ConfigureAwait(false);
                        if (missedTargetCycles >= 3)
                        {
                            missedTargetCycles = 0;
                            await TripNotEnemyCircuitBreakerAsync(ct).ConfigureAwait(false);
                        }
                        continue;
                    }

                    // Sticky-hold applies ONLY when actively committed mid-fight (_committedTargetName != null),
                    // never from a previous killed target (_lastEngagedName), so a new non-whitelisted mob cannot sneak through.
                    bool stickyHold = _committedTargetName != null &&
                                      (string.IsNullOrWhiteSpace(shownName) ||
                                       NamesLikelySame(shownName, _committedTargetName));

                    bool whitelistOk = whitelist.Count == 0
                        ? !string.IsNullOrWhiteSpace(shownName) // Any-Monster still needs a readable name
                        : ScreenVisionReader.MatchesTargetList(shownName, whitelist);

                    // First lock requires a whitelisted name (or active mid-fight sticky commit).
                    bool allowed = stickyHold || whitelistOk;

                    if (!allowed)
                    {
                        if (_committedTargetName != null)
                        {
                            hud = hud with { MonsterName = _committedTargetName };
                            missedTargetCycles = 0;
                            if (Config.AutoAttackEnabled)
                                await EngageTargetUntilDeadAsync(hud, ct).ConfigureAwait(false);
                            continue;
                        }

                        missedTargetCycles++;
                        string normShown = ScreenVisionReader.NormalizeMonsterName(shownName);
                        string label = shownName.Length > 0 ? $"{shownName} (parsed: '{normShown}')" : "Unknown/no OCR";
                        Log?.Invoke($"Skipped \"{label}\" — does not match Target List [{string.Join(", ", whitelist)}].");
                        if (Config.AutoTargetEnabled && _input.SendKey(Config.TargetKey))
                            ActionsSent++;
                        await Task.Delay(280, ct).ConfigureAwait(false);

                        if (missedTargetCycles >= 4)
                        {
                            missedTargetCycles = 0;
                            await ClearAndRetargetAsync(ct, pressTab: false).ConfigureAwait(false);
                            if (Config.CircleRoamEnabled)
                                await PerformCircleRoamStepAsync(ct).ConfigureAwait(false);
                        }
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(hud.MonsterName) && !string.IsNullOrEmpty(holdName))
                        hud = hud with { MonsterName = holdName };

                    missedTargetCycles = 0;
                    if (Config.AutoAttackEnabled)
                        await EngageTargetUntilDeadAsync(hud, ct).ConfigureAwait(false);
                    else
                        await Task.Delay(350, ct).ConfigureAwait(false);
                }
                else
                {
                    // No live HP bar — NEVER Attack into empty space (that spams "not an enemy").
                    // Drop a stale hard-commit so we can scan again.
                    if (_committedTargetName != null)
                    {
                        Log?.Invoke($"Lost target bar while committed to {_committedTargetName} — releasing (no blind Attack).");
                        _committedTargetName = null;
                        _vision.ResetTargetBarMemory();
                    }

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
                try { await Task.Delay(500, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        CurrentPhase = "Idle";
        if (_cts != null && !_cts.IsCancellationRequested)
        {
            // Loop ended itself (window closed) — mark stopped without disposing from this thread mid-await.
            var cts = _cts;
            _cts = null;
            cts.Cancel();
            cts.Dispose();
            Log?.Invoke($"Smart Hunt stopped ({KillsCount} kills, {ActionsSent} actions).");
        }
    }

    private async Task EngageTargetUntilDeadAsync(HudVisionSnapshot initialHud, CancellationToken ct)
    {
        // Refuse blind engages — attacking with no HP bar causes "not an enemy" spam.
        if (!initialHud.HasTarget || initialHud.MonsterHpPercent <= 0f)
        {
            _committedTargetName = null;
            return;
        }

        string targetLabel = !string.IsNullOrWhiteSpace(initialHud.MonsterName)
            ? initialHud.MonsterName.Trim()
            : (_committedTargetName ?? "Monster");

        if (IsBlacklisted(targetLabel))
        {
            await ClearAndRetargetAsync(ct, pressTab: true).ConfigureAwait(false);
            return;
        }

        _committedTargetName = targetLabel;
        _lastEngagedName = targetLabel;
        CurrentPhase = $"Locked: {targetLabel}";
        Log?.Invoke($"Locked onto {targetLabel} (HP {initialHud.MonsterHpPercent:F0}%) — fighting until dead (no retarget).");

        float lastHp = initialHud.MonsterHpPercent;
        float lowestHp = lastHp;
        DateTime lastHpDropUtc = DateTime.UtcNow;
        DateTime engageStartedUtc = DateTime.UtcNow;
        bool sawDamage = false;
        bool killed = false;
        bool notEnemy = false;
        bool probedInvalid = false;
        int consecutiveMissingReads = 0;
        int attackTicks = 0;
        var chatBaseline = new ChatVisionFlags(false, false, false, 0, 0, 0, string.Empty, DateTime.UtcNow);

        if (WindowInputBackend.IsUnboundKey(Config.AttackKey) || WindowInputBackend.IsRoseTargetingKey(Config.AttackKey))
        {
            Log?.Invoke($"Attack key '{Config.AttackKey}' is unbound or a ROSE targeting key (F1/F2/F3) — abort engage.");
            _committedTargetName = null;
            return;
        }

        // One chat snapshot up front. Later compares are hit-count diffs so old
        // "defeated" / "invalid target" lines cannot fake a new kill or a new skip.
        chatBaseline = await _vision.ReadChatFlagsAsync(_input.TargetWindowHandle).ConfigureAwait(false);

        while (!ct.IsCancellationRequested && _input.HasValidWindow && !killed)
        {
            attackTicks++;

            // One capture per tick — attacking then immediately re-capturing stalled the fight.
            var hud = await _vision.ReadHudAsync(_input.TargetWindowHandle, readMonsterName: false).ConfigureAwait(false);
            LastHud = hud with { MonsterName = targetLabel };
            HandleSupportActions(hud);

            bool barGone = !hud.HasTarget || hud.MonsterHpPercent <= 0.5f;
            if (barGone)
            {
                consecutiveMissingReads++;

                if (consecutiveMissingReads == 2)
                {
                    var chat = await _vision.ReadChatFlagsAsync(_input.TargetWindowHandle).ConfigureAwait(false);
                    if (ScreenVisionReader.IsFreshDefeat(chatBaseline, chat))
                    {
                        killed = true;
                        break;
                    }
                    if (!sawDamage && ScreenVisionReader.IsFreshNotAnEnemy(chatBaseline, chat))
                    {
                        notEnemy = true;
                        break;
                    }
                    chatBaseline = chat;
                }

                if (consecutiveMissingReads >= RequiredDeathConfirmReads(lowestHp, sawDamage))
                {
                    killed = sawDamage || lowestHp <= 40f;
                    if (!killed)
                        Log?.Invoke($"Bar dropped on {targetLabel} with no damage seen — not counting a kill.");
                    break;
                }

                await Task.Delay(140, ct).ConfigureAwait(false);
                continue;
            }

            consecutiveMissingReads = 0;

            if (hud.MonsterHpPercent < lastHp - 0.5f)
            {
                lastHp = hud.MonsterHpPercent;
                lowestHp = Math.Min(lowestHp, lastHp);
                lastHpDropUtc = DateTime.UtcNow;
                sawDamage = true;
                _consecutiveNotEnemySkips = 0;
            }

            // Live bar — Attack + skills. Never Tab. Never F1/F2/F3. Never the attack key twice as a "skill".
            if (Config.AutoAttackEnabled
                && !WindowInputBackend.IsRoseTargetingKey(Config.AttackKey)
                && _input.SendKey(Config.AttackKey))
                ActionsSent++;

            var now = DateTime.UtcNow;
            foreach (var slot in Config.SkillSlots)
            {
                if (!slot.Enabled || WindowInputBackend.IsUnboundKey(slot.Key)) continue;
                if (WindowInputBackend.IsRoseTargetingKey(slot.Key)) continue;
                if (KeysCollide(slot.Key, Config.AttackKey)) continue;
                if ((now - slot.LastSentUtc).TotalSeconds < Math.Max(1, slot.CooldownSeconds)) continue;
                if (_input.SendKey(slot.Key))
                {
                    ActionsSent++;
                    slot.LastSentUtc = now;
                    await Task.Delay(90, ct).ConfigureAwait(false);
                }
            }

            // Single invalid-target probe after a couple of swings that did not move HP.
            if (!sawDamage && !probedInvalid && attackTicks == 3)
            {
                probedInvalid = true;
                await Task.Delay(220, ct).ConfigureAwait(false);
                var after = await _vision.ReadChatFlagsAsync(_input.TargetWindowHandle).ConfigureAwait(false);
                if (ScreenVisionReader.IsFreshNotAnEnemy(chatBaseline, after))
                {
                    notEnemy = true;
                    break;
                }
                chatBaseline = after;
            }

            await Task.Delay(Math.Clamp(Config.AttackIntervalMs, 250, 3000), ct).ConfigureAwait(false);

            if ((DateTime.UtcNow - lastHpDropUtc).TotalSeconds >= Math.Max(8, Config.StuckTimeoutSeconds))
            {
                double engagedSec = (DateTime.UtcNow - engageStartedUtc).TotalSeconds;
                if (!sawDamage && engagedSec < Math.Max(12, Config.StuckTimeoutSeconds))
                {
                    lastHpDropUtc = DateTime.UtcNow;
                    Log?.Invoke($"Still approaching/fighting {targetLabel} (HP read {hud.MonsterHpPercent:F0}%, no drop yet) — holding lock.");
                    continue;
                }

                Log?.Invoke($"Target {targetLabel} HP stuck at {hud.MonsterHpPercent:F0}% for {Config.StuckTimeoutSeconds}s — abandoning lock.");
                break;
            }
        }

        if (notEnemy)
        {
            Log?.Invoke($"Chat: not an enemy while locked on {targetLabel} — breaking target loop.");
            await HandleNotEnemyAsync(targetLabel, ct).ConfigureAwait(false);
            return;
        }

        if (killed)
        {
            KillsCount++;
            _consecutiveNotEnemySkips = 0;
            Log?.Invoke($"Killed {targetLabel}! (Kills: {KillsCount}) — looting immediately.");
            _committedTargetName = null;
            _lastEngagedName = null;
            _vision.ResetTargetBarMemory();
            await PerformPostKillLootSweepAsync(ct).ConfigureAwait(false);
        }
        else if (!ct.IsCancellationRequested)
        {
            _committedTargetName = null;
            _vision.ResetTargetBarMemory();
        }
    }

    /// <summary>
    /// How many consecutive empty/0% HP frames are required before we believe the mob is dead.
    /// Kept short when we already saw damage so loot starts before nearby players' drops get Space'd.
    /// </summary>
    private static int RequiredDeathConfirmReads(float lowestHpSeen, bool sawDamage)
    {
        if (lowestHpSeen <= 15f && sawDamage) return 2;
        if (lowestHpSeen <= 40f && sawDamage) return 3;
        if (sawDamage) return 4;
        return 8; // never saw damage — almost certainly a flicker / not a kill yet
    }

    private bool IsBlacklisted(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(_blacklistedTargetName))
            return false;
        if (DateTime.UtcNow > _blacklistUntilUtc)
        {
            _blacklistedTargetName = null;
            return false;
        }
        return NamesLikelySame(name, _blacklistedTargetName);
    }

    private async Task HandleNotEnemyAsync(string targetLabel, CancellationToken ct)
    {
        _committedTargetName = null;
        _lastEngagedName = null;
        _vision.ResetTargetBarMemory();
        _consecutiveNotEnemySkips++;

        if (!string.IsNullOrWhiteSpace(targetLabel) &&
            !targetLabel.Equals("Monster", StringComparison.OrdinalIgnoreCase))
        {
            _blacklistedTargetName = targetLabel;
            _blacklistUntilUtc = DateTime.UtcNow.AddSeconds(20);
        }

        // Esc clears the bad selection so Tab doesn't keep attacking the same player/NPC.
        await ClearAndRetargetAsync(ct, pressTab: true).ConfigureAwait(false);

        if (_consecutiveNotEnemySkips >= 3)
            await TripNotEnemyCircuitBreakerAsync(ct).ConfigureAwait(false);
    }

    private async Task TripNotEnemyCircuitBreakerAsync(CancellationToken ct)
    {
        Log?.Invoke($"Not-enemy loop detected ({_consecutiveNotEnemySkips}x) — pausing Tab/Attack and roaming.");
        _consecutiveNotEnemySkips = 0;
        _committedTargetName = null;
        _lastEngagedName = null;
        _vision.ResetTargetBarMemory();
        _targetScanCooldownUtc = DateTime.UtcNow.AddSeconds(4);
        await Task.Delay(200, ct).ConfigureAwait(false);
        if (Config.CircleRoamEnabled)
            await PerformCircleRoamStepAsync(ct).ConfigureAwait(false);
    }

    private async Task ClearAndRetargetAsync(CancellationToken ct, bool pressTab)
    {
        _committedTargetName = null;
        _vision.ResetTargetBarMemory();
        // Do NOT send Esc — in ROSE Online Esc opens the System Menu.
        // Tab past the bad target instead (twice to escape a sticky player select).
        if (pressTab && Config.AutoTargetEnabled)
        {
            if (_input.SendKey(Config.TargetKey)) ActionsSent++;
            await Task.Delay(220, ct).ConfigureAwait(false);
            if (_input.SendKey(Config.TargetKey)) ActionsSent++;
        }
        await Task.Delay(280, ct).ConfigureAwait(false);
    }

    private static bool NamesLikelySame(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        return ScreenVisionReader.MatchesTargetList(a, new[] { ScreenVisionReader.ExtractCoreMonsterName(b) })
               || ScreenVisionReader.MatchesTargetList(b, new[] { ScreenVisionReader.ExtractCoreMonsterName(a) });
    }

    /// <summary>
    /// Short wait for own drops, then loot. Aborts immediately if chat says
    /// "This item does not belong to you" (other players' piles nearby).
    /// </summary>
    private async Task PerformPostKillLootSweepAsync(CancellationToken ct)
    {
        if (!Config.AutoLootEnabled) return;

        CurrentPhase = "Looting Ground";
        int dropDelay = Math.Clamp(Config.LootDropDelayMs, 120, 2000);
        Log?.Invoke($"Looting in {dropDelay}ms ({Config.LootPressCount}x {Config.LootKey}; stop on \"not belong to you\")...");

        await Task.Delay(dropDelay, ct).ConfigureAwait(false);

        // Baseline so an old "does not belong to you" line does not cancel this sweep.
        var lootChat = await _vision.ReadChatFlagsAsync(_input.TargetWindowHandle).ConfigureAwait(false);

        int presses = Math.Clamp(Config.LootPressCount, 1, 10);
        int interval = Math.Clamp(Config.LootIntervalMs, 120, 1500);
        for (int i = 0; i < presses && !ct.IsCancellationRequested && _input.HasValidWindow; i++)
        {
            if (WindowInputBackend.IsUnboundKey(Config.LootKey) || KeysCollide(Config.LootKey, Config.AttackKey))
            {
                Log?.Invoke("Loot key is unbound or the same as Attack — skipping loot presses.");
                break;
            }
            if (_input.SendKey(Config.LootKey)) ActionsSent++;
            await Task.Delay(Math.Min(interval, 200), ct).ConfigureAwait(false);

            var chat = await _vision.ReadChatFlagsAsync(_input.TargetWindowHandle).ConfigureAwait(false);
            if (ScreenVisionReader.IsFreshNotYours(lootChat, chat))
            {
                Log?.Invoke("Chat: item does not belong to you — stopping loot sweep.");
                break;
            }
            lootChat = chat;

            // Remaining interval after OCR (OCR already burned ~time)
            int remain = interval - 200;
            if (remain > 40)
                await Task.Delay(remain, ct).ConfigureAwait(false);
        }

        await Task.Delay(200, ct).ConfigureAwait(false);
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

        // HARD RULE: never press pot/buff keys unless explicitly enabled AND key bound.
        // Never guess — if the player HP/MP bar wasn't read, do NOT drink (old code used pots
        // whenever PlayerBarDetected==false, which burned Alt+1 / pot hotkeys constantly).
        if (Config.AutoHpPotionEnabled
            && !WindowInputBackend.IsUnboundKey(Config.HpPotionKey)
            && hud.PlayerBarDetected
            && hud.PlayerHpPercent <= Config.HpPotionThresholdPercent
            && (now - _lastHpUtc).TotalSeconds >= Math.Max(1, Config.HpPotionCooldownSec))
        {
            if (_input.SendKey(Config.HpPotionKey))
            {
                ActionsSent++;
                _lastHpUtc = now;
                Log?.Invoke($"HP pot ({Config.HpPotionKey}) — HUD HP {hud.PlayerHpPercent:F0}% ≤ {Config.HpPotionThresholdPercent}%.");
            }
        }

        if (Config.AutoMpPotionEnabled
            && !WindowInputBackend.IsUnboundKey(Config.MpPotionKey)
            && hud.PlayerBarDetected
            && hud.PlayerMpPercent <= Config.MpPotionThresholdPercent
            && (now - _lastMpUtc).TotalSeconds >= Math.Max(1, Config.MpPotionCooldownSec))
        {
            if (_input.SendKey(Config.MpPotionKey))
            {
                ActionsSent++;
                _lastMpUtc = now;
                Log?.Invoke($"MP pot ({Config.MpPotionKey}) — HUD MP {hud.PlayerMpPercent:F0}% ≤ {Config.MpPotionThresholdPercent}%.");
            }
        }

        if (Config.AutoBuffEnabled
            && !WindowInputBackend.IsUnboundKey(Config.BuffKey)
            && (now - _lastBuffUtc).TotalSeconds >= Math.Max(5, Config.BuffIntervalSec))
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
