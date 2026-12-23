using System.Drawing.Drawing2D;
using ScheduleBuilder.Core;

namespace ScheduleBuilder;

/// <summary>ガントチャート(自前描画)。左の工程名・担当と、上の日付は固定。バーはドラッグで移動・伸縮できる。</summary>
internal sealed class GanttView : Control
{
    private const int NameW = 200, RoleW = 100, LeftW = NameW + RoleW, MonthH = 24, DayH = 36, HeadH = MonthH + DayH, RowH = 36, GroupH = 26;
    private static readonly string[] Week = { "日", "月", "火", "水", "木", "金", "土" };

    private readonly HScrollBar _h = new() { Dock = DockStyle.Bottom };
    private readonly VScrollBar _v = new() { Dock = DockStyle.Right };
    private readonly ToolTip _tip = new();

    private ProjectData _data = new();
    private IReadOnlyList<Entry> _entries = Array.Empty<Entry>();
    private Dictionary<string, string> _warnings = new();
    private DateTime _start = DateTime.Today;
    private int _days;
    private bool _scrolledToToday;
    private string _tipText = "";

    private TaskItem? _drag;
    private string _mode = "";
    private int _dragX, _delta;

    public int DayWidth { get; private set; } = 38;
    private string _zoom = "day";

    /// <summary>ドラッグで日付が変わった(工程, 開始, 終了)。</summary>
    public event Action<TaskItem, DateTime, DateTime>? BarMoved;
    public event Action<Group>? GroupToggled;

