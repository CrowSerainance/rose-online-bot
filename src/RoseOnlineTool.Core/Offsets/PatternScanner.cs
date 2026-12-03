using RoseOnlineTool.Core.Memory;

namespace RoseOnlineTool.Core.Offsets;

public sealed record SignatureScanResult(
    string Name,
    string Source,
    SignatureKind Kind,
    bool Found,
    long RawRva,
    long ResolvedRva,
    IntPtr ResolvedAddress);

public static class PatternScanner
{
    // Stays below the 85,000-byte Large Object Heap (LOH) threshold.
    private const int ChunkSize = 84_000;

    public static List<SignatureScanResult> ScanAll(
        ExternalMemory memory,
        IntPtr moduleBase,
        int moduleSize,
        IEnumerable<SignatureDefinition> definitions)
    {
        var compiled = definitions.Select(d => d.Compile()).ToArray();
        if (compiled.Length == 0 || moduleSize <= 0)
            return new List<SignatureScanResult>();

        int maxPatternLen = compiled.Max(p => p.Bytes.Length);
        var foundFlags = new bool[compiled.Length];
        var rawRvas = new long[compiled.Length];
        int foundCount = 0;

        int step = Math.Max(1, ChunkSize - maxPatternLen);
        int chunkCount = (moduleSize + step - 1) / step;

        Parallel.For(0, chunkCount, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, (chunkIdx, loopState) =>
        {
            if (Volatile.Read(ref foundCount) >= compiled.Length)
            {
                loopState.Stop();
                return;
            }

            int chunkOffset = chunkIdx * step;
            int readSize = Math.Min(ChunkSize, moduleSize - chunkOffset);
            if (readSize <= 0) return;

            byte[] buffer = memory.ReadBytes(moduleBase + chunkOffset, readSize);
            if (buffer.Length == 0) return;

            for (int pIdx = 0; pIdx < compiled.Length; pIdx++)
            {
                if (Volatile.Read(ref foundFlags[pIdx])) continue;

                var pat = compiled[pIdx];
                int patLen = pat.Bytes.Length;
                if (patLen == 0 || patLen > buffer.Length) continue;

                int limit = buffer.Length - patLen;
                for (int i = 0; i <= limit; i++)
                {
                    if (MatchesAt(buffer, i, pat.Bytes, pat.Mask))
                    {
                        if (!Interlocked.Exchange(ref foundFlags[pIdx], true))
                        {
                            rawRvas[pIdx] = chunkOffset + i;
                            Interlocked.Increment(ref foundCount);
                        }
                        break;
                    }
                }
            }
        });

        var results = new List<SignatureScanResult>(compiled.Length);
        for (int i = 0; i < compiled.Length; i++)
        {
            var pat = compiled[i];
            if (!foundFlags[i])
            {
                results.Add(new SignatureScanResult(pat.Name, pat.Source, pat.Kind, false, 0, 0, IntPtr.Zero));
                continue;
            }

            long rawRva = rawRvas[i];
            long resolvedRva = ResolveRva(memory, moduleBase, rawRva, pat);
            results.Add(new SignatureScanResult(
                pat.Name,
                pat.Source,
                pat.Kind,
                true,
                rawRva,
                resolvedRva,
                moduleBase + (nint)resolvedRva));
        }

        return results;
    }

    private static bool MatchesAt(byte[] buffer, int offset, byte[] pattern, bool[] mask)
    {
        for (int i = 0; i < pattern.Length; i++)
        {
            if (mask[i] && buffer[offset + i] != pattern[i])
                return false;
        }
        return true;
    }

    private static long ResolveRva(ExternalMemory memory, IntPtr moduleBase, long rawRva, CompiledPattern pat)
    {
        switch (pat.Kind)
        {
            case SignatureKind.FunctionStart:
            case SignatureKind.PatchLocation:
                return rawRva;

            case SignatureKind.RipRelativeEnd:
            {
                // Last 4 bytes of pattern are signed 32-bit RIP displacement relative to end of pattern.
                long nextRipRva = rawRva + pat.Bytes.Length;
                int disp = memory.Read<int>(moduleBase + (nint)(nextRipRva - 4));
                return nextRipRva + disp;
            }

            case SignatureKind.RipRelativeAnchor7:
            {
                // 7-byte RIP-relative instruction starting at rawRva + AnchorOffset.
                long instrRva = rawRva + pat.AnchorOffset;
                int disp = memory.Read<int>(moduleBase + (nint)(instrRva + 3));
                return instrRva + 7 + disp;
            }

            case SignatureKind.RipRelativeAnchor7Minus6:
            {
                // EngineBase pattern in RoseOnlineBot: instruction begins 6 bytes before match.
                long instrRva = rawRva + pat.AnchorOffset - 6;
                int disp = memory.Read<int>(moduleBase + (nint)(instrRva + 3));
                return instrRva + 7 + disp;
            }

            default:
                return rawRva;
        }
    }
}
