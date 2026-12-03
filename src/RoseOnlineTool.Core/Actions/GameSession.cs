using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using RoseOnlineTool.Core.Data;
using RoseOnlineTool.Core.Memory;
using RoseOnlineTool.Core.Models;
using RoseOnlineTool.Core.Offsets;
using RoseOnlineTool.Core.Protocol;

namespace RoseOnlineTool.Core.Actions;

public interface IGameActionBackend
{
    string BackendName { get; }
    void MoveTo(float x, float y, short z);
    void NormalAttack(ushort targetDbId);
    void CastTargetSkill(ushort targetDbId, short skillSlot);
    void CastSelfSkill(short skillSlot);
    void PickupItem(ushort objectId);
    void UseItem(ulong itemDbId);
    void ToggleSit();
    void ToggleCart();
    void OpenShop(ushort playerDbId);
}

/// <summary>
/// Outbound packet queue backend that formats Rose Online packets using PacketBuilder
/// and raises an event for any attached transport (pipe bridge, injected export, or dry-run logger).
/// </summary>
public sealed class PacketActionBackend : IGameActionBackend
{
    public string BackendName => "PacketProtocol";
    public event Action<PacketOpcode, byte[]>? PacketDispatched;

    private void Dispatch(PacketOpcode opcode, byte[] packet) => PacketDispatched?.Invoke(opcode, packet);

    public void MoveTo(float x, float y, short z) => Dispatch(PacketOpcode.MoveCommand, PacketBuilder.BuildMove(x, y, z));
    public void NormalAttack(ushort targetDbId) => Dispatch(PacketOpcode.AttackTarget, PacketBuilder.BuildAttack(targetDbId));
    public void CastTargetSkill(ushort targetDbId, short skillSlot) => Dispatch(PacketOpcode.CastTargetSkill, PacketBuilder.BuildCastTargetSkill(targetDbId, skillSlot));
    public void CastSelfSkill(short skillSlot) => Dispatch(PacketOpcode.CastSelfSkill, PacketBuilder.BuildCastSelfSkill(skillSlot));
    public void PickupItem(ushort objectId) => Dispatch(PacketOpcode.PickupFieldItem, PacketBuilder.BuildPickupItem(objectId));
    public void UseItem(ulong itemDbId) => Dispatch(PacketOpcode.UseItem, PacketBuilder.BuildUseItem(itemDbId));
    public void ToggleSit() => Dispatch(PacketOpcode.ToggleSitOrCart, PacketBuilder.BuildToggleSit());
    public void ToggleCart() => Dispatch(PacketOpcode.ToggleSitOrCart, PacketBuilder.BuildToggleCart());
    public void OpenShop(ushort playerDbId) => Dispatch(PacketOpcode.PersonalStoreList, PacketBuilder.BuildOpenPersonalShop(playerDbId));
}

/// <summary>
/// Unified session managing process attachment, signature resolution, external memory reading,
/// packet interception, and shop/drop/aggro caches.
/// </summary>
public sealed class GameSession : IDisposable
{
    public OffsetConfig Offsets { get; }
    public GameDatabase Database { get; }
    public ExternalMemory? Memory { get; private set; }
    public Process? AttachedProcess { get; private set; }
    public IGameActionBackend Actions { get; set; }
    public NamedPipePacketBridge PacketBridge { get; }

