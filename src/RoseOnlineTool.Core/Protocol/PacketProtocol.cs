using System.IO.Pipes;
using RoseOnlineTool.Core.Models;

namespace RoseOnlineTool.Core.Protocol;

/// <summary>
/// Consolidated Rose Online packet opcodes extrapolated from RoseOnlineBot's Communication.cs & Player.cs.
/// </summary>
public enum PacketOpcode : ushort
{
    SvrError              = 0x0700,
    JoinZone              = 0x070B,
    SelectChar            = 0x0715,
    InventoryData         = 0x0716,
    QuestData1            = 0x071B,
    QuestData2            = 0x0723,
    QuestAction           = 0x0730,
    ZoneReady             = 0x0753,
    GsvAdjustPos          = 0x0770,
    GsvChangeNpc          = 0x0774,
    ToggleSitOrCart       = 0x0782,
    GsvChat               = 0x0783,
    GsvNpcChar            = 0x0791,
    SpawnMob              = 0x0792,
    SpawnChar             = 0x0793,
    RemoveObject          = 0x0794,
    GsvStop               = 0x0796,
    ObjectMoveTo          = 0x0797,
    AttackTarget          = 0x0798,
    DamageEvent           = 0x0799,
    MoveCommand           = 0x079A,
    SetExperience         = 0x079B,
    LevelUp               = 0x079E,
    UseItem               = 0x07A3,
    EquipItem             = 0x07A5,
    DropFieldItem         = 0x07A6,
    PickupFieldItem       = 0x07A7,
    CastSelfSkill         = 0x07B2,
    CastTargetSkill       = 0x07B3,
    SkillEffect           = 0x07B6,
    ClearStatus           = 0x07B7,
    SkillResult           = 0x07B9,
    PersonalStoreList     = 0x07C4,
    PersonalStoreResult   = 0x07C6,
    PersonalStoreMoneyInv = 0x07C7,
    RepairedFromNpc       = 0x07CD,
    SetItemLife           = 0x07CE,
    PartyMember           = 0x07D2,
    PartyLevelExp         = 0x07D4,
    ChangeObjIdx          = 0x07D5,
    HpUpdate              = 0x07EC,
    SkillCooldownNotify   = 0x0865
}

public static class PacketBuilder
{
    private const byte MagicLo = 0xD1;
    private const byte MagicHi = 0x58;

    private static byte[] BuildPacket(PacketOpcode opcode, ReadOnlySpan<byte> payload)
    {
        ushort totalLen = (ushort)(6 + payload.Length);
        var buf = new byte[totalLen];
        BitConverter.TryWriteBytes(buf.AsSpan(0, 2), totalLen);
        BitConverter.TryWriteBytes(buf.AsSpan(2, 2), (ushort)opcode);
        buf[4] = MagicLo;
        buf[5] = MagicHi;
        payload.CopyTo(buf.AsSpan(6));
        return buf;
    }

    public static byte[] BuildMove(float x, float y, short z)
    {
        Span<byte> payload = stackalloc byte[12];
        payload[0] = 0x00;
        payload[1] = 0x00;
        BitConverter.TryWriteBytes(payload[2..6], x);
        BitConverter.TryWriteBytes(payload[6..10], y);
        BitConverter.TryWriteBytes(payload[10..12], z);
        return BuildPacket(PacketOpcode.MoveCommand, payload);
    }

    public static byte[] BuildAttack(ushort targetDbId)
    {
        Span<byte> payload = stackalloc byte[2];
        BitConverter.TryWriteBytes(payload, targetDbId);
        return BuildPacket(PacketOpcode.AttackTarget, payload);
    }

    public static byte[] BuildCastTargetSkill(ushort targetDbId, short skillSlot)
    {
        Span<byte> payload = stackalloc byte[4];
        BitConverter.TryWriteBytes(payload[0..2], targetDbId);
        BitConverter.TryWriteBytes(payload[2..4], skillSlot);
        return BuildPacket(PacketOpcode.CastTargetSkill, payload);
    }

    public static byte[] BuildCastSelfSkill(short skillSlot)
    {
        Span<byte> payload = stackalloc byte[2];
        BitConverter.TryWriteBytes(payload, skillSlot);
        return BuildPacket(PacketOpcode.CastSelfSkill, payload);
    }

    public static byte[] BuildPickupItem(ushort objectId)
    {
        Span<byte> payload = stackalloc byte[3];
        payload[0] = 0x00;
        BitConverter.TryWriteBytes(payload[1..3], objectId);
        return BuildPacket(PacketOpcode.PickupFieldItem, payload);
    }

    public static byte[] BuildUseItem(ulong itemDbId)
    {
        Span<byte> payload = stackalloc byte[8];
        BitConverter.TryWriteBytes(payload, itemDbId);
        return BuildPacket(PacketOpcode.UseItem, payload);
    }

    public static byte[] BuildToggleSit() => BuildPacket(PacketOpcode.ToggleSitOrCart, new byte[] { 0x01 });

