using System.Globalization;
using SkiaSharp;

namespace SonarPing.Services;

public sealed record ChartImageSlice(
    string DisplayName,
    string ProbeTag,
    string Endpoint,
    string StatsText,
    uint StatusArgb,
    byte[] PlotPngBytes,
    int PlotWidth,
    int PlotHeight);

/// <summary>
/// Composes one or more captured ScottPlot chart PNGs into a single shareable
/// PNG or JPEG image with card headers and a local-time viewport banner.
/// </summary>
public static class ChartImageComposer
{
    private const int OuterPadding = 16;
    private const int BannerHeight = 24;
    private const int BannerGap = 10;
    private const int CardGap = 12;
    private const int CardHeaderHeight = 34;
    private const float CardCornerRadius = 8f;
    private const float HeaderPadX = 12f;

    public static byte[] Compose(
        IReadOnlyList<ChartImageSlice> slices,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        bool isDarkTheme,
        SKEncodedImageFormat format,
        int quality = 92)
    {
        if (slices.Count == 0)
        {
            throw new ArgumentException("At least one chart slice is required.", nameof(slices));
        }

        var palette = isDarkTheme ? Palette.Dark : Palette.Light;
        var cardWidth = slices.Max(s => s.PlotWidth);
        var totalWidth = cardWidth + (OuterPadding * 2);
        var totalCardsHeight = slices.Sum(s => CardHeaderHeight + s.PlotHeight) + (CardGap * (slices.Count - 1));
        var totalHeight = (OuterPadding * 2) + BannerHeight + BannerGap + totalCardsHeight;

        var info = new SKImageInfo(totalWidth, totalHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Clear(palette.CanvasBackground);

        using var uiSemiBold = SKTypeface.FromFamilyName(
            "Segoe UI",
            new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright))
            ?? SKTypeface.Default;
        using var uiNormal = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal) ?? SKTypeface.Default;
        using var monoNormal = SKTypeface.FromFamilyName("Cascadia Mono", SKFontStyle.Normal)
            ?? SKTypeface.FromFamilyName("Consolas", SKFontStyle.Normal)
            ?? SKTypeface.Default;

        using var bannerTitleFont = new SKFont(uiSemiBold, 13f) { Subpixel = true };
        using var bannerRangeFont = new SKFont(uiNormal, 11.5f) { Subpixel = true };
        using var hostFont = new SKFont(uiSemiBold, 13f) { Subpixel = true };
        using var monoFont = new SKFont(monoNormal, 11f) { Subpixel = true };

