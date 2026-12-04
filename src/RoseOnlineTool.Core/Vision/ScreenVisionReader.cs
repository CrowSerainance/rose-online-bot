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

public sealed class HudRegionConfig
{
    // Normalized (0..1) client-area boxes for ROSE Online (Early Access) default HUD
    public RectangleF TargetFrame { get; set; } = new(0.35f, 0.005f, 0.30f, 0.11f);
    public RectangleF PlayerFrame { get; set; } = new(0.005f, 0.005f, 0.25f, 0.14f);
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
        var targetBar = DetectHorizontalBar(frame, targetRect, isBlueBar: false);

        bool hasTarget = targetBar.Found;
        float monsterHp = targetBar.FillPercent;
        string monsterName = string.Empty;

        if (hasTarget && readMonsterName && _ocrEngine != null)
        {
            // Name sits immediately above the target HP bar
            int nameTop = Math.Max(targetRect.Top, targetBar.BarY - 28);
            int nameHeight = Math.Max(16, targetBar.BarY - nameTop + 2);
            int nameLeft = Math.Max(targetRect.Left, targetBar.BarLeft - 24);
            int nameWidth = Math.Min(frame.Width - nameLeft, Math.Max(120, targetBar.BarWidth + 48));

            var nameRect = new Rectangle(nameLeft, nameTop, nameWidth, Math.Min(nameHeight, frame.Height - nameTop));
            if (nameRect.Width > 20 && nameRect.Height > 10)
                monsterName = await ReadTextFromRegionAsync(frame, nameRect).ConfigureAwait(false);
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

    private static BarDetection DetectHorizontalBar(Bitmap bmp, Rectangle area, bool isBlueBar)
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

        // Minimum 18px wide red/blue bar to reject random UI icons/sparkles
        if (bestFillCount < 18 || bestY < 0)
            return new BarDetection(false, 0f, 0, 0, 0);

        int totalTrack = Math.Max(bestFillCount, bestTrackEnd - bestStart);
        float fillPct = Math.Clamp((bestFillCount / (float)totalTrack) * 100f, 1f, 100f);

        return new BarDetection(
            Found: true,
            FillPercent: fillPct,
            BarLeft: area.Left + bestStart,
            BarWidth: totalTrack,
            BarY: area.Top + bestY);
    }

    private async Task<string> ReadTextFromRegionAsync(Bitmap source, Rectangle cropRect)
    {
        if (_ocrEngine == null) return string.Empty;

        // Upscale 2.5x + boost contrast so small Rose Online HUD fonts OCR cleanly
        int dstW = (int)(cropRect.Width * 2.5f);
        int dstH = (int)(cropRect.Height * 2.5f);
        using var scaled = new Bitmap(dstW, dstH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(0, 0, dstW, dstH), cropRect, GraphicsUnit.Pixel);
        }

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

    public static string CleanOcrText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return Regex.Replace(raw.Trim(), @"\s+", " ");
    }

    /// <summary>
    /// Normalizes a MonsterList.json display name like "(4) Choropy (Basic)" -> "choropy"
    /// and fuzzy-matches against OCR output.
    /// </summary>
    public static string ExtractCoreMonsterName(string catalogName)
    {
        if (string.IsNullOrWhiteSpace(catalogName)) return string.Empty;
        // Strip leading "(level) " and trailing " (Class)"
        string s = Regex.Replace(catalogName, @"^\(\d+\)\s*", "");
        s = Regex.Replace(s, @"\s*\([^)]*\)\s*$", "");
        return s.Trim();
    }

    public static bool MatchesTargetList(string detectedName, IReadOnlyCollection<string> targetCoreNames)
    {
        if (targetCoreNames.Count == 0) return true;
        if (string.IsNullOrWhiteSpace(detectedName)) return false;

        string cleanDetected = Regex.Replace(detectedName.ToLowerInvariant(), @"[^a-z0-9\s]", "").Trim();
        if (cleanDetected.Length < 2) return false;

        foreach (var rawTarget in targetCoreNames)
        {
            string cleanTarget = Regex.Replace(rawTarget.ToLowerInvariant(), @"[^a-z0-9\s]", "").Trim();
            if (string.IsNullOrEmpty(cleanTarget)) continue;

            if (cleanDetected.Contains(cleanTarget) || cleanTarget.Contains(cleanDetected))
                return true;

            if (LevenshteinDistance(cleanDetected, cleanTarget) <= Math.Max(1, cleanTarget.Length / 4))
                return true;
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
