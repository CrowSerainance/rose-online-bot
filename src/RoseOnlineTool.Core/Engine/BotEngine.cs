using System.Numerics;
using RoseOnlineTool.Core.Actions;
using RoseOnlineTool.Core.Engine.Loot;
using RoseOnlineTool.Core.Models;

namespace RoseOnlineTool.Core.Engine;

public enum BotStateKind
{
    Standby,
    Hunt,
    Loot,
    Rest,
    Patrol
}

public interface IBotModule
{
    string Name { get; }
    bool Enabled { get; set; }
    void Tick(BotEngine engine, PlayerState player, List<EntityInfo> entities);
}

public sealed class AutoPotionModule : IBotModule
{
    public string Name => "AutoPotion";
    public bool Enabled { get; set; } = true;

    private DateTime _lastHpUseUtc = DateTime.MinValue;
    private DateTime _lastMpUseUtc = DateTime.MinValue;

    public void Tick(BotEngine engine, PlayerState player, List<EntityInfo> entities)
    {
        var profile = engine.Profile;
        if (!profile.AutoHpPotionEnabled && !profile.AutoMpPotionEnabled) return;

        var now = DateTime.UtcNow;
        if (profile.AutoHpPotionEnabled &&
            player.HpPercent < profile.AutoHpThresholdPercent &&
            (now - _lastHpUseUtc).TotalSeconds >= profile.AutoHpCooldownSec)
        {
            var inv = engine.Session.ReadInventory();
            var hpItem = inv.FirstOrDefault(i => i.ItemId == profile.AutoHpItemId);
            if (hpItem != null)
            {
                engine.Session.Actions.UseItem(hpItem.ItemDbId);
                _lastHpUseUtc = now;
            }
        }

        if (profile.AutoMpPotionEnabled &&
            player.MpPercent < profile.AutoMpThresholdPercent &&
            (now - _lastMpUseUtc).TotalSeconds >= profile.AutoMpCooldownSec)
        {
            var inv = engine.Session.ReadInventory();
            var mpItem = inv.FirstOrDefault(i => i.ItemId == profile.AutoMpItemId);
            if (mpItem != null)
            {
                engine.Session.Actions.UseItem(mpItem.ItemDbId);
                _lastMpUseUtc = now;
            }
        }
    }
}

public sealed class FollowModule : IBotModule
{
    public string Name => "Follow";
    public bool Enabled { get; set; } = true;
    private DateTime _lastMoveUtc = DateTime.MinValue;

    public void Tick(BotEngine engine, PlayerState player, List<EntityInfo> entities)
    {
        var profile = engine.Profile;
        if (!profile.FollowEnabled || string.IsNullOrWhiteSpace(profile.FollowPlayerName)) return;
        if ((DateTime.UtcNow - _lastMoveUtc).TotalMilliseconds < 600) return;

        var leader = entities.FirstOrDefault(e =>
            e.Kind == EntityKind.OtherPlayer &&
            e.Name.Equals(profile.FollowPlayerName, StringComparison.OrdinalIgnoreCase));

        if (leader != null && player.Distance2DTo(leader.Position.X, leader.Position.Y) > 250f)
        {
            engine.Session.Actions.MoveTo(leader.Position.X, leader.Position.Y, (short)player.Position.Z);
            _lastMoveUtc = DateTime.UtcNow;
        }
    }
}

public sealed class BackToCenterModule : IBotModule
{
    public string Name => "BackToCenter";
    public bool Enabled { get; set; } = true;
    private DateTime _lastReturnUtc = DateTime.MinValue;

    public void Tick(BotEngine engine, PlayerState player, List<EntityInfo> entities)
    {
        var profile = engine.Profile;
        if (!profile.BackToCenterEnabled || engine.CurrentTarget != null) return;
        if (profile.HuntingCenterX == 0 && profile.HuntingCenterY == 0) return;
        if ((DateTime.UtcNow - _lastReturnUtc).TotalMilliseconds < 1500) return;

        float dist = player.Distance2DTo(profile.HuntingCenterX, profile.HuntingCenterY);
        if (dist > profile.HuntingRadius)
        {
            engine.Session.Actions.MoveTo(profile.HuntingCenterX, profile.HuntingCenterY, (short)player.Position.Z);
            _lastReturnUtc = DateTime.UtcNow;
        }
    }
}

