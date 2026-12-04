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

    public static GameDatabase LoadFromDirectory(string dataDirectory, System.Reflection.Assembly? resourceAssembly = null)
    {
        var db = new GameDatabase { DataDirectory = Directory.Exists(dataDirectory) ? dataDirectory : "(embedded)" };

        LoadInto(dataDirectory, "MonsterList.json", db.Monsters, resourceAssembly);
        LoadInto(dataDirectory, "SkillList.json", db.Skills, resourceAssembly);

        db.LoadCategory(dataDirectory, ItemCategory.Usable, "UseItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.Weapon, "WeaponItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.ChestArmor, "BodyItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.Hat, "HeadItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.Gloves, "ArmItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.Shoes, "FootItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.Shield, "ShieldItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.Accessory, "AccesoriesItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.Gem, "GemItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.Material, "MaterialItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.SpecialMaterial, "MaterialItemList.json", resourceAssembly);
        db.LoadCategory(dataDirectory, ItemCategory.CartOrMount, "MountItemList.json", resourceAssembly);

        return db;
    }

    private void LoadCategory(string dataDirectory, ItemCategory category, string fileName, System.Reflection.Assembly? resourceAssembly)
    {
        var map = new Dictionary<int, CatalogEntry>();
        LoadInto(dataDirectory, fileName, map, resourceAssembly);
        ItemsByCategory[category] = map;
    }

    private static void LoadInto(string dataDirectory, string fileName, Dictionary<int, CatalogEntry> target, System.Reflection.Assembly? resourceAssembly)
    {
        string? json = null;
        string diskPath = Path.Combine(dataDirectory, fileName);
        if (File.Exists(diskPath))
        {
            json = File.ReadAllText(diskPath);
        }
        else if (resourceAssembly != null)
        {
            var resName = resourceAssembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase) ||
                                     n.Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (resName != null)
            {
                using var stream = resourceAssembly.GetManifestResourceStream(resName);
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    json = reader.ReadToEnd();
                }
            }
        }

        if (string.IsNullOrWhiteSpace(json)) return;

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