    public GanttView()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Controls.Add(_v);
        Controls.Add(_h);
        _h.ValueChanged += (_, _) => Invalidate();
        _v.ValueChanged += (_, _) => Invalidate();
        _h.SmallChange = 38;
        _v.SmallChange = RowH;
    }

    public void SetZoom(string zoom)
    {
        _zoom = zoom;
        DayWidth = zoom switch { "week" => 14, "month" => 5, _ => 38 };
        UpdateScroll();
        Invalidate();
    }

    public void ResetScroll() => _scrolledToToday = false;

    public void SetData(ProjectData data, IReadOnlyList<Entry> entries, Dictionary<string, string> warnings)
    {
        _data = data;
        _entries = entries;
        _warnings = warnings;
        _drag = null;
        if (data.Tasks.Count == 0) { _days = 0; }
        else
        {
            var min = data.Tasks.Min(t => Schedule.Parse(t.Start) ?? DateTime.Today);
            var max = data.Tasks.Max(t => Schedule.Parse(t.End) ?? DateTime.Today);
            _start = Schedule.Parse(data.StartDate) is { } ps && ps < min ? ps : min;
            _days = Math.Clamp((max.AddDays(7) - _start).Days + 1, 1, ExcelIo.MaxDays);
        }
        UpdateScroll();
        var today = (DateTime.Today - _start).Days;
        if (!_scrolledToToday && _days > 0 && Width > LeftW)
        {
            _scrolledToToday = true;
            if (today >= 0 && today < _days) Scroll(_h, Math.Max(0, (today - 2) * DayWidth));
        }
        Invalidate();
    }

    private int ContentHeight => _entries.Sum(e => e.IsGroup ? GroupH : RowH);

    private void UpdateScroll()
    {
        Set(_h, _days * DayWidth, Math.Max(1, ClientSize.Width - LeftW - _v.Width));
        Set(_v, ContentHeight, Math.Max(1, ClientSize.Height - HeadH - _h.Height));
    }

    private static void Set(ScrollBar bar, int content, int view)
    {
        bar.Enabled = content > view;
        bar.Maximum = Math.Max(0, content - 1);
        bar.LargeChange = view;
        Scroll(bar, bar.Enabled ? bar.Value : 0);
    }

    private static void Scroll(ScrollBar bar, int value) =>
        bar.Value = Math.Clamp(value, 0, Math.Max(0, bar.Maximum - bar.LargeChange + 1));

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); UpdateScroll(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var bar = (ModifierKeys & Keys.Shift) != 0 || !_v.Enabled ? (ScrollBar)_h : _v;
        if (bar.Enabled) Scroll(bar, bar.Value - e.Delta / 120 * RowH * 2);
    }

    private IEnumerable<(Entry Entry, Rectangle Row)> Rows()
    {
        var y = HeadH - _v.Value;
        foreach (var e in _entries)
        {
            var h = e.IsGroup ? GroupH : RowH;
            if (y + h > HeadH && y < Height) yield return (e, new Rectangle(0, y, Width, h));
            y += h;
        }
    }

    private Rectangle? Bar(TaskItem t, Rectangle row, int deltaStart = 0, int deltaEnd = 0)
    {
        if (Schedule.Parse(t.Start) is not { } s || Schedule.Parse(t.End) is not { } e) return null;
        var a = (s - _start).Days + deltaStart;
        var b = (e - _start).Days + deltaEnd;
        var x = LeftW + a * DayWidth - _h.Value + (DayWidth > 8 ? 2 : 0);
        var w = Math.Max((b - a + 1) * DayWidth - (DayWidth > 8 ? 4 : 0), 6);
        return new Rectangle(x, row.Y + 7, w, RowH - 14);
    }

    private (int Start, int End) Delta(TaskItem t)
    {
        if (!ReferenceEquals(t, _drag)) return (0, 0);
        var len = ((Schedule.Parse(t.End) ?? default) - (Schedule.Parse(t.Start) ?? default)).Days;
        return _mode switch
        {
            "left" => (Math.Min(_delta, len), 0),
            "right" => (0, Math.Max(_delta, -len)),
            _ => (_delta, _delta),
        };
    }

    // ---- 描画 ----
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var dark = Theme.Dark;
        var satBg = dark ? Color.FromArgb(0x16, 0x24, 0x3D) : Color.FromArgb(0xEF, 0xF6, 0xFF);
        var sunBg = dark ? Color.FromArgb(0x3A, 0x16, 0x20) : Color.FromArgb(0xFF, 0xF1, 0xF2);
        var satFg = dark ? Color.FromArgb(0x60, 0xA5, 0xFA) : Color.FromArgb(0x25, 0x63, 0xEB);
        var sunFg = dark ? Color.FromArgb(0xF8, 0x71, 0x71) : Color.FromArgb(0xE1, 0x1D, 0x48);
        var monthBg = dark ? Color.FromArgb(0x29, 0x35, 0x4A) : Color.FromArgb(0xE2, 0xE8, 0xF0);
        var todayColor = dark ? Color.FromArgb(0xFB, 0x71, 0x85) : Color.FromArgb(0xF4, 0x3F, 0x5E);
        var mileColor = Color.FromArgb(0xF5, 0x9E, 0x0B);

        g.Clear(Theme.Card);
        if (_days == 0 || _data.Tasks.Count == 0)
        {
            TextRenderer.DrawText(g, "工程を追加すると、ここにガントチャートが表示されます。", Font, ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        using var line = new Pen(Theme.Line);
        using var bold = new Font(Font, FontStyle.Bold);
        using var small = new Font(Font.FontFamily, 8f);
        var hol = Schedule.HolidaySet(_data);
        var miles = _data.Milestones.Select(m => m.Date).ToHashSet();
        var today = (DateTime.Today - _start).Days;
        var first = Math.Max(0, _h.Value / DayWidth);
        var last = Math.Min(_days - 1, (_h.Value + Width - LeftW) / DayWidth + 1);
        int X(int i) => LeftW + i * DayWidth - _h.Value;
        const TextFormatFlags Mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;

        // ---- 本体(日付の列と、バー) ----
        g.SetClip(new Rectangle(LeftW, HeadH, Width - LeftW, Height - HeadH));
        for (var i = first; i <= last; i++)
        {
            var d = _start.AddDays(i);
            var isSun = d.DayOfWeek == DayOfWeek.Sunday || hol.Contains(Schedule.Format(d));
            if (isSun || d.DayOfWeek == DayOfWeek.Saturday)
            {
                using var b = new SolidBrush(isSun ? sunBg : satBg);
                g.FillRectangle(b, X(i), HeadH, DayWidth, Height - HeadH);
            }
        }
        var target = Schedule.Parse(_data.TargetDate);
        foreach (var (entry, row) in Rows())
        {
            if (entry.IsGroup)
            {
                using var b = new SolidBrush(Theme.Page);
                g.FillRectangle(b, LeftW, row.Y, Width - LeftW, row.Height);
            }
            g.DrawLine(line, LeftW, row.Bottom - 1, Width, row.Bottom - 1);
        }
        for (var i = first; i <= last; i++)
        {
            if (miles.Contains(Schedule.Format(_start.AddDays(i))))
            {
                using var b = new SolidBrush(mileColor);
                g.FillRectangle(b, X(i), HeadH, 2, Height - HeadH);
            }
        }
        foreach (var (entry, row) in Rows())
        {
            if (entry.Task is not { } t) continue;
            var (ds, de) = Delta(t);
            if (Bar(t, row, ds, de) is not { } bar) continue;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(bar, 4))
            {
                using var b = new SolidBrush(Popup.ParseColor(t.Color));
                g.FillPath(b, path);
                if (t.Progress > 0)
                {
                    var state = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    using var fill = new SolidBrush(Color.FromArgb(90, Color.White));
                    g.FillRectangle(fill, bar.X, bar.Y, bar.Width * t.Progress / 100, bar.Height);
                    g.Restore(state);
                }
                if (target is { } dl && Schedule.Parse(t.End) is { } end && end > dl)
                {
                    using var over = new Pen(Theme.Col(Theme.R.Danger), 2);
                    g.DrawPath(over, path);
                }
            }
            g.SmoothingMode = SmoothingMode.Default;
            if (bar.Width >= 20)
                TextRenderer.DrawText(g, $"{t.Days}d", bold, bar, Color.White, Mid | TextFormatFlags.PreserveGraphicsClipping);
        }
        if (today >= 0 && today < _days)
        {
            using var b = new SolidBrush(todayColor);
            g.FillRectangle(b, X(today), HeadH, 2, Height - HeadH);
        }

        // ---- 日付の見出し ----
        g.ResetClip();
        g.SetClip(new Rectangle(LeftW, 0, Width - LeftW, HeadH));
        g.Clear(Theme.Card);
        for (var i = first; i <= last; i++)
        {
            var d = _start.AddDays(i);
            var isSun = d.DayOfWeek == DayOfWeek.Sunday || hol.Contains(Schedule.Format(d));
            var fg = isSun ? sunFg : d.DayOfWeek == DayOfWeek.Saturday ? satFg : Theme.Ink;
            var cell = new Rectangle(X(i), MonthH, DayWidth, DayH);
            if (isSun || d.DayOfWeek == DayOfWeek.Saturday)
            {
                using var b = new SolidBrush(isSun ? sunBg : satBg);
                g.FillRectangle(b, cell);
            }
            if (_zoom == "day")
            {
                TextRenderer.DrawText(g, d.Day.ToString(), bold, new Rectangle(cell.X, cell.Y + 2, DayWidth, DayH / 2), fg, Mid | TextFormatFlags.PreserveGraphicsClipping);
                TextRenderer.DrawText(g, Week[(int)d.DayOfWeek], small, new Rectangle(cell.X, cell.Y + DayH / 2, DayWidth, DayH / 2), fg, Mid | TextFormatFlags.PreserveGraphicsClipping);
                g.DrawLine(line, cell.Right - 1, cell.Y, cell.Right - 1, cell.Bottom);
            }
            else if (_zoom == "week" && d.DayOfWeek == DayOfWeek.Monday)
            {
                TextRenderer.DrawText(g, d.Day.ToString(), small, new Rectangle(cell.X - 7, cell.Y, DayWidth + 14, DayH), Theme.Ink, Mid | TextFormatFlags.PreserveGraphicsClipping);
            }
            if (miles.Contains(Schedule.Format(d)))
            {
                using var b = new SolidBrush(mileColor);
                g.FillRectangle(b, cell.X, cell.Y, DayWidth, 3);
            }
            if (i == today)
            {
                using var pen = new Pen(todayColor);
                g.DrawRectangle(pen, cell.X, cell.Y, DayWidth - 1, DayH - 1);
            }
        }
        for (var i = 0; i < _days;)
        {
            var d = _start.AddDays(i);
            var n = Math.Min(_days - i, DateTime.DaysInMonth(d.Year, d.Month) - d.Day + 1);
            var cell = new Rectangle(X(i), 0, n * DayWidth, MonthH);
            if (cell.Right > LeftW && cell.X < Width)
            {
                using var b = new SolidBrush(monthBg);
                g.FillRectangle(b, cell);
                g.DrawLine(line, cell.Right - 1, 0, cell.Right - 1, MonthH);
                var label = Rectangle.Intersect(cell, new Rectangle(LeftW, 0, Width - LeftW, MonthH));
                if (label.Width >= 70) TextRenderer.DrawText(g, $"{d.Year}年 {d.Month}月", bold, label, Theme.Ink, Mid | TextFormatFlags.PreserveGraphicsClipping);
            }
            i += n;
        }

        // ---- 左の固定欄 ----
        g.ResetClip();
        using (var b = new SolidBrush(Theme.Page)) g.FillRectangle(b, 0, 0, LeftW, Height);
        const TextFormatFlags Left = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
        g.SetClip(new Rectangle(0, HeadH, LeftW, Height - HeadH));
        foreach (var (entry, row) in Rows())
        {
            if (entry.Group is { } grp)
                TextRenderer.DrawText(g, $"{(grp.Collapsed ? "▶" : "▼")} {grp.Name}", bold, new Rectangle(8, row.Y, LeftW - 8, row.Height), Theme.Ink, Left);
            else
            {
                var t = entry.Task!;
                var a = _data.Assignees.FirstOrDefault(x => x.Id == t.AssigneeId);
                var warn = t.AssigneeId is { } id && _warnings.ContainsKey(id) ? " ⚠" : "";
                TextRenderer.DrawText(g, t.Name, Font, new Rectangle(12, row.Y, NameW - 16, row.Height), Theme.Ink, Left);
                TextRenderer.DrawText(g, (a?.Label ?? "") + warn, small, new Rectangle(NameW + 4, row.Y, RoleW - 8, row.Height), Theme.Ink, Left | TextFormatFlags.HorizontalCenter);
                g.DrawLine(line, NameW, row.Y, NameW, row.Bottom);
            }
            g.DrawLine(line, 0, row.Bottom - 1, LeftW, row.Bottom - 1);
        }
        g.ResetClip();
        TextRenderer.DrawText(g, "工程名", bold, new Rectangle(12, 0, NameW - 12, HeadH), Theme.Ink, Left);
        TextRenderer.DrawText(g, "担当", bold, new Rectangle(NameW, 0, RoleW, HeadH), Theme.Ink, Left | TextFormatFlags.HorizontalCenter);
        g.DrawLine(line, 0, HeadH - 1, Width, HeadH - 1);
        g.DrawLine(line, LeftW, 0, LeftW, Height);
        using (var b = new SolidBrush(Theme.Page)) g.FillRectangle(b, _v.Left, _h.Top, _v.Width, _h.Height);
    }

    private static GraphicsPath Round(Rectangle r, int radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---- マウス ----
    private (TaskItem? Task, string Mode) HitBar(Point p)
    {
        if (p.X < LeftW || p.Y < HeadH) return (null, "");
        foreach (var (entry, row) in Rows())
        {
            if (entry.Task is not { } t || !row.Contains(p) || Bar(t, row) is not { } bar || !bar.Contains(p)) continue;
            var grip = Math.Min(6, bar.Width / 3);
            return (t, p.X < bar.Left + grip ? "left" : p.X >= bar.Right - grip ? "right" : "move");
        }
        return (null, "");
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        if (e.X < LeftW)
        {
            var hit = Rows().FirstOrDefault(r => r.Entry.IsGroup && r.Row.Contains(e.Location));
            if (hit.Entry?.Group is { } g && e.Y >= HeadH) GroupToggled?.Invoke(g);
            return;
        }
        var (task, mode) = HitBar(e.Location);
        if (task is null) return;
        (_drag, _mode, _dragX, _delta) = (task, mode, e.X, 0);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag is not null)
        {
            var delta = (int)Math.Round((e.X - _dragX) / (double)DayWidth);
            if (delta != _delta) { _delta = delta; Invalidate(); }
            return;
        }
        var (task, mode) = HitBar(e.Location);
        Cursor = task is null ? Cursors.Default : mode == "move" ? Cursors.Hand : Cursors.SizeWE;

        var tip = "";
        if (task is not null) tip = $"{task.Name}\n{task.Start} 〜 {task.End}(営業日 {task.Days} / 進捗 {task.Progress}%)";
        else if (e.X >= LeftW && e.Y >= MonthH && e.Y < HeadH && _days > 0)
        {
            var date = Schedule.Format(_start.AddDays((e.X - LeftW + _h.Value) / DayWidth));
            tip = string.Join("\n", _data.Milestones.Where(m => m.Date == date).Select(m => m.Label == "" ? "マイルストーン" : m.Label)
                .Concat(_data.Holidays.Where(h => h.Date == date && h.Label != "").Select(h => h.Label)));
        }
        else if (e.X >= NameW && e.X < LeftW)
        {
            var row = Rows().FirstOrDefault(r => r.Row.Contains(e.Location));
            if (row.Entry?.Task?.AssigneeId is { } id && _warnings.TryGetValue(id, out var w)) tip = w;
        }
        if (tip == _tipText) return;
        _tipText = tip;
        _tip.SetToolTip(this, tip);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag is not { } t) return;
        var (ds, de) = Delta(t);
        _drag = null;
        if ((ds != 0 || de != 0) && Schedule.Parse(t.Start) is { } s && Schedule.Parse(t.End) is { } end)
            BarMoved?.Invoke(t, s.AddDays(ds), end.AddDays(de));
        else Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}
