using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace RoseOnlineTool.Core.Vision;

public sealed record HudVisionSnapshot(
    bool HasTarget,
    float MonsterHpPercent,
    string MonsterName,
    float PlayerHpPercent,
    float PlayerMpPercent,
    bool PlayerBarDetected,
    DateTime CapturedAtUtc);

/// <summary>
/// Flags parsed from the lower-left system chat strip (OCR).
/// Used to abort bad Tab targets and stop looting other players' drops.
/// </summary>
public sealed record ChatVisionFlags(
    bool NotAnEnemy,
    bool ItemNotYours,
    bool KillConfirmed,
    int NotAnEnemyHits,
    int NotYoursHits,
    int DefeatHits,
    string RawText,
    DateTime CapturedAtUtc);

public sealed class HudRegionConfig
{
    // Normalized (0..1) client-area boxes for ROSE Online (Early Access) default HUD
    public RectangleF TargetFrame { get; set; } = new(0.35f, 0.005f, 0.30f, 0.11f);
    public RectangleF PlayerFrame { get; set; } = new(0.005f, 0.005f, 0.25f, 0.14f);
    // System chat / combat log (above action bar, left side)
    public RectangleF ChatFrame { get; set; } = new(0.010f, 0.560f, 0.420f, 0.220f);
}

/// <summary>
/// Patch-independent screen/window vision reader for ROSE Online (Early Access).
/// Captures the game window via PrintWindow, measures exact Monster HP% and Player HP/MP%
/// from HUD color bars, and reads the targeted monster's name via built-in Windows OCR.
/// </summary>
public sealed class ScreenVisionReader
{
    private const uint PwClientOnly = 0x00000001;
    private const uint PwRenderFullContent = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    private readonly OcrEngine? _ocrEngine;
    /// <summary>
    /// Remembers the widest target HP track seen so low-HP fills still report a stable %,
    /// even when the empty trough pixels are not dark enough to extend the track.
    /// </summary>
    private int _rememberedTargetTrackWidth;

    public HudRegionConfig Regions { get; set; } = new();

    public ScreenVisionReader()
    {
        try
        {
            _ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages()
                         ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
        }
        catch
        {
            _ocrEngine = null;
        }
    }

    /// <summary>Clears remembered bar width (call when leaving a fight / confirmed kill).</summary>
    public void ResetTargetBarMemory() => _rememberedTargetTrackWidth = 0;

    /// <summary>
    /// OCR the system chat strip for combat/loot feedback messages.
    /// </summary>
    public async Task<ChatVisionFlags> ReadChatFlagsAsync(IntPtr hWnd)
    {
        using var frame = CaptureClientBitmap(hWnd);
        if (frame == null || _ocrEngine == null)
            return new ChatVisionFlags(false, false, false, 0, 0, 0, string.Empty, DateTime.UtcNow);

        var chatRect = ToPixelRect(frame.Size, Regions.ChatFrame);
        // Prefer the newest lines (bottom of the chat box)
        int focusHeight = Math.Max(48, (int)(chatRect.Height * 0.55f));
        var focus = new Rectangle(
            chatRect.Left,
            chatRect.Bottom - focusHeight,
            chatRect.Width,
            focusHeight);

        string raw = await ReadTextFromRegionAsync(frame, focus).ConfigureAwait(false);
        string norm = NormalizeForMatch(raw);

        // "Invalid target" is the other ROSE system line for self/player/NPC selects (same loop class).
        int notEnemyHits = CountPhraseHits(norm, "not an enemy")
                           + CountPhraseHits(norm, "invalid target");
        int notYoursHits = CountPhraseHits(norm, "not belong to you")
                           + CountPhraseHits(norm, "does not belong");
        int defeatHits = CountPhraseHits(norm, "successfully defeated")
                         + CountPhraseHits(norm, "experience points");
        bool notEnemy = notEnemyHits > 0;
        bool notYours = notYoursHits > 0;
        bool killOk = defeatHits > 0;

        return new ChatVisionFlags(notEnemy, notYours, killOk, notEnemyHits, notYoursHits, defeatHits, raw, DateTime.UtcNow);
    }