/// <summary>
/// Unified FSM Bot Engine consolidating:
/// - WineBotRose's FSM + Buff check + Healer/Revive + Pluggable Modules + Loot Filter
/// - RoseOnlineBot's Animation-aware combat + Stuck target detection + AOE safety cap + Sit-to-Rest
/// </summary>
public sealed class BotEngine : IDisposable
{
    public GameSession Session { get; }
    public BotProfile Profile { get; set; }
    public ILootFilter LootFilter { get; private set; }
    public List<IBotModule> Modules { get; } = new();

    public BotStateKind CurrentState { get; private set; } = BotStateKind.Standby;
    public EntityInfo? CurrentTarget { get; private set; }
    public PlayerState? LastPlayerState { get; private set; }
    public bool IsRunning => _cts != null && !_cts.IsCancellationRequested;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int _stuckCounter;
    private int _waypointIndex;
    private readonly HashSet<ushort> _unreachableTargetIds = new();

    public event Action<BotStateKind>? StateChanged;
    public event Action<string>? Log;

    public BotEngine(GameSession session, BotProfile profile)
    {
        Session = session;
        Profile = profile;
        LootFilter = new ProfileLootFilter(profile, () => LastPlayerState?.DbId ?? 0);

        Modules.Add(new AutoPotionModule());
        Modules.Add(new FollowModule());
        Modules.Add(new BackToCenterModule());

        Session.SkillCooldownTriggered += OnSkillCooldownTriggered;
    }

    public void UpdateProfile(BotProfile profile)
    {
        Profile = profile;
        LootFilter = new ProfileLootFilter(profile, () => LastPlayerState?.DbId ?? 0);
    }

    public void Start()
    {
        if (IsRunning) return;
        _unreachableTargetIds.Clear();
        _stuckCounter = 0;
        SetState(BotStateKind.Hunt);
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        Log?.Invoke($"Bot engine started in {Profile.HuntMode} mode.");
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        CurrentTarget = null;
        SetState(BotStateKind.Standby);
        Log?.Invoke("Bot engine stopped.");
    }

    private void SetState(BotStateKind next)
    {
        if (CurrentState == next) return;
        CurrentState = next;
        StateChanged?.Invoke(next);
        Log?.Invoke($"State -> {next}");
    }

    private void OnSkillCooldownTriggered(ushort skillId)
    {
        foreach (var skill in Profile.Skills)
        {
            if (skill.SkillId == skillId || skill.VariantIds.Contains((short)skillId))
                skill.LastUsedUtc = DateTime.UtcNow;
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!Session.IsAttached)
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                var player = Session.ReadPlayerState();
                if (player == null)
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    continue;
                }
                LastPlayerState = player;

                if (!player.HasSaneStats)
                {
                    Log?.Invoke($"Memory offsets do not match this client build (raw HP={player.Hp}/{player.MaxHp}). Use Universal Hotkey Mode or update Data/offsets.json in Advanced Tools.");
                    Stop();
                    break;
                }

                if (player.Hp <= 0)
                {
                    SetState(BotStateKind.Standby);
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                var entities = Session.ReadNearbyEntities();

                // Execute all enabled pluggable modules (AutoPotion, Follow, BackToCenter)
                foreach (var mod in Modules)
                {
                    if (mod.Enabled)
                        mod.Tick(this, player, entities);
                }

                // Wait while casting/executing skill (RoseOnlineBot animation awareness)
                if (player.Animation is AnimationState.PrepareSkill or AnimationState.ExecutingSkill)
                {
                    await Task.Delay(150, ct).ConfigureAwait(false);
                    continue;
                }

                switch (CurrentState)
                {
                    case BotStateKind.Rest:
                        TickRest(player);
                        break;
                    case BotStateKind.Loot:
                        TickLoot(player);
                        break;
                    case BotStateKind.Hunt:
                        TickHunt(player, entities);
                        break;
                    case BotStateKind.Patrol:
                        TickPatrol(player, entities);
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"Engine tick error: {ex.Message}");
            }

