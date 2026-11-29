using System;
using System.Drawing;
using System.Globalization;

internal sealed partial class MetricTileExpandForm
{
    private readonly UiFontCache antigravityFonts = new UiFontCache();

    protected override void Dispose(bool disposing)
    {
        if (disposing) this.antigravityFonts.Dispose();
        base.Dispose(disposing);
    }

    private void DrawAntigravityQuota(Graphics g, RectangleF content, Color accent, bool gemini)
    {
        AntigravityQuotaSnapshot snapshot = this.feed.AntigravityQuota ?? new AntigravityQuotaSnapshot();
        AntigravityQuotaPool pool = gemini ? snapshot.Gemini : snapshot.ClaudeGpt;
        Color dataColor = MetricTileForm.ResolveBurnInRingColor(accent, this.burnInVisualLevel, this.burnInPresentationRestored);
        Font titleFont = this.antigravityFonts.GetUi(S(14), FontStyle.Bold);
        Font valueFont = this.antigravityFonts.GetMono(S(23), FontStyle.Bold);
        Font detailFont = this.antigravityFonts.GetUi(S(11), FontStyle.Regular);
        string title = gemini ? "ANTIGRAVITY · GEMINI" : "ANTIGRAVITY · GPT / CLD";
        using (SolidBrush brush = new SolidBrush(dataColor))
            g.DrawString(title, titleFont, brush, content.Location);
        ProbeText(g, "title", title, titleFont, content.Location);

        // Heights come from real font metrics. Each column owns a quota window; absent reset data
        // never turns into a guessed five-hour countdown or a fabricated refill.
        float top = content.Y + titleFont.GetHeight(g) + S(3);
        float gap = S(22);
        float width = (content.Width - gap) / 2;
        DrawAntigravityWindow(g, new RectangleF(content.X, top, width, content.Bottom - top),
            pool.FiveHour, "5h · 内圈", dataColor, valueFont, detailFont);
        DrawAntigravityWindow(g, new RectangleF(content.X + width + gap, top, width, content.Bottom - top),
            pool.Weekly, "1w · 外圈", dataColor, valueFont, detailFont);

        string status = snapshot.Refreshing ? "刷新中" : snapshot.Connected ? "本地额度" :
            snapshot.ErrorCode == "NOT_RUNNING" ? "请启动 Antigravity" :
            snapshot.ErrorCode == "STALE" ? "数据已过期" : "额度暂不可用";
        DrawFooterBand(g, content, false, new FooterSegment[]
        {
            FooterSegment.Make(null, status, null).WithSwatch(dataColor),
            snapshot.CheckedAtUtc != DateTime.MinValue
                ? FooterSegment.Make("更新", snapshot.CheckedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), null) : null,
            FooterSegment.Make(null, null, "剩余额度")
        });
    }

    private void DrawAntigravityWindow(Graphics g, RectangleF rect, AntigravityQuotaWindow window,
        string label, Color accent, Font valueFont, Font detailFont)
    {
        bool neutral = ShouldDrawNeutralText(this.burnInVisualLevel);
        string value = window.RemainingPercent.HasValue
            ? window.RemainingPercent.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "--";
        using (SolidBrush color = new SolidBrush(accent))
        using (SolidBrush text = new SolidBrush(DesignTokens.Colors.TextStrong))
        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.TextMuted))
        {
            string block = "window:" + label;
            g.DrawString(label, detailFont, color, rect.X, rect.Y);
            ProbeText(g, block, label, detailFont, new PointF(rect.X, rect.Y));
            float labelWidth = g.MeasureString(label, detailFont).Width;
            if (neutral)
            {
                g.DrawString(value, valueFont, text, rect.X + labelWidth + S(8), rect.Y - S(3));
                ProbeText(g, block, value, valueFont, new PointF(rect.X + labelWidth + S(8), rect.Y - S(3)));
            }
            float barY = rect.Y + Math.Max(valueFont.GetHeight(g), detailFont.GetHeight(g)) + S(2);
            using (SolidBrush track = new SolidBrush(DesignTokens.White(24)))
                g.FillRectangle(track, rect.X, barY, rect.Width, S(3));
            if (window.RemainingPercent.HasValue)
                g.FillRectangle(color, rect.X, barY, (float)(rect.Width * window.RemainingPercent.Value / 100), S(3));
            if (neutral)
            {
                string reset = "重置时间未知";
                if (window.ResetUtc.HasValue)
                {
                    TimeSpan remaining = window.ResetUtc.Value - DateTime.UtcNow;
                    reset = remaining.TotalSeconds <= 0 ? "等待额度更新" : "重置 " +
                        window.ResetUtc.Value.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) +
                        " · " + (remaining.TotalHours >= 24 ? ((int)remaining.TotalDays).ToString(CultureInfo.InvariantCulture) + "天 " : "") +
                        remaining.Hours.ToString(CultureInfo.InvariantCulture) + "时" + remaining.Minutes.ToString(CultureInfo.InvariantCulture) + "分";
                }
                g.DrawString(reset, detailFont, muted, rect.X, barY + S(5));
                ProbeText(g, block, reset, detailFont, new PointF(rect.X, barY + S(5)));
            }
        }
    }
}
