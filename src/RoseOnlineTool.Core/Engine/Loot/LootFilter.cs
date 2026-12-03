using RoseOnlineTool.Core.Models;

namespace RoseOnlineTool.Core.Engine.Loot;

public interface ILootFilter
{
    bool ShouldPickup(DroppedItemInfo item);
}

/// <summary>
/// Consolidated loot filter unifying WineBotRose's QuickFilter & AdvancedFilter
/// with RoseOnlineBot's owner/party ownership checks.
/// </summary>
public sealed class ProfileLootFilter : ILootFilter
{
    private readonly BotProfile _profile;
    private readonly Func<ushort> _getPlayerDbId;

    public ProfileLootFilter(BotProfile profile, Func<ushort> getPlayerDbId)
    {
        _profile = profile;
        _getPlayerDbId = getPlayerDbId;
    }

    public bool ShouldPickup(DroppedItemInfo item)
    {
        if (!_profile.AutoLootEnabled) return false;

        // Ownership check from RoseOnlineBot
        ushort myDbId = _getPlayerDbId();
        if (!_profile.PartyLootMode && item.OwnerDbId != 0 && myDbId != 0 && item.OwnerDbId != myDbId)
            return false;

        // Always pick up Zulie (money drops)
        if (item.Money > 0) return true;

        if (_profile.UseAdvancedLootFilter)
        {
            return _profile.AdvancedLootWhitelist.TryGetValue(item.Category, out var allowedIds) &&
                   allowedIds.Contains((int)item.ItemId);
        }

        return _profile.QuickLootCategories.Contains(item.Category);
    }
}
