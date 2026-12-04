using System.Numerics;
using System.Text.Json.Serialization;

namespace RoseOnlineTool.Core.Models;

public enum AnimationState : byte
{
    Stand = 0,
    Run = 1,
    Attack = 2,
    Sit = 4,
    PrepareSkill = 5,
    ExecutingSkill = 6,
    Dead = 7,
    Unknown = 255
}

public enum EntityKind
{
    Unknown = 0,
    Player = 1,
    OtherPlayer = 2,
    Monster = 3,
    Npc = 4,
    DroppedItem = 5
}

public enum ItemCategory : short
{
    Unknown = 0x00,
    Face = 0x01,
    Hat = 0x02,
    ChestArmor = 0x03,
    Gloves = 0x04,
    Shoes = 0x05,
    Back = 0x06,
    Accessory = 0x07,
    Weapon = 0x08,
    Shield = 0x09,
    Usable = 0x0A,
    Gem = 0x0B,
    Material = 0x0C,
    Quest = 0x0D,
    CartOrMount = 0x0E,
    SpecialMaterial = 0x0F
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkillRole
{
    Attack,
    AoeAttack,
    Buff,
    HealTarget,
    Revive
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HuntMode
{
    Solo,
    PartySingleTarget,
    PartyAoe,
    Healer
}

public sealed class PlayerState
{
    public long ObjectPointer { get; set; }
    public ushort LocalId { get; set; }
    public ushort DbId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Hp { get; set; }
    public int MaxHp { get; set; }
    public int Mp { get; set; }
    public int MaxMp { get; set; }
    public Vector3 Position { get; set; }
    public AnimationState Animation { get; set; } = AnimationState.Stand;
    public short TargetId { get; set; }
    public List<ushort> ActiveBuffIds { get; set; } = new();

    public float HpPercent => MaxHp > 0 ? (Hp / (float)MaxHp) * 100f : 0f;
    public float MpPercent => MaxMp > 0 ? (Mp / (float)MaxMp) * 100f : 0f;

    /// <summary>
    /// Detects shifted/outdated memory struct offsets (e.g. negative or astronomical HP/MP values).
    /// </summary>
    public bool HasSaneStats =>
        MaxHp is > 0 and < 10_000_000 &&
        Hp is >= 0 and <= 10_000_000 &&
        MaxMp is >= 0 and < 10_000_000 &&
        Mp is >= 0 and <= 10_000_000;

    public float DistanceTo(Vector3 other) => Vector3.Distance(Position, other);
    public float Distance2DTo(float x, float y) => Vector2.Distance(new Vector2(Position.X, Position.Y), new Vector2(x, y));
}

public sealed class EntityInfo
{
    public long ObjectPointer { get; set; }
    public ushort LocalId { get; set; }
    public ushort DbId { get; set; }
    public int StbId { get; set; }
    public EntityKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Hp { get; set; }
    public int MaxHp { get; set; }
    public Vector3 Position { get; set; }

    public bool IsAlive => Hp > 0;
    public float HpPercent => MaxHp > 0 ? (Hp / (float)MaxHp) * 100f : 0f;

    public float Distance2DTo(Vector3 other) => Vector2.Distance(new Vector2(Position.X, Position.Y), new Vector2(other.X, other.Y));

    public override string ToString() => $"[{LocalId:X}] {Name} ({Hp}/{MaxHp})";
}

public sealed class DroppedItemInfo
{
    public long ObjectPointer { get; set; }
    public ushort ObjectId { get; set; }
    public ushort OwnerDbId { get; set; }
    public ItemCategory Category { get; set; }
    public uint ItemId { get; set; }
    public uint Quantity { get; set; } = 1;
    public uint Money { get; set; }
    public byte RefineGrade { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public Vector3 Position { get; set; }
    public DateTime SeenAtUtc { get; set; } = DateTime.UtcNow;

    public float Distance2DTo(Vector3 other) => Vector2.Distance(new Vector2(Position.X, Position.Y), new Vector2(other.X, other.Y));
}

public sealed class InventoryItemInfo
{
    public string Tab { get; set; } = "Consumables";
    public int Slot { get; set; }
    public ulong ItemDbId { get; set; }
    public short ItemId { get; set; }
    public ItemCategory Category { get; set; }
    public int Amount { get; set; }
    public string DisplayName { get; set; } = string.Empty;

    public override string ToString() => $"[{Tab} #{Slot}] {DisplayName} x{Amount} (ID:{ItemId})";
}

public sealed class SkillConfig
{
    public int SkillId { get; set; }
    public string Name { get; set; } = string.Empty;
    public short Slot { get; set; }
    public SkillRole Role { get; set; } = SkillRole.Attack;
    public int ManaCost { get; set; }
    public int CooldownMs { get; set; } = 2000;
    public float Range { get; set; } = 400f;
    public bool Enabled { get; set; } = true;
    public List<short> VariantIds { get; set; } = new();

    [JsonIgnore]
    public DateTime LastUsedUtc { get; set; } = DateTime.MinValue;

    [JsonIgnore]
    public bool IsOnCooldown => (DateTime.UtcNow - LastUsedUtc).TotalMilliseconds < CooldownMs;
}

public sealed class ShopPriceEntry
{
    public DateTime ObservedAtUtc { get; set; } = DateTime.UtcNow;
    public string Mode { get; set; } = "Selling";
    public ushort ItemId { get; set; }
    public uint ItemId32 { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public uint Price { get; set; }
    public float ShopX { get; set; }
    public float ShopY { get; set; }
}

public sealed class Waypoint
{
    public int Index { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public string Label { get; set; } = string.Empty;

    public override string ToString() => string.IsNullOrEmpty(Label) ? $"#{Index} ({X:F1}, {Y:F1})" : $"#{Index} {Label} ({X:F1}, {Y:F1})";
}

public sealed class BotProfile
{
    public string ProfileName { get; set; } = "Default";
    public HuntMode HuntMode { get; set; } = HuntMode.Solo;
    public bool UseNormalAttack { get; set; } = true;
    public float HuntingCenterX { get; set; }
    public float HuntingCenterY { get; set; }
    public float HuntingRadius { get; set; } = 1500f;
    public bool BackToCenterEnabled { get; set; } = true;
    public int MaxAoeMobsInRange { get; set; } = 4;

    // Rest & Potions
    public bool AutoRestEnabled { get; set; } = true;
    public float RestBelowHpPercent { get; set; } = 50f;
    public float RestUntilHpPercent { get; set; } = 95f;
    public bool AutoHpPotionEnabled { get; set; }
    public float AutoHpThresholdPercent { get; set; } = 60f;
    public int AutoHpCooldownSec { get; set; } = 3;
    public short AutoHpItemId { get; set; }
    public bool AutoMpPotionEnabled { get; set; }
    public float AutoMpThresholdPercent { get; set; } = 40f;
    public int AutoMpCooldownSec { get; set; } = 3;
    public short AutoMpItemId { get; set; }

    // Healer / Party
    public float HealBelowHpPercent { get; set; } = 75f;
    public List<string> PlayersToHeal { get; set; } = new();
    public string FollowPlayerName { get; set; } = string.Empty;
    public bool FollowEnabled { get; set; }
    public bool PartyLootMode { get; set; }

    // Target & Skill Lists
    public HashSet<int> MonsterWhitelistIds { get; set; } = new();
    public HashSet<int> MonsterIgnoreIds { get; set; } = new(Enumerable.Range(781, 120)); // Summoned NPCs 781..900 from RoseOnlineBot
    public List<SkillConfig> Skills { get; set; } = new();

    // Loot Filter
    public bool AutoLootEnabled { get; set; } = true;
    public float MaxLootDistance { get; set; } = 1800f;
    public bool UseAdvancedLootFilter { get; set; }
    public HashSet<ItemCategory> QuickLootCategories { get; set; } = new()
    {
        ItemCategory.Weapon, ItemCategory.Shield, ItemCategory.ChestArmor,
        ItemCategory.Hat, ItemCategory.Gloves, ItemCategory.Shoes,
        ItemCategory.Accessory, ItemCategory.Gem, ItemCategory.Material, ItemCategory.Usable
    };
    public Dictionary<ItemCategory, HashSet<int>> AdvancedLootWhitelist { get; set; } = new();

    // Waypoints
    public List<Waypoint> Waypoints { get; set; } = new();
}
