using System.Text.Json;
using RoseOnlineTool.Core.Models;

namespace RoseOnlineTool.Core.Data;

public sealed class CatalogEntry
{
    public int ID { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? Type { get; set; }

    public string BestName => !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName! : Name;
    public override string ToString() => $"[{ID}] {BestName}";
}

/// <summary>
/// Consolidated O(1) dictionary-backed game database loading all 13 curated JSON tables
/// from WineBotRose without relying on CLR module path hacks.
/// </summary>
public sealed class GameDatabase
{
    public Dictionary<int, CatalogEntry> Monsters { get; } = new();
    public Dictionary<int, CatalogEntry> Skills { get; } = new();
    public Dictionary<ItemCategory, Dictionary<int, CatalogEntry>> ItemsByCategory { get; } = new();

    public string DataDirectory { get; private set; } = string.Empty;
    public int TotalLoadedRecords => Monsters.Count + Skills.Count + ItemsByCategory.Values.Sum(d => d.Count);

    public static GameDatabase LoadFromDirectory(string dataDirectory)
    {
        var db = new GameDatabase { DataDirectory = dataDirectory };
        if (!Directory.Exists(dataDirectory))
            return db;

        LoadInto(Path.Combine(dataDirectory, "MonsterList.json"), db.Monsters);
        LoadInto(Path.Combine(dataDirectory, "SkillList.json"), db.Skills);

        db.LoadCategory(ItemCategory.Usable, "UseItemList.json");
        db.LoadCategory(ItemCategory.Weapon, "WeaponItemList.json");
        db.LoadCategory(ItemCategory.ChestArmor, "BodyItemList.json");
        db.LoadCategory(ItemCategory.Hat, "HeadItemList.json");
        db.LoadCategory(ItemCategory.Gloves, "ArmItemList.json");
        db.LoadCategory(ItemCategory.Shoes, "FootItemList.json");
        db.LoadCategory(ItemCategory.Shield, "ShieldItemList.json");
        db.LoadCategory(ItemCategory.Accessory, "AccesoriesItemList.json");
        db.LoadCategory(ItemCategory.Gem, "GemItemList.json");
        db.LoadCategory(ItemCategory.Material, "MaterialItemList.json");
        db.LoadCategory(ItemCategory.SpecialMaterial, "MaterialItemList.json");
        db.LoadCategory(ItemCategory.CartOrMount, "MountItemList.json");

        return db;
    }

    private void LoadCategory(ItemCategory category, string fileName)
    {
        var map = new Dictionary<int, CatalogEntry>();
        LoadInto(Path.Combine(DataDirectory, fileName), map);
        ItemsByCategory[category] = map;
    }

    private static void LoadInto(string filePath, Dictionary<int, CatalogEntry> target)
    {
        if (!File.Exists(filePath)) return;

        var json = File.ReadAllText(filePath);
        var entries = JsonSerializer.Deserialize<List<CatalogEntry>>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        if (entries == null) return;

        foreach (var entry in entries)
        {
            if (!target.ContainsKey(entry.ID))
                target[entry.ID] = entry;
        }
    }

    public string ResolveMonsterName(int stbId) =>
        Monsters.TryGetValue(stbId, out var m) && !string.IsNullOrWhiteSpace(m.BestName)
            ? m.BestName
            : $"Monster #{stbId}";

    public string ResolveSkillName(int skillId) =>
        Skills.TryGetValue(skillId, out var s) && !string.IsNullOrWhiteSpace(s.BestName)
            ? s.BestName
            : $"Skill #{skillId}";

    public string ResolveItemName(ItemCategory category, int itemId)
    {
        if (ItemsByCategory.TryGetValue(category, out var dict) &&
            dict.TryGetValue(itemId, out var item) &&
            !string.IsNullOrWhiteSpace(item.BestName))
        {
            return item.BestName;
        }

        return $"{category} #{itemId}";
    }

    public IEnumerable<CatalogEntry> SearchMonsters(string query, int limit = 200)
    {
        return Monsters.Values
            .Where(m => !string.IsNullOrWhiteSpace(m.BestName) &&
                        (string.IsNullOrWhiteSpace(query) ||
                         m.BestName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         m.ID.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(m => m.ID)
            .Take(limit);
    }

    public IEnumerable<CatalogEntry> SearchSkills(string query, int limit = 200)
    {
        return Skills.Values
            .Where(s => !string.IsNullOrWhiteSpace(s.BestName) &&
                        (string.IsNullOrWhiteSpace(query) ||
                         s.BestName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         s.ID.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.ID)
            .Take(limit);
    }

    public IEnumerable<CatalogEntry> SearchItems(ItemCategory category, string query, int limit = 200)
    {
        if (!ItemsByCategory.TryGetValue(category, out var dict))
            return Enumerable.Empty<CatalogEntry>();

        return dict.Values
            .Where(i => !string.IsNullOrWhiteSpace(i.BestName) &&
                        (string.IsNullOrWhiteSpace(query) ||
                         i.BestName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         i.ID.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(i => i.ID)
            .Take(limit);
    }
}
