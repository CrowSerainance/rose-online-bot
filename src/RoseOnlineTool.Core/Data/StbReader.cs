using System.Data;
using System.Text;

namespace RoseOnlineTool.Core.Data;

public enum StbRecoveryKind
{
    Unknown,
    HpPotion,
    MpPotion,
    Food,
    Drink,
    Repair
}

public sealed record StbRecoveryItem(ushort ItemId, string Name, uint RestoreAmount, StbRecoveryKind Kind);

/// <summary>
/// Native Rose Online .STB binary table reader extrapolated and fixed from RoseOnlineBot's MetaDataReader.
/// Fixes the Drink classification bug (type 312 + stat 17) and removes hardcoded user paths.
/// </summary>
public static class StbReader
{
    public static DataTable ReadTable(string stbFilePath)
    {
        using var fs = File.OpenRead(stbFilePath);
        using var br = new BinaryReader(fs, Encoding.ASCII);

        _ = new string(br.ReadChars(4)); // File magic (e.g. "STB1")
        _ = br.ReadUInt32();             // Data offset
        uint rowCount = br.ReadUInt32();
        uint fieldCount = br.ReadUInt32();
        _ = br.ReadUInt32();             // Unknown / row height

        var colWidths = new ushort[fieldCount + 1];
        for (int i = 0; i < colWidths.Length; i++)
            colWidths[i] = br.ReadUInt16();

        var headers = new string[colWidths.Length];
        headers[0] = "#";
        for (int i = 1; i < headers.Length; i++)
        {
            ushort len = br.ReadUInt16();
            headers[i] = Encoding.ASCII.GetString(br.ReadBytes(len));
        }

        ushort structNameLen = br.ReadUInt16();
        _ = Encoding.ASCII.GetString(br.ReadBytes(structNameLen));

        var table = new DataTable();
        for (int i = 0; i < headers.Length; i++)
            table.Columns.Add(string.IsNullOrWhiteSpace(headers[i]) ? $"Col{i}" : $"{headers[i]}_{i}");

        int dataRows = (int)Math.Max(0, (long)rowCount - 1);
        for (int r = 0; r < dataRows; r++)
            table.Rows.Add(table.NewRow());

        for (int r = 0; r < dataRows; r++)
        {
            ushort commentLen = br.ReadUInt16();
            table.Rows[r][1] = Encoding.ASCII.GetString(br.ReadBytes(commentLen));
        }

        int dataFields = (int)Math.Max(0, (long)fieldCount - 1);
        for (int r = 0; r < dataRows; r++)
        {
            table.Rows[r][0] = r.ToString();
            for (int c = 0; c < dataFields; c++)
            {
                ushort strLen = br.ReadUInt16();
                table.Rows[r][c + 2] = Encoding.ASCII.GetString(br.ReadBytes(strLen));
            }
        }

        return table;
    }

    public static List<StbRecoveryItem> ReadUsableRecoveryItems(string listUseItemStbPath)
    {
        var result = new List<StbRecoveryItem>();
        if (!File.Exists(listUseItemStbPath))
            return result;

        var table = ReadTable(listUseItemStbPath);
        foreach (DataRow row in table.Rows)
        {
            if (table.Columns.Count <= 32) break;
            string name = row[2]?.ToString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name)) continue;

            if (!ushort.TryParse(row[0]?.ToString(), out ushort id)) continue;
            uint.TryParse(row[6]?.ToString(), out uint itemType);
            ushort.TryParse(row[31]?.ToString(), out ushort statAffected);
            uint.TryParse(row[32]?.ToString(), out uint restoreValue);

            if (itemType is not (311 or 312 or 315)) continue;

            var kind = (itemType, statAffected) switch
            {
                (311, 16) => StbRecoveryKind.HpPotion,
                (311, 17) => StbRecoveryKind.MpPotion,
                (312, 16) => StbRecoveryKind.Food,
                (312, 17) => StbRecoveryKind.Drink, // Fixed from RoseOnlineBot typo (was 311)
                (315, _)  => StbRecoveryKind.Repair,
                _ => StbRecoveryKind.Unknown
            };

            result.Add(new StbRecoveryItem(id, name, restoreValue, kind));
        }

        return result;
    }
}