    public Dictionary<string, SignatureScanResult> ResolvedSignatures { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentQueue<DroppedItemInfo> PacketDrops { get; } = new();
    public ConcurrentDictionary<ushort, DateTime> AggroedMobDbIds { get; } = new();
    public ConcurrentBag<ShopPriceEntry> ShopPrices { get; } = new();

    public bool IsAttached => Memory is { IsValid: true } && AttachedProcess is { HasExited: false };
    public float LastShopX { get; set; }
    public float LastShopY { get; set; }

    public event Action<string>? Log;
    public event Action<PacketOpcode, byte[]>? PacketLogged;
    public event Action<ushort>? SkillCooldownTriggered;

    public GameSession(OffsetConfig offsets, GameDatabase database)
    {
        Offsets = offsets;
        Database = database;
        var backend = new PacketActionBackend();
        backend.PacketDispatched += (op, bytes) =>
        {
            PacketLogged?.Invoke(op, bytes);
            Log?.Invoke($"[TX {op} (0x{(ushort)op:X3})] {bytes.Length}B");
        };
        Actions = backend;

        PacketBridge = new NamedPipePacketBridge(offsets.PipeName);
        PacketBridge.LogMessage += msg => Log?.Invoke(msg);
        PacketBridge.PacketReceived += OnInboundPacket;
    }

    public List<SignatureScanResult> Attach(Process process)
    {
        Detach();
        AttachedProcess = process;
        Memory = new ExternalMemory(process);
        Log?.Invoke($"Attached to {process.ProcessName} (PID {process.Id}, Base 0x{Memory.MainModuleBase.ToInt64():X})");

        var results = PatternScanner.ScanAll(Memory, Memory.MainModuleBase, Memory.MainModuleSize, Offsets.Signatures);
        ResolvedSignatures.Clear();
        foreach (var r in results)
            ResolvedSignatures[r.Name] = r;

        int found = results.Count(r => r.Found);
        Log?.Invoke($"Signature scan complete: {found}/{results.Count} patterns resolved.");
        return results;
    }

    public void Detach()
    {
        Memory?.Dispose();
        Memory = null;
        AttachedProcess = null;
        ResolvedSignatures.Clear();
    }

    public bool TryGetSignature(string name, out SignatureScanResult result) =>
        ResolvedSignatures.TryGetValue(name, out result!) && result.Found;

    public bool EnableNoClip()
    {
        if (!IsAttached || Memory == null || !TryGetSignature("Ext_NoClip", out var sig))
            return false;

        IntPtr patchAddr = sig.ResolvedAddress + 1;
        var existing = Memory.ReadBytes(patchAddr, 4);
        if (existing.Length < 4) return false;

        existing[0] = 0x90;
        existing[1] = 0x90;
        existing[2] = 0xEB;
        bool ok = Memory.WriteBytes(patchAddr, existing, changeProtection: true);
        Log?.Invoke(ok ? $"NoClip patched at 0x{patchAddr.ToInt64():X}" : "NoClip patch failed.");
        return ok;
    }

    public PlayerState? ReadPlayerState()
    {
        if (!IsAttached || Memory == null) return null;

        // Prefer RoseOnlineBot's Ext_CharacterBase if resolved; fall back to Wine_PlayerBase.
        if (TryGetSignature("Ext_CharacterBase", out var charSig))
        {
            IntPtr playerPtr = Memory.Read<IntPtr>(charSig.ResolvedAddress);
            if (playerPtr == IntPtr.Zero) return null;

            short localId = Memory.Read<short>(playerPtr + Offsets.GetOffset("Ext_PlayerIdOffset", 0x1C));
            ushort dbId = 0;
            if (TryGetSignature("Ext_EngineBase", out var engSig))
            {
                IntPtr engPtr = Memory.Read<IntPtr>(engSig.ResolvedAddress);
                if (engPtr != IntPtr.Zero)
                    dbId = Memory.Read<ushort>(engPtr + localId * 2 + Offsets.GetOffset("Ext_DbIdTableOffset", 0x2000A));
            }

            short targetId = 0;
            if (TryGetSignature("Ext_CurrentTargetId", out var tgtSig))
            {
                IntPtr tgtPtr = Memory.Read<IntPtr>(tgtSig.ResolvedAddress);
                if (tgtPtr != IntPtr.Zero)
                    targetId = Memory.Read<short>(tgtPtr + 0x8);
            }

            return new PlayerState
            {
                ObjectPointer = playerPtr.ToInt64(),
                LocalId = (ushort)Math.Max((short)0, localId),
                DbId = dbId,
                Hp = Memory.Read<short>(playerPtr + Offsets.GetOffset("Ext_PlayerHpOffset", 0x3AE8)),
                MaxHp = Memory.Read<short>(playerPtr + Offsets.GetOffset("Ext_PlayerMaxHpOffset", 0x4620)),
                Mp = Memory.Read<short>(playerPtr + Offsets.GetOffset("Ext_PlayerMpOffset", 0x3AEC)),
                MaxMp = Memory.Read<short>(playerPtr + Offsets.GetOffset("Ext_PlayerMaxMpOffset", 0x4624)),
                Position = new Vector3(
                    Memory.Read<float>(playerPtr + 0x10),
                    Memory.Read<float>(playerPtr + 0x14),
                    Memory.Read<float>(playerPtr + 0x18)),
                Animation = (AnimationState)Memory.Read<byte>(playerPtr + Offsets.GetOffset("Ext_PlayerAnimationOffset", 0x58)),
                TargetId = targetId,
                Name = Memory.ReadAnsiString(playerPtr + Offsets.GetOffset("Wine_PlayerNameOffset", 0x9A8), 32)
            };
        }

        if (TryGetSignature("Wine_GameBase", out var gameSig))
        {
            IntPtr gamePtr = Memory.Read<IntPtr>(gameSig.ResolvedAddress);
            if (gamePtr == IntPtr.Zero) return null;

            IntPtr idListPtr = Memory.Read<IntPtr>(gamePtr + Offsets.GetOffset("Wine_ObjectIdListOffset", 0x22058));
            int firstId = Memory.Read<int>(idListPtr);
            IntPtr playerPtr = Memory.Read<IntPtr>(gamePtr + firstId * 8 + Offsets.GetOffset("Wine_ObjectTableOffset", 0x22088));
            if (playerPtr == IntPtr.Zero) return null;

            var state = new PlayerState
            {
                ObjectPointer = playerPtr.ToInt64(),
                Position = new Vector3(
                    Memory.Read<float>(playerPtr + 0x10),
                    Memory.Read<float>(playerPtr + 0x14),
                    Memory.Read<float>(playerPtr + 0x18)),
                Hp = Memory.Read<int>(playerPtr + Offsets.GetOffset("Wine_PlayerHpOffset", 0x3980)),
                MaxHp = Memory.Read<int>(playerPtr + Offsets.GetOffset("Wine_PlayerMaxHpOffset", 0x3B2C)),
                Mp = Memory.Read<int>(playerPtr + Offsets.GetOffset("Wine_PlayerMpOffset", 0x3984)),
                MaxMp = Memory.Read<int>(playerPtr + Offsets.GetOffset("Wine_PlayerMaxMpOffset", 0x3B38)),
                Name = Memory.ReadAnsiString(playerPtr + Offsets.GetOffset("Wine_PlayerNameOffset", 0x9A8), 32)
            };

            IntPtr idPtr = Memory.Read<IntPtr>(playerPtr + 0x20);
            if (idPtr != IntPtr.Zero)
                state.LocalId = Memory.Read<ushort>(idPtr);

            // Walk active buff linked list from WineBotRose
            IntPtr buffHead = Memory.Read<IntPtr>(playerPtr + Offsets.GetOffset("Wine_PlayerBuffListOffset", 0x640));
            IntPtr current = Memory.Read<IntPtr>(buffHead);
            int guard = 0;
            while (current != IntPtr.Zero && current != buffHead && guard++ < 64)
            {
                IntPtr details = Memory.Read<IntPtr>(current + 0x18);
                if (details != IntPtr.Zero)
                    state.ActiveBuffIds.Add(Memory.Read<ushort>(details + 0x18));
                current = Memory.Read<IntPtr>(current);
            }

            return state;
        }

        return null;
    }

    public List<EntityInfo> ReadNearbyEntities()
    {
        var entities = new List<EntityInfo>();
        if (!IsAttached || Memory == null) return entities;

        if (TryGetSignature("Ext_EngineBase", out var engSig))
        {
            IntPtr engPtr = Memory.Read<IntPtr>(engSig.ResolvedAddress);
            if (engPtr == IntPtr.Zero) return entities;

            IntPtr idListPtr = Memory.Read<IntPtr>(engPtr + Offsets.GetOffset("Ext_ObjectIdListOffset", 0x22050));
            int tableOff = Offsets.GetOffset("Ext_ObjectTableOffset", 0x22078);
            int dbOff = Offsets.GetOffset("Ext_DbIdTableOffset", 0x2000A);
            int hpOff = Offsets.GetOffset("Ext_NpcHpOffset", 0xE8);
            int maxHpOff = Offsets.GetOffset("Ext_NpcMaxHpOffset", 0xF0);
            int stbOff = Offsets.GetOffset("Ext_NpcStbIdOffset", 0x2C0);

            for (int i = 0; i < 512; i++)
            {
                short id = Memory.Read<short>(idListPtr + i * 4);
                IntPtr objPtr = Memory.Read<IntPtr>(engPtr + id * 8 + tableOff);
                if (objPtr == IntPtr.Zero) break;

                byte typeByte = Memory.Read<byte>(objPtr);
                float x = Memory.Read<float>(objPtr + 0x10);
                if (typeByte == 0 && x == 0) break;

                float y = Memory.Read<float>(objPtr + 0x14);
                float z = Memory.Read<float>(objPtr + 0x18);
                short stbId = Memory.Read<short>(objPtr + stbOff);
                ushort dbId = Memory.Read<ushort>(engPtr + id * 2 + dbOff);
                int hp = Memory.Read<int>(objPtr + hpOff);
                int maxHp = Memory.Read<int>(objPtr + maxHpOff);

                var kind = typeByte switch
                {
                    0x60 or 0x40 => EntityKind.Monster,
                    0x80 or 0xA0 => EntityKind.OtherPlayer,
                    0x50 => EntityKind.Npc,
                    _ => EntityKind.Unknown
                };

                entities.Add(new EntityInfo
                {
                    ObjectPointer = objPtr.ToInt64(),
                    LocalId = (ushort)Math.Max((short)0, id),
                    DbId = dbId,
                    StbId = stbId,
                    Kind = kind,
                    Name = kind == EntityKind.OtherPlayer
                        ? Memory.ReadAnsiString(objPtr + Offsets.GetOffset("Wine_PlayerNameOffset", 0x9A8), 32)
                        : Database.ResolveMonsterName(stbId),
                    Hp = hp,
                    MaxHp = maxHp,
                    Position = new Vector3(x, y, z)
                });
            }
        }

        return entities;
    }

    public List<InventoryItemInfo> ReadInventory()
    {
        var items = new List<InventoryItemInfo>();
        if (!IsAttached || Memory == null) return items;
        if (!TryGetSignature("Ext_CharacterBase", out var charSig) ||
            !TryGetSignature("Ext_InventoryUIBase", out var invUiSig))
            return items;

        IntPtr playerPtr = Memory.Read<IntPtr>(charSig.ResolvedAddress);
        if (playerPtr == IntPtr.Zero) return items;
        IntPtr inventoryPtr = playerPtr + Offsets.GetOffset("Ext_PlayerInventoryOffset", 0x3D58);

        IntPtr head = Memory.Read<IntPtr>(invUiSig.ResolvedAddress + 0x400);
        IntPtr node = Memory.Read<IntPtr>(head);
        IntPtr invInterface = IntPtr.Zero;
        int guard = 0;
        while (node != IntPtr.Zero && node != head && guard++ < 256)
        {
            IntPtr candidate = Memory.Read<IntPtr>(node + 0x10);
            if (Memory.Read<long>(candidate + 0x170) == 0x1C)
            {
                invInterface = candidate;
                break;
            }
            node = Memory.Read<IntPtr>(node);
        }

        if (invInterface == IntPtr.Zero) return items;

        IntPtr ptr2 = invInterface + 0x28;
        string[] tabNames = { "Equipment", "Consumables", "Materials" };
        ulong bucketMask = (ulong)Memory.Read<IntPtr>(inventoryPtr + 0x38).ToInt64();
        IntPtr bucketBase = Memory.Read<IntPtr>(inventoryPtr + 0x20);

        for (int tab = 0; tab < 3; tab++)
        {
            for (int slot = 0; slot < 30; slot++)
            {
                int slotOffset = ((0x1E * tab) + slot) * 0x168 + 0x2D78;
                IntPtr slotPtr = Memory.Read<IntPtr>(ptr2 + slotOffset + 0x108);
                if (slotPtr == IntPtr.Zero) continue;

                IntPtr itemMeta = Memory.Read<IntPtr>(slotPtr + 0xF8);
                if (itemMeta == IntPtr.Zero) continue;

                short index = Memory.Read<short>(itemMeta + 0x38);
                ulong dbId = (ulong)Memory.Read<IntPtr>(inventoryPtr + index * 8 + 0x48).ToInt64();
                ulong hash = ExternalMemory.ComputeFnv1a64(dbId);
                ulong bucketOffset = (hash & bucketMask) * 16;

                IntPtr bucketNode = Memory.Read<IntPtr>(bucketBase + (nint)bucketOffset);
                if (bucketNode == IntPtr.Zero) continue;

                IntPtr itemBase = bucketNode + 0x18;
                short amount = Memory.Read<short>(itemBase + 0x20);
                short itemId = Memory.Read<short>(itemBase + 0x0C);
                var category = tab == 1 ? ItemCategory.Usable : tab == 2 ? ItemCategory.Material : ItemCategory.Weapon;

                items.Add(new InventoryItemInfo
                {
                    Tab = tabNames[tab],
                    Slot = slot,
                    ItemDbId = dbId,
                    ItemId = itemId,
                    Category = category,
                    Amount = Math.Max((short)1, amount),
                    DisplayName = Database.ResolveItemName(category, itemId)
                });
            }
        }

        return items;
    }

    private void OnInboundPacket(PacketOpcode opcode, byte[] payload)
    {
        PacketLogged?.Invoke(opcode, payload);

        switch (opcode)
        {
            case PacketOpcode.DamageEvent when PacketParser.TryParseDamage(payload, out var dmg):
            {
                var player = ReadPlayerState();
                if (player == null) break;
                if (dmg.AttackerDbId == player.DbId)
                    AggroedMobDbIds[dmg.DefenderDbId] = DateTime.UtcNow;
                else if (dmg.DefenderDbId == player.DbId)
                    AggroedMobDbIds[dmg.AttackerDbId] = DateTime.UtcNow;
                break;
            }

            case PacketOpcode.DropFieldItem when PacketParser.TryParseDroppedItem(payload, out var drop):
            {
                drop.DisplayName = Database.ResolveItemName(drop.Category, (int)drop.ItemId);
                PacketDrops.Enqueue(drop);
                break;
            }

            case PacketOpcode.SkillCooldownNotify when payload.Length >= 2:
            {
                ushort skillId = BitConverter.ToUInt16(payload, 0);
                SkillCooldownTriggered?.Invoke(skillId);
                break;
            }

            case PacketOpcode.CastSelfSkill when payload.Length >= 4:
            {
                var player = ReadPlayerState();
                ushort charDbId = BitConverter.ToUInt16(payload, 0);
                if (player != null && charDbId == player.DbId)
                {
                    ushort skillId = BitConverter.ToUInt16(payload, 2);
                    SkillCooldownTriggered?.Invoke(skillId);
                }
                break;
            }

            case PacketOpcode.PersonalStoreList:
            {
                var entries = PacketParser.ParsePersonalStoreList(payload, LastShopX, LastShopY);
                foreach (var entry in entries)
                {
                    entry.ItemName = Database.ResolveItemName(ItemCategory.Material, entry.ItemId);
                    ShopPrices.Add(entry);
                }
                break;
            }
        }
    }

    public void Dispose()
    {
        PacketBridge.Dispose();
        Detach();
    }
}
