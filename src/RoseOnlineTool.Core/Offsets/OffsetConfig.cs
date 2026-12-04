using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RoseOnlineTool.Core.Offsets;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SignatureKind
{
    FunctionStart,
    RipRelativeEnd,
    RipRelativeAnchor7,
    RipRelativeAnchor7Minus6,
    PatchLocation
}

public sealed class SignatureDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public SignatureKind Kind { get; set; } = SignatureKind.FunctionStart;
    public string Pattern { get; set; } = string.Empty;

    public CompiledPattern Compile()
    {
        var tokens = Pattern.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
        int anchorIndex = Array.FindIndex(tokens, t => t == "^");
        var bytes = new List<byte>(tokens.Length);
        var mask = new List<bool>(tokens.Length);

        foreach (var token in tokens)
        {
            if (token == "^") continue;
            if (token.StartsWith("?", StringComparison.Ordinal))
            {
                bytes.Add(0x00);
                mask.Add(false);
            }
            else
            {
                bytes.Add(byte.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                mask.Add(true);
            }
        }

        return new CompiledPattern(
            Name,
            Source,
            Kind,
            bytes.ToArray(),
            mask.ToArray(),
            anchorIndex >= 0 ? anchorIndex : 0);
    }
}

public readonly record struct CompiledPattern(
    string Name,
    string Source,
    SignatureKind Kind,
    byte[] Bytes,
    bool[] Mask,
    int AnchorOffset);

public sealed class OffsetConfig
{
    public string ProcessName { get; set; } = "trose";
    public string PipeName { get; set; } = "RoseOnlinePacketPipe";
    public List<SignatureDefinition> Signatures { get; set; } = new();
    public Dictionary<string, string> StructOffsets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int GetOffset(string key, int fallback)
    {
        if (!StructOffsets.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
            return fallback;

        raw = raw.Trim();
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.Parse(raw[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        return int.Parse(raw, CultureInfo.InvariantCulture);
    }

    public static OffsetConfig Load(string path)
    {
        if (!File.Exists(path))
            return new OffsetConfig();

        var json = File.ReadAllText(path);
        return ParseJson(json);
    }

    public static OffsetConfig LoadOrEmbedded(string path, System.Reflection.Assembly? resourceAssembly = null)
    {
        if (File.Exists(path))
            return Load(path);

        if (resourceAssembly != null)
        {
            var resName = resourceAssembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("offsets.json", StringComparison.OrdinalIgnoreCase));
            if (resName != null)
            {
                using var stream = resourceAssembly.GetManifestResourceStream(resName);
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    return ParseJson(reader.ReadToEnd());
                }
            }
        }

        return new OffsetConfig();
    }

    private static OffsetConfig ParseJson(string json) =>
        JsonSerializer.Deserialize<OffsetConfig>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? new OffsetConfig();
}
