using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

internal sealed partial class WslGitBoardForm
{
    private static readonly Color Accent = DesignTokens.Colors.WslGitAccent;
    private static readonly Color White = DesignTokens.Colors.TextStrong;
    private static readonly Color Muted = Color.FromArgb(164, 179, 197);
    private static readonly Color Green = DesignTokens.Colors.CalendarAccent;
    private static readonly Color Amber = Color.FromArgb(255, 196, 121);
    private static readonly Color Card = DesignTokens.Colors.Surface;

    private int Line(Graphics g, Font f, int padding)
    {
        return (int)Math.Ceiling(g.MeasureString("Ag国", f, int.MaxValue, StringFormat.GenericTypographic).Height) + S(padding);
    }

    private void Label(Graphics g, Rectangle r, string value, Font font, Color color,
        StringAlignment align = StringAlignment.Near, bool path = false)
    {
        using (var format = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Center,
            Trimming = path ? StringTrimming.EllipsisPath : StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        using (var brush = new SolidBrush(color)) g.DrawString(value, font, brush, r, format);
    }

    private void PanelFill(Graphics g, Rectangle r, Color color, int radius = 8)
    {
        using (var shape = RoundedRectangle(r, S(radius)))
        using (var b = new SolidBrush(color)) g.FillPath(b, shape);
    }

    private Rectangle Button(Graphics g, Rectangle r, string label, Font font, Color tint)
    {
        PanelFill(g, r, DesignTokens.WithAlpha(tint, 26), 5);
        Label(g, r, label, font, tint, StringAlignment.Center);
        return r;
    }

    private void Dot(Graphics g, int x, int y, Color color)
    {
        int d = S(6);
        using (var b = new SolidBrush(color)) g.FillEllipse(b, x - d / 2, y - d / 2, d, d);
    }

    protected override void DrawWindowContent(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(DesignTokens.Colors.AppBackground);
        EdgeDockTabForm.DrawBoardAccentBorder(g, Size, Role, LayerScale);
        Font title = fonts.GetUi(S(16f), FontStyle.Bold);
        Font bold = fonts.GetUi(S(12f), FontStyle.Bold);
        Font body = fonts.GetUi(S(11f), FontStyle.Regular);
        Font mono = fonts.GetMono(S(12f), FontStyle.Bold);
        int pad = S(14), gap = S(10), w = Width - 2 * pad;
        int h = Math.Max(Line(g, title, 5), Line(g, body, 10));
        int row = Math.Max(Line(g, bold, 8), Line(g, mono, 8));
        int y = pad;
        Label(g, new Rectangle(pad, y, S(28), h), ">_", fonts.GetMono(S(18f), FontStyle.Bold), Accent);
        Label(g, new Rectangle(pad + S(29), y, S(150), h), "WSL & GIT", title, White);
        close = Button(g, new Rectangle(Width - pad - h, y, h, h), "×", title, Muted);
        refresh = Button(g, new Rectangle(close.Left - S(64), y, S(56), h), "刷新", bold, Accent);
        string time = snapshot.Updated == default(DateTime) ? "" : "更新于  " + snapshot.Updated.ToString("HH:mm:ss");
        Label(g, new Rectangle(pad + S(181), y, refresh.Left - pad - S(191), h), notice.Length > 0 ? notice : time, body, Muted, StringAlignment.Far);
        y += h + gap;
        var strip = new Rectangle(pad, y, w, row + S(8));
        PanelFill(g, strip, Color.FromArgb(30, 43, 57));
        bool ready = snapshot.EnvironmentNote.Length == 0;
        Dot(g, strip.Left + S(14), strip.Top + strip.Height / 2, ready ? Green : Amber);
        distroButton = Rectangle.Empty;
        string distro = snapshot.Distro.Length == 0 ? snapshot.EnvironmentNote : snapshot.Distro + "    " + snapshot.Architecture;
        Label(g, new Rectangle(pad + S(25), y, S(260), strip.Height), distro, bold, White);
        if (snapshot.Running.Length > 1)
        {
            distroButton = Button(g, new Rectangle(strip.Right - S(82), y + S(4), S(76), row), "切换环境", body, Accent);
            Label(g, new Rectangle(pad + S(290), y, w - S(385), strip.Height),
                string.Join("  ·  ", snapshot.Running.Where(x => x != snapshot.Distro)), body, Muted, StringAlignment.Far);
        }
        else if (ready)
            Label(g, new Rectangle(pad + S(290), y, w - S(302), strip.Height), "1 个发行版运行中", body, Green, StringAlignment.Far);
        y = strip.Bottom + gap;
        int footer = Line(g, body, 9);
        int bottom = Height - pad - footer - gap;
        var left = new Rectangle(pad, y, S(259), bottom - y);
        var right = new Rectangle(left.Right + gap, y, Width - pad - left.Right - gap, bottom - y);
        PanelFill(g, left, Card);
        PanelFill(g, right, Card);
        left.Inflate(-gap, -S(7));
        right.Inflate(-gap, -S(7));
        DrawPods(g, left, bold, body, row);
        DrawGit(g, right, bold, body, mono, row);
        configure = Button(g, new Rectangle(Width - pad - S(86), bottom + gap, S(86), footer), "配置仓库", bold, Accent);
        Label(g, new Rectangle(pad, bottom + gap, w - S(96), footer),
            "只读  ·  每 15 秒刷新  ·  上游差异按本地记录计算", body, Muted);
    }

    private Rectangle Pager(Graphics g, Rectangle header, Font font, int count, int capacity, ref int page)
    {
        int pages = Math.Max(1, (count + capacity - 1) / capacity);
        page %= pages;
        if (pages == 1) return Rectangle.Empty;
        return Button(g, new Rectangle(header.Right - S(66), header.Y, S(66), header.Height),
            (page + 1) + "/" + pages + "  ›", font, Accent);
    }

    private void DrawPods(Graphics g, Rectangle area, Font bold, Font body, int row)
    {
        var rows = new List<Tuple<string, string, Color, bool>>();
        int total = 0, active = 0;
        foreach (var pod in snapshot.Pods)
        {
            int up = pod.Apps.Count(a => a.State == "running");
            total += pod.Apps.Count;
            active += up;
            // Podman reports Degraded even if the user simply closed one GUI application.
            string status = pod.Status == "Degraded" ? (up > 0 ? "部分运行" : "应用已停") : pod.Status;
            rows.Add(Tuple.Create(pod.Name, status + "   " + up + "/" + pod.Apps.Count, Accent, true));
            foreach (var app in pod.Apps.OrderByDescending(a => a.State == "running").ThenBy(a => a.Name))
            {
                string state = app.State;
                Color tint = Muted;
                if (state == "running")
                {
                    state = "运行中";
                    string[] duration = app.Detail.Split(' ');
                    if (duration.Length >= 3 && duration[0] == "Up" && int.TryParse(duration[1], out int number))
                    {
                        string unit = duration[2].TrimEnd('s');
                        string suffix = unit == "hour" ? "小时" : unit == "minute" ? "分" : unit == "second" ? "秒" : unit == "day" ? "天" : "";
                        if (suffix.Length > 0) state += " " + number + suffix;
                    }
                    tint = Green;
                }
                else if (state == "exited" || state == "stopped") state = "已退出";
                else if (state == "paused") { state = "已暂停"; tint = Amber; }
                rows.Add(Tuple.Create(app.Name, state, tint, false));
            }
        }
        var header = new Rectangle(area.Left, area.Top, area.Width, row);
        int capacity = Math.Max(1, (area.Height - row - S(4)) / row);
        podNext = Pager(g, header, body, rows.Count, capacity, ref podPage);
        string note = snapshot.EnvironmentNote.Length > 0 ? snapshot.EnvironmentNote : snapshot.PodNote;
        Label(g, new Rectangle(area.X, area.Y, area.Width - S(69), row),
            note.Length > 0 ? "PODMAN" : "PODMAN    " + active + " / " + total + " 运行中", bold, White);
        if (note.Length > 0)
        {
            Label(g, area, snapshot.EnvironmentNote.Length == 0 ? note : "等待发行版提供容器状态", body, Muted, StringAlignment.Center);
            return;
        }
        int y = header.Bottom + S(4);
        int step = Math.Min(row + S(9), (area.Bottom - y) / Math.Max(1, Math.Min(capacity, rows.Count)));
        foreach (var entry in rows.Skip(podPage * capacity).Take(capacity))
        {
            bool group = entry.Item4;
            if (group) PanelFill(g, new Rectangle(area.Left, y, area.Width, step - S(2)), Color.FromArgb(40, 52, 65), 5);
            else Dot(g, area.X + S(17), y + step / 2, entry.Item3);
            int offset = group ? S(7) : S(28);
            int valueWidth = S(119);
            Label(g, new Rectangle(area.X + offset, y, area.Width - offset - valueWidth, step), entry.Item1, group ? bold : body, group ? Accent : White);
            Label(g, new Rectangle(area.Right - valueWidth, y, valueWidth - S(7), step), entry.Item2, body, group ? Muted : entry.Item3, StringAlignment.Far);
            y += step;
        }
    }

    private void DrawGit(Graphics g, Rectangle r, Font bold, Font body, Font mono, int row)
    {
        prevRepo = nextRepo = branchNext = Rectangle.Empty;
        int count = CurrentSettings.WslGitRepositories.Split('|').Length;
        int y = r.Y, n = CurrentSettings.WslGitRepositoryNumber;
        string path = WslGitCollector.SelectedPath(CurrentSettings);
        string name = path.TrimEnd('/').Split('/').Last();
        int nav = count > 1 ? S(104) : 0;
        Label(g, new Rectangle(r.X, y, S(38), row), "GIT", bold, Amber);
        Label(g, new Rectangle(r.X + S(38), y, r.Width - S(38) - nav, row), name, bold, White);
        if (count > 1)
        {
            prevRepo = Button(g, new Rectangle(r.Right - nav, y, S(25), row), "‹", bold, Accent);
            nextRepo = Button(g, new Rectangle(r.Right - S(25), y, S(25), row), "›", bold, Accent);
            Label(g, new Rectangle(prevRepo.Right, y, nextRepo.Left - prevRepo.Right, row), n + "/" + count, body, Muted, StringAlignment.Center);
        }
        y += row;
        Label(g, new Rectangle(r.X, y, r.Width, row), path, body, Muted, StringAlignment.Near, true);
        y += row + S(4);
        string note = snapshot.EnvironmentNote.Length > 0 ? snapshot.EnvironmentNote : snapshot.GitNote;
        if (note.Length > 0)
        {
            Label(g, new Rectangle(r.X, y, r.Width, r.Bottom - y),
                snapshot.EnvironmentNote.Length == 0 ? note : "连接后显示分支与工作区", body, Muted, StringAlignment.Center);
            return;
        }
        PanelFill(g, new Rectangle(r.X, y, r.Width, 2 * row + S(4)), Color.FromArgb(32, 49, 48), 6);
        Label(g, new Rectangle(r.X + S(7), y, r.Width - S(86), row), snapshot.Head, mono, Green);
        Label(g, new Rectangle(r.Right - S(77), y, S(70), row), snapshot.Commit, mono, White, StringAlignment.Far);
        y += row;
        string upstream = snapshot.Upstream.Length == 0 ? "未设置上游" : snapshot.Upstream;
        Label(g, new Rectangle(r.X + S(7), y, r.Width - S(121), row), upstream, body, Muted);
        Label(g, new Rectangle(r.Right - S(112), y, S(105), row), snapshot.Divergence.Replace("+", "↑ ").Replace("-", "↓ "), bold, White, StringAlignment.Far);
        y += row + S(9);
        int[] counts = { snapshot.Staged, snapshot.Modified, snapshot.Untracked, snapshot.Conflicts };
        string[] names = { "已暂存", "已修改", "未跟踪", "冲突" };
        for (int i = 0; i < counts.Length; i++)
        {
            var cell = new Rectangle(r.X + i * r.Width / 4, y, r.Width / 4 - S(3), row);
            Label(g, cell, names[i] + "  " + counts[i], body,
                counts[i] == 0 ? Muted : i == 3 ? DesignTokens.Colors.Danger : Amber, StringAlignment.Center);
        }
        y += row + S(7);
        using (var pen = new Pen(DesignTokens.Colors.Border)) g.DrawLine(pen, r.Left, y, r.Right, y);
        y += S(5);
        int branchHeight = Line(g, mono, 3);
        int capacity = Math.Max(1, (r.Bottom - y - row) / branchHeight);
        branchNext = Pager(g, new Rectangle(r.X, y, r.Width, row), body, snapshot.Branches.Length, capacity, ref branchPage);
        Label(g, new Rectangle(r.X, y, r.Width - S(70), row), "本地分支   " + snapshot.Branches.Length +
            (snapshot.Branches.Length == 100 ? "  ·  最近 100 条" : ""), bold, White);
        y += row;
        foreach (string branch in snapshot.Branches.Skip(branchPage * capacity).Take(capacity))
        {
            int split = branch.IndexOf(' ');
            if (split <= 0) continue;
            string branchName = branch.Substring(split + 1);
            bool current = branchName == snapshot.Head;
            Dot(g, r.X + S(5), y + branchHeight / 2, current ? Green : DesignTokens.Colors.Border);
            Label(g, new Rectangle(r.X + S(15), y, r.Width - S(98), branchHeight), branchName, mono, current ? Green : White);
            Label(g, new Rectangle(r.Right - S(80), y, S(80), branchHeight), branch.Substring(0, split), mono, Muted, StringAlignment.Far);
            y += branchHeight;
        }
    }

    private bool HasNavigation() { return !distroButton.IsEmpty || !branchNext.IsEmpty; }

    private void VerifyControls()
    {
        if (prevRepo.IsEmpty || prevRepo.IntersectsWith(nextRepo) ||
            close.IntersectsWith(refresh) || distroButton.IsEmpty || branchNext.IsEmpty)
            throw new InvalidOperationException("WSL board control bounds");
    }

    internal static void RunSelfTest()
    {
        RenderSamples(null);
        var settings = WidgetSettings.CreateDefaults();
        settings.WslGitRepositories = "~/src/one|~/src/two";
        using (var owner = new OperationForm(settings, null, null, null, null, null, null, null, null, null, null))
        using (var form = new WslGitBoardForm(owner, settings))
        {
            owner.SelectWslRepository = delegate(int n)
            {
                settings.WslGitRepositoryNumber = n;
                form.ApplySettings(settings, false, false);
                return true;
            };
            form.TestInteraction(settings);
            owner.Close();
        }
    }

    private void TestInteraction(WidgetSettings settings)
    {
        ApplySettings(settings, false, false);
        Expand();
        if (!Visible || !tab.Visible || nextRepo.IsEmpty) throw new InvalidOperationException("WSL board opening");
        for (int i = 0; i < 2; i++)
        {
            OnMouseUp(new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left,
                1, nextRepo.X + 1, nextRepo.Y + 1, 0));
            if (CurrentSettings.WslGitRepositoryNumber != 2 - i)
                throw new InvalidOperationException("WSL repo switch");
        }
        UpdateVisibility(true, true);
        UpdateVisibility(false, true);
        if (Visible || tab.Visible || maintenance.Enabled) throw new InvalidOperationException("WSL suspend");
        UpdateVisibility(false, false);
        if (!Visible || !maintenance.Enabled) throw new InvalidOperationException("WSL resume");
        settings.WslGitBoardLeftDockEnabled = false;
        ApplySettings(settings, false, false);
        if (Visible || tab.Visible || maintenance.Enabled) throw new InvalidOperationException("WSL hidden");
        Console.WriteLine("WSL & GIT: PASS scale, repository switch, suspend/resume and persistent hide");
    }

    internal static void RenderSamples(string directory)
    {
        if (directory != null) Directory.CreateDirectory(directory);
        var settings = WidgetSettings.CreateDefaults();
        settings.WslGitRepositories = "~/src/workspace|/mnt/e/projects/dashboard";
        using (var form = new WslGitBoardForm(null, settings))
        {
            foreach (int scale in new[] { 100, 200, 40, 125 })
            {
                form.SetLayerScale(scale / 100f);
                form.Size = new Size(form.S(648), form.S(400));
                form.snapshot = WslGitCollector.Sample();
                using (var bitmap = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bitmap))
                {
                    form.DrawWindowContent(g);
                    form.VerifyControls();
                    if (directory != null) bitmap.Save(Path.Combine(directory, "wsl-git-" + scale + ".png"), ImageFormat.Png);
                    form.snapshot = new WslGitSnapshot { EnvironmentNote = "没有运行中的用户发行版" };
                    form.DrawWindowContent(g);
                    if (form.HasNavigation()) throw new InvalidOperationException("WSL stale controls");
                    if (directory != null && scale == 100) bitmap.Save(Path.Combine(directory, "wsl-git-idle.png"), ImageFormat.Png);
                }
            }
        }
    }
}