            await Task.Delay(120, ct).ConfigureAwait(false);
        }
    }

    private void TickRest(PlayerState player)
    {
        if (player.HpPercent >= Profile.RestUntilHpPercent || !Session.AggroedMobDbIds.IsEmpty)
        {
            if (player.Animation == AnimationState.Sit)
                Session.Actions.ToggleSit();
            SetState(BotStateKind.Hunt);
            return;
        }

        if (player.Animation == AnimationState.Stand)
            Session.Actions.ToggleSit();
    }

    private void TickLoot(PlayerState player)
    {
        while (Session.PacketDrops.TryDequeue(out var drop))
        {
            if (!LootFilter.ShouldPickup(drop)) continue;
            if (player.Distance2DTo(drop.Position.X, drop.Position.Y) > Profile.MaxLootDistance) continue;

            if (player.Distance2DTo(drop.Position.X, drop.Position.Y) > 150f)
                Session.Actions.MoveTo(drop.Position.X, drop.Position.Y, (short)player.Position.Z);

            Session.Actions.PickupItem(drop.ObjectId);
            return;
        }

        SetState(BotStateKind.Hunt);
    }

    private void TickHunt(PlayerState player, List<EntityInfo> entities)
    {
        // 1. Check loot queue first
        if (Profile.AutoLootEnabled && !Session.PacketDrops.IsEmpty)
        {
            SetState(BotStateKind.Loot);
            return;
        }

        // 2. Check rest threshold when out of combat
        if (Profile.AutoRestEnabled &&
            CurrentTarget == null &&
            player.HpPercent < Profile.RestBelowHpPercent &&
            Session.AggroedMobDbIds.IsEmpty)
        {
            SetState(BotStateKind.Rest);
            return;
        }

        // 3. Healer priority (fixed WineBotRose HealerHunt: Hp <= 0 for revive, lowest HP% first)
        if (Profile.HuntMode == HuntMode.Healer && Profile.PlayersToHeal.Count > 0)
        {
            var ally = entities
                .Where(e => e.Kind == EntityKind.OtherPlayer &&
                            Profile.PlayersToHeal.Contains(e.Name, StringComparer.OrdinalIgnoreCase))
                .OrderBy(e => e.HpPercent)
                .FirstOrDefault();

            if (ally != null)
            {
                if (ally.Hp <= 0)
                {
                    var revive = Profile.Skills.FirstOrDefault(s => s.Enabled && s.Role == SkillRole.Revive && !s.IsOnCooldown);
                    if (revive != null)
                    {
                        Session.Actions.CastTargetSkill(ally.DbId, revive.Slot);
                        revive.LastUsedUtc = DateTime.UtcNow;
                        return;
                    }
                }
                else if (ally.HpPercent < Profile.HealBelowHpPercent)
                {
                    var heal = Profile.Skills.FirstOrDefault(s => s.Enabled && s.Role == SkillRole.HealTarget && !s.IsOnCooldown && s.ManaCost <= player.Mp);
                    if (heal != null)
                    {
                        Session.Actions.CastTargetSkill(ally.DbId, heal.Slot);
                        heal.LastUsedUtc = DateTime.UtcNow;
                        return;
                    }
                }
            }
        }

        // 4. Buff maintenance (from WineBotRose DefaultHunt)
        var missingBuff = Profile.Skills.FirstOrDefault(s =>
            s.Enabled &&
            s.Role == SkillRole.Buff &&
            !s.IsOnCooldown &&
            s.ManaCost <= player.Mp &&
            !player.ActiveBuffIds.Contains((ushort)s.SkillId));

        if (missingBuff != null)
        {
            Session.Actions.CastSelfSkill(missingBuff.Slot);
            missingBuff.LastUsedUtc = DateTime.UtcNow;
            return;
        }

        // 5. Acquire or validate target
        var mobs = entities.Where(e =>
            e.Kind == EntityKind.Monster &&
            e.IsAlive &&
            !Profile.MonsterIgnoreIds.Contains(e.StbId) &&
            !_unreachableTargetIds.Contains(e.LocalId) &&
            (Profile.MonsterWhitelistIds.Count == 0 || Profile.MonsterWhitelistIds.Contains(e.StbId))).ToList();

        if (CurrentTarget != null)
        {
            CurrentTarget = mobs.FirstOrDefault(m => m.LocalId == CurrentTarget.LocalId && m.IsAlive);
            if (CurrentTarget == null) _stuckCounter = 0;
        }

        if (CurrentTarget == null)
        {
            // Prioritize mobs currently aggroed on us (from RoseOnlineBot 0x799 packet tracking)
            CurrentTarget = mobs
                .Where(m => Session.AggroedMobDbIds.ContainsKey(m.DbId))
                .OrderBy(m => m.Distance2DTo(player.Position))
                .FirstOrDefault();

            CurrentTarget ??= mobs
                .Where(m => Profile.HuntingCenterX == 0 && Profile.HuntingCenterY == 0 ||
                            Vector2.Distance(new Vector2(m.Position.X, m.Position.Y), new Vector2(Profile.HuntingCenterX, Profile.HuntingCenterY)) <= Profile.HuntingRadius)
                .OrderBy(m => m.Distance2DTo(player.Position))
                .FirstOrDefault();

            if (CurrentTarget == null)
            {
                if (Profile.Waypoints.Count > 0)
                    SetState(BotStateKind.Patrol);
                return;
            }
        }

        // 6. Execute AOE or single-target skills with RoseOnlineBot safety cap
        foreach (var skill in Profile.Skills.Where(s => s.Enabled && !s.IsOnCooldown && s.ManaCost <= player.Mp))
        {
            if (skill.Role == SkillRole.AoeAttack)
            {
                int inRange = mobs.Count(m => m.Distance2DTo(player.Position) <= skill.Range);
                if (inRange == 0) continue;
                if (Profile.HuntMode == HuntMode.Solo && (inRange > Profile.MaxAoeMobsInRange || player.HpPercent < 50f))
                    continue;

                Session.Actions.CastSelfSkill(skill.Slot);
                skill.LastUsedUtc = DateTime.UtcNow;
                return;
            }

            if (skill.Role == SkillRole.Attack)
            {
                Session.Actions.CastTargetSkill(CurrentTarget.DbId, skill.Slot);
                skill.LastUsedUtc = DateTime.UtcNow;
                return;
            }
        }

        // 7. Normal attack & stuck detection
        if (Profile.UseNormalAttack && player.Animation is AnimationState.Stand or AnimationState.Sit)
        {
            Session.Actions.NormalAttack(CurrentTarget.DbId);
            if (++_stuckCounter >= 10)
            {
                Log?.Invoke($"Skipping unreachable target {CurrentTarget}");
                _unreachableTargetIds.Add(CurrentTarget.LocalId);
                CurrentTarget = null;
                _stuckCounter = 0;
            }
        }
        else
        {
            _stuckCounter = 0;
        }
    }

    private void TickPatrol(PlayerState player, List<EntityInfo> entities)
    {
        if (Profile.Waypoints.Count == 0)
        {
            SetState(BotStateKind.Hunt);
            return;
        }

        var wp = Profile.Waypoints[_waypointIndex % Profile.Waypoints.Count];
        if (player.Distance2DTo(wp.X, wp.Y) < 150f)
        {
            _waypointIndex = (_waypointIndex + 1) % Profile.Waypoints.Count;
            SetState(BotStateKind.Hunt);
            return;
        }

        if (player.Animation != AnimationState.Run)
            Session.Actions.MoveTo(wp.X, wp.Y, (short)player.Position.Z);
    }

    public void Dispose() => Stop();
}