        using var textPrimary = new SKPaint { Color = palette.TextPrimary, IsAntialias = true };
        using var textSecondary = new SKPaint { Color = palette.TextSecondary, IsAntialias = true };
        using var textTertiary = new SKPaint { Color = palette.TextTertiary, IsAntialias = true };
        using var cardFill = new SKPaint { Color = palette.CardBackground, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var cardBorder = new SKPaint { Color = palette.Border, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
        using var dividerPaint = new SKPaint { Color = palette.Divider, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
        using var pillFill = new SKPaint { Color = palette.PillBackground, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };

        // Top banner: app name on the left, exact local date range + UTC offset on the right.
        var bannerCenterY = OuterPadding + (BannerHeight / 2f);
        DrawCenteredText(canvas, "SonarPing", OuterPadding, bannerCenterY, bannerTitleFont, textPrimary);

        var rangeText = FormatViewportRange(fromUtc, toUtc);
        var rangeWidth = bannerRangeFont.MeasureText(rangeText);
        DrawCenteredText(canvas, rangeText, totalWidth - OuterPadding - rangeWidth, bannerCenterY, bannerRangeFont, textSecondary);

        var y = (float)(OuterPadding + BannerHeight + BannerGap);
        foreach (var slice in slices)
        {
            var cardHeight = CardHeaderHeight + slice.PlotHeight;
            var cardRect = new SKRect(OuterPadding, y, OuterPadding + cardWidth, y + cardHeight);
            using var cardRoundRect = new SKRoundRect(cardRect, CardCornerRadius, CardCornerRadius);

            canvas.DrawRoundRect(cardRoundRect, cardFill);

            // Header strip
            var headerCenterY = y + (CardHeaderHeight / 2f);
            var statsWidth = string.IsNullOrWhiteSpace(slice.StatsText)
                ? 0f
                : monoFont.MeasureText(slice.StatsText);

            if (statsWidth > 0f)
            {
                DrawCenteredText(
                    canvas,
                    slice.StatsText,
                    cardRect.Right - HeaderPadX - statsWidth,
                    headerCenterY,
                    monoFont,
                    textSecondary);
            }

            var leftClipRight = statsWidth > 0f
                ? cardRect.Right - HeaderPadX - statsWidth - 14f
                : cardRect.Right - HeaderPadX;

            if (leftClipRight > cardRect.Left + HeaderPadX)
            {
                canvas.Save();
                canvas.ClipRect(new SKRect(cardRect.Left + HeaderPadX, y, leftClipRight, y + CardHeaderHeight));

                var x = cardRect.Left + HeaderPadX;
                dotPaint.Color = new SKColor(slice.StatusArgb);
                canvas.DrawCircle(x + 4f, headerCenterY, 4f, dotPaint);
                x += 16f;

                DrawCenteredText(canvas, slice.DisplayName, x, headerCenterY, hostFont, textPrimary);
                x += hostFont.MeasureText(slice.DisplayName) + 8f;

                if (!string.IsNullOrWhiteSpace(slice.ProbeTag))
                {
                    var tagWidth = monoFont.MeasureText(slice.ProbeTag);
                    var pillRect = new SKRect(x, headerCenterY - 9f, x + tagWidth + 12f, headerCenterY + 9f);
                    canvas.DrawRoundRect(pillRect, 4f, 4f, pillFill);
                    DrawCenteredText(canvas, slice.ProbeTag, x + 6f, headerCenterY, monoFont, textSecondary);
                    x = pillRect.Right + 8f;
                }

                if (!string.IsNullOrWhiteSpace(slice.Endpoint))
                {
                    DrawCenteredText(canvas, slice.Endpoint, x, headerCenterY, monoFont, textTertiary);
                }

                canvas.Restore();
            }

            // Plot image clipped to card's bottom rounded corners.
            using var plotBitmap = SKBitmap.Decode(slice.PlotPngBytes);
            if (plotBitmap is not null)
            {
                canvas.Save();
                canvas.ClipRoundRect(cardRoundRect, SKClipOperation.Intersect, antialias: true);
                var destRect = new SKRect(cardRect.Left, y + CardHeaderHeight, cardRect.Left + slice.PlotWidth, cardRect.Bottom);
                canvas.DrawBitmap(plotBitmap, destRect);
                canvas.Restore();
            }

            // Header/plot divider and crisp 1px outer card border.
            var dividerY = y + CardHeaderHeight + 0.5f;
            canvas.DrawLine(cardRect.Left + 1f, dividerY, cardRect.Right - 1f, dividerY, dividerPaint);

            using var borderRoundRect = new SKRoundRect(
                new SKRect(cardRect.Left + 0.5f, cardRect.Top + 0.5f, cardRect.Right - 0.5f, cardRect.Bottom - 0.5f),
                CardCornerRadius,
                CardCornerRadius);
            canvas.DrawRoundRect(borderRoundRect, cardBorder);

            y += cardHeight + CardGap;
        }

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(format, format == SKEncodedImageFormat.Png ? 100 : quality);
        return encoded.ToArray();
    }

    private static void DrawCenteredText(SKCanvas canvas, string text, float x, float centerY, SKFont font, SKPaint paint)
    {
        var metrics = font.Metrics;
        var baseline = centerY - ((metrics.Ascent + metrics.Descent) / 2f);
        canvas.DrawText(text, x, baseline, font, paint);
    }

    private static string FormatViewportRange(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var startLocal = fromUtc.ToLocalTime();
        var endLocal = toUtc.ToLocalTime();
        var offset = startLocal.Offset;
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var abs = offset.Duration();
        var tz = $"UTC{sign}{abs.Hours:D2}:{abs.Minutes:D2}";

        return startLocal.Date == endLocal.Date
            ? string.Create(CultureInfo.InvariantCulture, $"{startLocal:yyyy-MM-dd h:mm tt} – {endLocal:h:mm tt} ({tz})")
            : string.Create(CultureInfo.InvariantCulture, $"{startLocal:yyyy-MM-dd h:mm tt} – {endLocal:yyyy-MM-dd h:mm tt} ({tz})");
    }

    private sealed record Palette(
        SKColor CanvasBackground,
        SKColor CardBackground,
        SKColor Border,
        SKColor Divider,
        SKColor PillBackground,
        SKColor TextPrimary,
        SKColor TextSecondary,
        SKColor TextTertiary)
    {
        public static readonly Palette Dark = new(
            CanvasBackground: new SKColor(0x20, 0x20, 0x20),
            CardBackground: new SKColor(0x2C, 0x2C, 0x2C),
            Border: new SKColor(0x3F, 0x3F, 0x3F),
            Divider: new SKColor(0x3F, 0x3F, 0x3F),
            PillBackground: new SKColor(0x3A, 0x3A, 0x3A),
            TextPrimary: new SKColor(0xF3, 0xF3, 0xF3),
            TextSecondary: new SKColor(0xB3, 0xB3, 0xB3),
            TextTertiary: new SKColor(0x8C, 0x8C, 0x8C));

        public static readonly Palette Light = new(
            CanvasBackground: new SKColor(0xF3, 0xF3, 0xF3),
            CardBackground: new SKColor(0xFF, 0xFF, 0xFF),
            Border: new SKColor(0xE0, 0xE0, 0xE0),
            Divider: new SKColor(0xEA, 0xEA, 0xEA),
            PillBackground: new SKColor(0xF0, 0xF0, 0xF0),
            TextPrimary: new SKColor(0x1C, 0x1C, 0x1C),
            TextSecondary: new SKColor(0x5C, 0x5C, 0x5C),
            TextTertiary: new SKColor(0x75, 0x75, 0x75));
    }
}