    public static byte[] BuildToggleCart() => BuildPacket(PacketOpcode.ToggleSitOrCart, new byte[] { 0x02 });

    public static byte[] BuildOpenPersonalShop(ushort playerDbId)
    {
        Span<byte> payload = stackalloc byte[2];
        BitConverter.TryWriteBytes(payload, playerDbId);
        return BuildPacket(PacketOpcode.PersonalStoreList, payload);
    }
}

public sealed record DamagePacketEvent(ushort AttackerDbId, ushort DefenderDbId, int Amount, float Flags);
public sealed record SkillUsedPacketEvent(ushort CharacterDbId, ushort SkillId);
public sealed record DurabilityPacketEvent(ulong ItemKey, ushort RemainingDurability);

public static class PacketParser
{
    public static bool TryParseDamage(ReadOnlySpan<byte> body, out DamagePacketEvent evt)
    {
        if (body.Length < 12)
        {
            evt = default!;
            return false;
        }
        evt = new DamagePacketEvent(
            BitConverter.ToUInt16(body[0..2]),
            BitConverter.ToUInt16(body[2..4]),
            BitConverter.ToInt32(body[4..8]),
            BitConverter.ToSingle(body[8..12]));
        return true;
    }

    public static bool TryParseDroppedItem(ReadOnlySpan<byte> body, out DroppedItemInfo item)
    {
        if (body.Length < 88)
        {
            item = default!;
            return false;
        }

        float posX = BitConverter.ToSingle(body[0..4]);
        float posY = BitConverter.ToSingle(body[4..8]);
        ushort itemType = BitConverter.ToUInt16(body[8..10]);
        uint itemNo = BitConverter.ToUInt32(body[10..14]);
        byte refineGrade = body[48];
        ushort quantity = BitConverter.ToUInt16(body[53..55]);
        uint money = BitConverter.ToUInt32(body[80..84]);
        ushort objectId = BitConverter.ToUInt16(body[84..86]);
        ushort ownerDbId = BitConverter.ToUInt16(body[86..88]);

        item = new DroppedItemInfo
        {
            ObjectId = objectId,
            OwnerDbId = ownerDbId,
            Category = Enum.IsDefined(typeof(ItemCategory), (short)itemType) ? (ItemCategory)(short)itemType : ItemCategory.Unknown,
            ItemId = itemNo,
            Quantity = Math.Max(1u, quantity),
            Money = money,
            RefineGrade = refineGrade,
            Position = new System.Numerics.Vector3(posX, posY, 0)
        };
        return true;
    }

    public static List<ShopPriceEntry> ParsePersonalStoreList(ReadOnlySpan<byte> body, float shopX, float shopY)
    {
        var entries = new List<ShopPriceEntry>();
        if (body.Length < 2) return entries;

        string mode = body[0] == 2 ? "Buying" : "Selling";
        int count = body[1];
        for (int i = 0; i < count; i++)
        {
            int offset = 2 + i * 85;
            if (offset + 81 > body.Length) break;

            uint itemId32 = BitConverter.ToUInt32(body.Slice(offset + 1, 4));
            ushort itemId = BitConverter.ToUInt16(body.Slice(offset + 3, 2));
            uint price = BitConverter.ToUInt32(body.Slice(offset + 77, 4));

            entries.Add(new ShopPriceEntry
            {
                Mode = mode,
                ItemId = itemId,
                ItemId32 = itemId32,
                Price = price,
                ShopX = shopX,
                ShopY = shopY
            });
        }
        return entries;
    }
}

/// <summary>
/// Modern async Named Pipe server replacing RoseOnlineBot's blocking thread-per-client Communication.cs.
/// Receives intercepted packet frames (6-byte header + payload) from an optional packet-hook DLL.
/// </summary>
public sealed class NamedPipePacketBridge : IDisposable
{
    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public event Action<PacketOpcode, byte[]>? PacketReceived;
    public event Action<string>? LogMessage;

    public bool IsRunning => _cts != null && !_cts.IsCancellationRequested;

    public NamedPipePacketBridge(string pipeName)
    {
        _pipeName = pipeName;
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
        LogMessage?.Invoke($"Packet bridge listening on pipe \\\\.\\pipe\\{_pipeName}");
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Message,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => ReadClientAsync(server, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Pipe listener error: {ex.Message}");
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ReadClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            var buffer = new byte[4096];
            bool hasHeader = false;
            ushort pendingCmd = 0;

            while (pipe.IsConnected && !ct.IsCancellationRequested)
            {
                int read = await pipe.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0) break;

                if (read == 6)
                {
                    pendingCmd = BitConverter.ToUInt16(buffer, 2);
                    hasHeader = true;
                }
                else if (hasHeader)
                {
                    hasHeader = false;
                    var payload = new byte[read];
                    Buffer.BlockCopy(buffer, 0, payload, 0, read);
                    PacketReceived?.Invoke((PacketOpcode)pendingCmd, payload);
                }
            }
        }
    }

    public void Dispose() => Stop();
}