    /// <summary>True only when a new not-enemy / invalid-target line appeared (stale chat ignored).</summary>
    public static bool IsFreshNotAnEnemy(ChatVisionFlags before, ChatVisionFlags after)
        => after.NotAnEnemyHits > before.NotAnEnemyHits;

    public static bool IsFreshNotYours(ChatVisionFlags before, ChatVisionFlags after)
        => after.NotYoursHits > before.NotYoursHits;

    public static bool IsFreshDefeat(ChatVisionFlags before, ChatVisionFlags after)
        => after.DefeatHits > before.DefeatHits;

    private static int CountPhraseHits(string norm, string phrase)
    {
        if (string.IsNullOrEmpty(norm) || string.IsNullOrEmpty(phrase)) return 0;
        int count = 0;
        int idx = 0;
        while ((idx = norm.IndexOf(phrase, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += phrase.Length;
        }
        return count;
    }

    private static string NormalizeForMatch(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.ToLowerInvariant();
        s = s.Replace("'", "").Replace("'", "").Replace("'", "");
        s = Regex.Replace(s, @"[^a-z0-9\s]", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        if (string.IsNullOrEmpty(haystack)) return false;
        foreach (var n in needles)
        {
            if (haystack.Contains(n, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public Bitmap? CaptureClientBitmap(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !GetClientRect(hWnd, out var rect))
            return null;
        if (rect.Width < 100 || rect.Height < 100)
            return null;

        var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        IntPtr hdc = g.GetHdc();
        try
        {
            bool ok = PrintWindow(hWnd, hdc, PwClientOnly | PwRenderFullContent);
            if (!ok)
                PrintWindow(hWnd, hdc, PwClientOnly);
        }
        finally
        {
            g.ReleaseHdc(hdc);
        }
        return bmp;
    }

    public async Task<HudVisionSnapshot> ReadHudAsync(IntPtr hWnd, bool readMonsterName = true)
    {
        using var frame = CaptureClientBitmap(hWnd);
        if (frame == null)
            return new HudVisionSnapshot(false, 0f, string.Empty, 100f, 100f, false, DateTime.UtcNow);

        // 1. Detect Target Monster HP Bar (top-center)
        var targetRect = ToPixelRect(frame.Size, Regions.TargetFrame);
        var targetBar = DetectHorizontalBar(frame, targetRect, isBlueBar: false, rememberedTrackWidth: _rememberedTargetTrackWidth);

        bool hasTarget = targetBar.Found;
        float monsterHp = targetBar.FillPercent;
        // Keep the widest track across brief HUD flickers so low-HP % stays meaningful.
        if (hasTarget && targetBar.BarWidth > _rememberedTargetTrackWidth)
            _rememberedTargetTrackWidth = targetBar.BarWidth;
        string monsterName = string.Empty;

        if (hasTarget && readMonsterName && _ocrEngine != null)
        {
            // Name sits immediately above the target HP bar; scale height with viewport so 1440p/4K never clips text
            int nameBand = Math.Max(34, (int)(frame.Height * 0.042f));
            int nameTop = Math.Max(0, targetBar.BarY - nameBand);
            int nameHeight = Math.Max(22, targetBar.BarY - nameTop + 2);
            int nameLeft = Math.Max(0, targetBar.BarLeft - 36);
            int nameWidth = Math.Min(frame.Width - nameLeft, Math.Max(160, targetBar.BarWidth + 72));

            var nameRect = new Rectangle(nameLeft, nameTop, nameWidth, Math.Min(nameHeight, frame.Height - nameTop));
            if (nameRect.Width > 20 && nameRect.Height > 10)
            {
                // Try contrast-enhanced text pass first (strips 3D terrain behind HUD), fall back to raw crop
                monsterName = await ReadTextFromRegionAsync(frame, nameRect, enhanceLightText: true).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(monsterName))
                    monsterName = await ReadTextFromRegionAsync(frame, nameRect, enhanceLightText: false).ConfigureAwait(false);
            }
        }

        // 2. Detect Player HP (red) & MP (blue) Bars (top-left)
        var playerRect = ToPixelRect(frame.Size, Regions.PlayerFrame);
        var playerHpBar = DetectHorizontalBar(frame, playerRect, isBlueBar: false);
        var playerMpBar = DetectHorizontalBar(frame, playerRect, isBlueBar: true);

        return new HudVisionSnapshot(
            HasTarget: hasTarget,
            MonsterHpPercent: monsterHp,
            MonsterName: monsterName,
            PlayerHpPercent: playerHpBar.Found ? playerHpBar.FillPercent : 100f,
            PlayerMpPercent: playerMpBar.Found ? playerMpBar.FillPercent : 100f,
            PlayerBarDetected: playerHpBar.Found || playerMpBar.Found,
            CapturedAtUtc: DateTime.UtcNow);
    }

    private readonly record struct BarDetection(bool Found, float FillPercent, int BarLeft, int BarWidth, int BarY);

    private static BarDetection DetectHorizontalBar(Bitmap bmp, Rectangle area, bool isBlueBar, int rememberedTrackWidth = 0)
    {
        int bestY = -1;
        int bestStart = 0;
        int bestFillEnd = 0;
        int bestFillCount = 0;
        int bestTrackEnd = 0;

        var data = bmp.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            int w = area.Width;
            int h = area.Height;
            var rowBuf = new byte[stride];

            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(data.Scan0 + y * stride, rowBuf, 0, stride);

                int runStart = -1;
                int runLen = 0;
                int rowBestStart = -1;
                int rowBestLen = 0;

                for (int x = 0; x < w; x++)
                {
                    int idx = x * 4;
                    byte b = rowBuf[idx];
                    byte g = rowBuf[idx + 1];
                    byte r = rowBuf[idx + 2];

                    bool isFill = isBlueBar
                        ? (b >= 120 && b > r * 1.45 && b > g * 1.15)
                        : (r >= 135 && r > g * 1.55 && r > b * 1.55);

                    if (isFill)
                    {
                        if (runStart < 0) runStart = x;
                        runLen++;
                        if (runLen > rowBestLen)
                        {
                            rowBestLen = runLen;
                            rowBestStart = runStart;
                        }
                    }
                    else
                    {
                        runStart = -1;
                        runLen = 0;
                    }
                }

                if (rowBestLen > bestFillCount)
                {
                    bestFillCount = rowBestLen;
                    bestStart = rowBestStart;
                    bestFillEnd = rowBestStart + rowBestLen;
                    bestY = y;

                    // Estimate full bar track to the right (dark empty HP/MP trough pixels)
                    int trackEnd = bestFillEnd;
                    for (int tx = bestFillEnd; tx < w; tx++)
                    {
                        int idx = tx * 4;
                        byte b = rowBuf[idx];
                        byte g = rowBuf[idx + 1];
                        byte r = rowBuf[idx + 2];
                        bool isDarkTrack = r < 72 && g < 72 && b < 78;
                        if (isDarkTrack) trackEnd = tx + 1;
                        else break;
                    }
                    bestTrackEnd = Math.Max(bestFillEnd, trackEnd);
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        // Low-HP bars can be a thin red sliver; 6px keeps near-death targets locked.
        // (Previously 18px caused false "no target" mid-fight → bot Tabbed to another mob.)
        if (bestFillCount < 6 || bestY < 0)
            return new BarDetection(false, 0f, 0, 0, 0);

        int measuredTrack = Math.Max(bestFillCount, bestTrackEnd - bestStart);
        // Prefer the widest track we've measured so a damaged bar doesn't report 100% forever
        int totalTrack = Math.Max(measuredTrack, rememberedTrackWidth);
        float fillPct = Math.Clamp((bestFillCount / (float)Math.Max(1, totalTrack)) * 100f, 0.5f, 100f);

        return new BarDetection(
            Found: true,
            FillPercent: fillPct,
            BarLeft: area.Left + bestStart,
            BarWidth: totalTrack,
            BarY: area.Top + bestY);
    }

    private async Task<string> ReadTextFromRegionAsync(Bitmap source, Rectangle cropRect, bool enhanceLightText = false)
    {
        if (_ocrEngine == null) return string.Empty;

        // Upscale 3x so small Rose Online HUD fonts OCR cleanly
        int dstW = (int)(cropRect.Width * 3.0f);
        int dstH = (int)(cropRect.Height * 3.0f);
        using var scaled = new Bitmap(dstW, dstH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(0, 0, dstW, dstH), cropRect, GraphicsUnit.Pixel);
        }

        if (enhanceLightText)
            BinarizeLightHudText(scaled);

        using var ms = new MemoryStream();
        scaled.Save(ms, ImageFormat.Png);
        ms.Position = 0;

        using var ras = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(ms.ToArray());
            await writer.StoreAsync();
        }

        var decoder = await BitmapDecoder.CreateAsync(ras);
        using var softBmp = await decoder.GetSoftwareBitmapAsync();
        var result = await _ocrEngine.RecognizeAsync(softBmp);
        return CleanOcrText(result.Text);
    }

    /// <summary>
    /// Isolates bright/colored HUD monster name glyphs against dark or busy 3D backgrounds
    /// into crisp black-on-white text for Windows OCR.
    /// </summary>
    private static void BinarizeLightHudText(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int bytes = Math.Abs(data.Stride) * bmp.Height;
            var buf = new byte[bytes];
            Marshal.Copy(data.Scan0, buf, 0, bytes);

            for (int i = 0; i < bytes; i += 4)
            {
                byte b = buf[i];
                byte g = buf[i + 1];
                byte r = buf[i + 2];
                int max = Math.Max(r, Math.Max(g, b));
                int lum = (r * 299 + g * 587 + b * 114) / 1000;

                // Bright white/yellow/orange/cyan/red HUD text -> black ink on white paper
                bool isText = lum >= 155 || max >= 190;
                byte v = isText ? (byte)0 : (byte)255;
                buf[i] = v;
                buf[i + 1] = v;
                buf[i + 2] = v;
                buf[i + 3] = 255;
            }

            Marshal.Copy(buf, 0, data.Scan0, bytes);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    public static string CleanOcrText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return Regex.Replace(raw.Trim(), @"\s+", " ");
    }

    /// <summary>
    /// Normalizes a MonsterList.json display name like "(4) Choropy (Basic)" or "(3) Mini-Choropy (Basic)"
    /// into its clean core name ("Choropy", "Mini-Choropy").
    /// </summary>
    public static string ExtractCoreMonsterName(string catalogName)
    {
        if (string.IsNullOrWhiteSpace(catalogName)) return string.Empty;
        // Strip leading "[id] " if present, leading "(level) ", and trailing " (Class)"
        string s = Regex.Replace(catalogName.Trim(), @"^\[\d+\]\s*", "");
        s = Regex.Replace(s, @"^\(\d+\)\s*", "");
        s = Regex.Replace(s, @"\s*\([^)]*\)\s*$", "");
        return s.Trim();
    }

    /// <summary>
    /// Normalizes an OCR-read HUD name or catalog core name into comparable word tokens:
    /// strips level prefixes ("Lv.4", "Lv 4", "[4]", leading/trailing numbers), replaces
    /// hyphens/punctuation with spaces so "Mini-Choropy" == "Mini Choropy".
    /// </summary>
    public static string NormalizeMonsterName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return string.Empty;
        string s = rawName.ToLowerInvariant();
        // Strip leading/trailing level markers like "lv. 4", "lvl 12", "[4]", "(4)"
        s = Regex.Replace(s, @"\b(lv|lvl|level)\.?\s*\d+\b", " ");
        s = Regex.Replace(s, @"[\[\(]\s*\d+\s*[\]\)]", " ");
        // Replace punctuation/hyphens with spaces (keeps word boundaries intact!)
        s = Regex.Replace(s, @"[^a-z0-9\s]", " ");
        // Strip standalone numbers (level badges next to name)
        s = Regex.Replace(s, @"\b\d+\b", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    public static bool MatchesTargetList(string detectedName, IReadOnlyCollection<string> targetCoreNames)
    {
        if (targetCoreNames.Count == 0) return true;
        if (string.IsNullOrWhiteSpace(detectedName)) return false;

        string cleanDetected = NormalizeMonsterName(detectedName);
        if (cleanDetected.Length < 2) return false;

        string[] detectedTokens = cleanDetected.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (detectedTokens.Length == 0) return false;

        foreach (var rawTarget in targetCoreNames)
        {
            string cleanTarget = NormalizeMonsterName(rawTarget);
            if (string.IsNullOrEmpty(cleanTarget)) continue;

            // Exact normalized match
            if (cleanDetected.Equals(cleanTarget, StringComparison.Ordinal))
                return true;

            string[] targetTokens = cleanTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            // Strict same-word-count fuzzy match so "Choropy" NEVER matches "Mother Choropy" or "Mini-Choropy",
            // while tolerating minor OCR typos ("Choropv" == "Choropy", "Mini Choropy" == "Mini-Choropy").
            if (detectedTokens.Length == targetTokens.Length)
            {
                bool allTokensMatch = true;
                for (int i = 0; i < targetTokens.Length; i++)
                {
                    string dt = detectedTokens[i];
                    string tt = targetTokens[i];
                    int maxDist = tt.Length <= 4 ? 1 : Math.Max(1, tt.Length / 4);
                    if (LevenshteinDistance(dt, tt) > maxDist)
                    {
                        allTokensMatch = false;
                        break;
                    }
                }
                if (allTokensMatch) return true;
            }
            else if (detectedTokens.Length == 1 && targetTokens.Length > 1)
            {
                // Handle OCR merging two words without a space ("minichoropy" == "mini choropy")
                string joinedTarget = string.Concat(targetTokens);
                int maxDist = Math.Max(1, joinedTarget.Length / 5);
                if (LevenshteinDistance(detectedTokens[0], joinedTarget) <= maxDist)
                    return true;
            }
            else if (targetTokens.Length == 1 && detectedTokens.Length > 1)
            {
                // Handle OCR splitting one word with a spurious space ("choro py" == "choropy"),
                // ONLY if the joined length is close to the target length (prevents "mother choropy" matching "choropy")
                string joinedDetected = string.Concat(detectedTokens);
                int maxDist = Math.Max(1, targetTokens[0].Length / 5);
                if (Math.Abs(joinedDetected.Length - targetTokens[0].Length) <= maxDist &&
                    LevenshteinDistance(joinedDetected, targetTokens[0]) <= maxDist)
                    return true;
            }
        }

        return false;
    }

    private static int LevenshteinDistance(string a, string b)
    {
        int[,] d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
            }
        }
        return d[a.Length, b.Length];
    }

    private static Rectangle ToPixelRect(Size size, RectangleF norm)
    {
        int x = Math.Clamp((int)(size.Width * norm.X), 0, size.Width - 1);
        int y = Math.Clamp((int)(size.Height * norm.Y), 0, size.Height - 1);
        int w = Math.Clamp((int)(size.Width * norm.Width), 1, size.Width - x);
        int h = Math.Clamp((int)(size.Height * norm.Height), 1, size.Height - y);
        return new Rectangle(x, y, w, h);
    }
}
