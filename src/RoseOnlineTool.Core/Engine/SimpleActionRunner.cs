using RoseOnlineTool.Core.Actions;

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
    public bool AutoTargetEnabled { get; set; } = true;
    public string TargetKey { get; set; } = "Tab";
    public int TargetIntervalMs { get; set; } = 2500;

    public bool AutoAttackEnabled { get; set; } = true;
    public string AttackKey { get; set; } = "F1";
    public int AttackIntervalMs { get; set; } = 600;

    public bool AutoLootEnabled { get; set; } = true;
    public string LootKey { get; set; } = "Space";
    public int LootIntervalMs { get; set; } = 1200;

    public bool AutoHpPotionEnabled { get; set; }
    public string HpPotionKey { get; set; } = "F9";
    public int HpPotionIntervalSec { get; set; } = 15;

    public bool AutoMpPotionEnabled { get; set; }
    public string MpPotionKey { get; set; } = "F10";
    public int MpPotionIntervalSec { get; set; } = 20;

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
/// Patch-independent background hotkey automation loop so users can run combat,
/// skills, looting, potions, and buffs immediately even when memory offsets shift after a game update.
/// </summary>
public sealed class SimpleActionRunner : IDisposable
{
    private readonly WindowInputBackend _input;
    public SimpleActionConfig Config { get; set; } = new();
    public bool IsRunning => _cts != null && !_cts.IsCancellationRequested;
    public long ActionsSent { get; private set; }
    public DateTime StartedAtUtc { get; private set; }

    private CancellationTokenSource? _cts;
    private DateTime _lastTargetUtc = DateTime.MinValue;
    private DateTime _lastAttackUtc = DateTime.MinValue;
    private DateTime _lastLootUtc = DateTime.MinValue;
    private DateTime _lastHpUtc = DateTime.MinValue;
    private DateTime _lastMpUtc = DateTime.MinValue;
    private DateTime _lastBuffUtc = DateTime.MinValue;

    public event Action<string>? Log;

    public SimpleActionRunner(WindowInputBackend input)
    {
        _input = input;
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
        StartedAtUtc = DateTime.UtcNow;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(_cts.Token));
        Log?.Invoke("Simple Automation started (Universal Hotkey Mode).");
        return true;
    }

    public void Stop()
    {
        if (!IsRunning) return;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        Log?.Invoke($"Simple Automation stopped ({ActionsSent} actions sent).");
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_input.HasValidWindow)
                {
                    Log?.Invoke("Game window closed. Stopping automation.");
                    Stop();
                    break;
                }

                var now = DateTime.UtcNow;

                if (Config.AutoBuffEnabled && (now - _lastBuffUtc).TotalSeconds >= Math.Max(5, Config.BuffIntervalSec))
                {
                    if (_input.SendKey(Config.BuffKey)) { ActionsSent++; _lastBuffUtc = now; }
                }

                if (Config.AutoHpPotionEnabled && (now - _lastHpUtc).TotalSeconds >= Math.Max(1, Config.HpPotionIntervalSec))
                {
                    if (_input.SendKey(Config.HpPotionKey)) { ActionsSent++; _lastHpUtc = now; }
                }

                if (Config.AutoMpPotionEnabled && (now - _lastMpUtc).TotalSeconds >= Math.Max(1, Config.MpPotionIntervalSec))
                {
                    if (_input.SendKey(Config.MpPotionKey)) { ActionsSent++; _lastMpUtc = now; }
                }

                if (Config.AutoTargetEnabled && (now - _lastTargetUtc).TotalMilliseconds >= Math.Max(200, Config.TargetIntervalMs))
                {
                    if (_input.SendKey(Config.TargetKey)) { ActionsSent++; _lastTargetUtc = now; }
                }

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

                if (Config.AutoAttackEnabled && (now - _lastAttackUtc).TotalMilliseconds >= Math.Max(150, Config.AttackIntervalMs))
                {
                    if (_input.SendKey(Config.AttackKey)) { ActionsSent++; _lastAttackUtc = now; }
                }

                if (Config.AutoLootEnabled && (now - _lastLootUtc).TotalMilliseconds >= Math.Max(200, Config.LootIntervalMs))
                {
                    if (_input.SendKey(Config.LootKey)) { ActionsSent++; _lastLootUtc = now; }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"Action runner error: {ex.Message}");
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    public void Dispose() => Stop();
}
