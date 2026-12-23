using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace ScheduleBuilder.Core;

/// <summary>Excel への出力(横方向・縦方向)と、横方向の出力ファイルの取り込み。見た目は Electron 版に合わせる。</summary>
public static class ExcelIo
{
    private const string Sat = "#E7EEFA", Sun = "#FCE4E4", Header = "#EFEFEF", Month = "#E2E8F0", GroupBg = "#E5E7EB";
    private const string SatFg = "#2563EB", SunFg = "#E11D48", Line = "#BFBFBF", CellLine = "#E0E0E0", NoteLine = "#CCCCCC", Mile = "#F59E0B";
    private static readonly string[] Week = { "日", "月", "火", "水", "木", "金", "土" };

    public sealed record ImportResult(List<TaskItem> Tasks, List<Assignee> Assignees);

    /// <returns>期間が長すぎて出力しなかった日数</returns>
    public static int Export(string path, ProjectData p, bool vertical)
    {
        using var wb = new XLWorkbook();
        wb.Properties.Author = "YMB Schedule Builder";
        var ws = wb.AddWorksheet("schedule");
        if (p.Tasks.Count == 0) ws.Cell(1, 1).Value = "工程がありません";
        else if (vertical) Vertical(ws, p);
        else Horizontal(ws, p);
        using var ms = new MemoryStream(); // 途中で失敗しても、出力先を壊さない
        wb.SaveAs(ms);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, ms.ToArray());
        try { File.Move(tmp, path, true); }
        catch { try { File.Delete(tmp); } catch (Exception) { } throw; }
        if (p.Tasks.Count == 0) return 0;
        var min = p.Tasks.Min(t => Schedule.Parse(t.Start) ?? DateTime.Today);
        var max = p.Tasks.Max(t => Schedule.Parse(t.End) ?? DateTime.Today);
        if (Schedule.Parse(p.TargetDate) is { } dl && dl > max) max = dl;
        return Math.Max(0, (max - min).Days + 1 - MaxDays);
    }

    private static XLColor C(string html) => XLColor.FromHtml(html);

    private static XLColor TaskColor(ProjectData p, TaskItem t)
    {
        var hex = t.Color;
        if (string.IsNullOrEmpty(hex)) hex = p.Assignees.FirstOrDefault(a => a.Id == t.AssigneeId)?.Color;
        if (string.IsNullOrEmpty(hex) || !Regex.IsMatch(hex, "^#?([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$")) hex = "#888888";
        hex = hex.TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => new string(c, 2)));
        return C("#" + hex);
    }

    private static void Border(IXLRange r, string color)
    {
        r.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        r.Style.Border.OutsideBorderColor = C(color);
        r.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        r.Style.Border.InsideBorderColor = C(color);
    }

    private static void Center(IXLStyle s)
    {
        s.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        s.Alignment.Vertical = XLAlignmentVerticalValues.Center;
    }

    /// <summary>見出しのセル(結合・中央寄せ・背景色・枠)。</summary>
    private static void Head(IXLRange r, XLCellValue value, string bg, bool bold = true, double? size = null)
    {
        if (r.RowCount() > 1 || r.ColumnCount() > 1) r.Merge();
        r.FirstCell().Value = value;
        r.Style.Font.Bold = bold;
        if (size is { } sz) r.Style.Font.FontSize = sz;
        Center(r.Style);
        r.Style.Fill.BackgroundColor = C(bg);
        Border(r, Line);
    }

    private static void Title(IXLWorksheet ws, ProjectData p, int cols)
    {
        var r = ws.Range(1, 1, 1, cols);
        r.Merge();
        r.FirstCell().Value = p.ProjectName == "" ? "スケジュール" : p.ProjectName;
        r.Style.Font.Bold = true;
        r.Style.Font.FontSize = 14;
        Center(r.Style);
        ws.Row(1).Height = 30;
    }

    /// <summary>出力する日付の上限(10年分)。</summary>
    public const int MaxDays = 3660;

    private static List<DateTime> Dates(ProjectData p)
    {
        var min = p.Tasks.Min(t => Schedule.Parse(t.Start) ?? DateTime.Today);
        var max = p.Tasks.Max(t => Schedule.Parse(t.End) ?? DateTime.Today);
        if (Schedule.Parse(p.TargetDate) is { } dl && dl > max) max = dl;
        if (max < min) max = min;
        if ((max - min).Days >= MaxDays) max = min.AddDays(MaxDays - 1); // Excel が開けない大きさにしない
        return Enumerable.Range(0, (max - min).Days + 1).Select(i => min.AddDays(i)).ToList();
    }

    private static (string Bg, string? Fg) DayColors(DateTime d, HashSet<string> hol) =>
        hol.Contains(Schedule.Format(d)) || d.DayOfWeek == DayOfWeek.Sunday ? (Sun, SunFg)
        : d.DayOfWeek == DayOfWeek.Saturday ? (Sat, SatFg) : (Header, null);

    private static void DayHead(IXLCell cell, XLCellValue value, string bg, string? fg)
    {
        cell.Value = value;
        cell.Style.Font.Bold = true;
        cell.Style.Font.FontSize = 10;
        if (fg is not null) cell.Style.Font.FontColor = C(fg);
        Center(cell.Style);
        cell.Style.Fill.BackgroundColor = C(bg);
        Border(cell.AsRange(), Line);
    }

    private static void BarCell(IXLCell cell, DateTime d, HashSet<string> hol, DateTime start, DateTime end, XLColor color)
    {
        Border(cell.AsRange(), CellLine);
        if (hol.Contains(Schedule.Format(d)) || d.DayOfWeek == DayOfWeek.Sunday) cell.Style.Fill.BackgroundColor = C(Sun);
        else if (d.DayOfWeek == DayOfWeek.Saturday) cell.Style.Fill.BackgroundColor = C(Sat);
        else if (d >= start && d <= end) cell.Style.Fill.BackgroundColor = color;
    }

    private static void Note(IXLWorksheet ws, string note, int row, int cols, double height)
    {
        var r = ws.Range(row, 1, row, cols);
        r.Merge();
        r.FirstCell().Value = note;
        r.Style.Alignment.WrapText = true;
        r.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        r.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        r.Style.Font.FontSize = 11;
        Border(r, NoteLine);
        ws.Row(row).Height = height;
    }

    // ---- 横方向(日付を列に展開) ----
    private static void Horizontal(IXLWorksheet ws, ProjectData p)
    {
        const int first = 5; // E列から日付
        var dates = Dates(p);
        var hol = Schedule.HolidaySet(p);
        var miles = p.Milestones.Select(m => m.Date).ToHashSet();
        var total = first - 1 + dates.Count;
        ws.SheetView.FreezeRows(4);
        ws.SheetView.FreezeColumns(4);
        Title(ws, p, total);

        string[] labels = { "作業項目", "担当", "営業日", "進捗" };
        for (var i = 0; i < labels.Length; i++) Head(ws.Range(2, i + 1, 4, i + 1), labels[i], Header);

        // 2行目: 年月(月ごとに結合)
        var from = 0;
        for (var i = 1; i <= dates.Count; i++)
        {
            if (i < dates.Count && dates[i].Month == dates[from].Month && dates[i].Year == dates[from].Year) continue;
            Head(ws.Range(2, first + from, 2, first + i - 1), $"{dates[from].Year}年 {dates[from].Month}月", Month, true, 11);
            from = i;
        }

        // 3行目: 日付 / 4行目: 曜日
        for (var i = 0; i < dates.Count; i++)
        {
            var d = dates[i];
            var (bg, fg) = DayColors(d, hol);
            DayHead(ws.Cell(3, first + i), d.Day, bg, fg);
            DayHead(ws.Cell(4, first + i), Week[(int)d.DayOfWeek], bg, fg);
            if (miles.Contains(Schedule.Format(d)))
                foreach (var cell in new[] { ws.Cell(3, first + i), ws.Cell(4, first + i) })
                {
                    cell.Style.Border.TopBorder = XLBorderStyleValues.Thick;
                    cell.Style.Border.TopBorderColor = C(Mile);
                }
        }

        var r = 5;
        foreach (var entry in Schedule.ExportEntries(p))
        {
            if (entry.Group is { } g)
            {
                var gr = ws.Range(r, 1, r, total);
                gr.Merge();
                gr.FirstCell().Value = g.Name;
                gr.Style.Font.Bold = true;
                gr.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                gr.Style.Fill.BackgroundColor = C(GroupBg);
                Border(gr, Line);
                ws.Row(r++).Height = 20;
                continue;
            }
            var t = entry.Task!;
            var a = p.Assignees.FirstOrDefault(x => x.Id == t.AssigneeId);
            ws.Cell(r, 1).Value = t.Name;
            ws.Cell(r, 2).Value = a?.Label ?? "";
            ws.Cell(r, 3).Value = t.Days;
            ws.Cell(r, 4).Value = $"{t.Progress}%";
            ws.Cell(r, 1).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            for (var c = 2; c <= 4; c++) Center(ws.Cell(r, c).Style);
            Border(ws.Range(r, 1, r, 4), Line);
            var start = Schedule.Parse(t.Start) ?? dates[0];
            var end = Schedule.Parse(t.End) ?? start;
            var color = TaskColor(p, t);
            for (var i = 0; i < dates.Count; i++) BarCell(ws.Cell(r, first + i), dates[i], hol, start, end, color);
            ws.Row(r++).Height = 22;
        }

        ws.Column(1).Width = 26;
        ws.Column(2).Width = 20;
        ws.Column(3).Width = 8;
        ws.Column(4).Width = 8;
        for (var i = 0; i < dates.Count; i++) ws.Column(first + i).Width = 3.6;
        ws.Row(2).Height = 22;
        ws.Row(3).Height = 18;
        ws.Row(4).Height = 22;
        if (p.Note != "") Note(ws, p.Note, r + 1, 6, 100);
    }

    // ---- 縦方向(日付を行に展開) ----
    private static void Vertical(IXLWorksheet ws, ProjectData p)
    {
        const int firstCol = 4, firstRow = 6;
        var dates = Dates(p);
        var hol = Schedule.HolidaySet(p);
        var miles = p.Milestones.Select(m => m.Date).ToHashSet();
        var total = firstCol - 1 + p.Tasks.Count;
        ws.SheetView.FreezeRows(5);
        ws.SheetView.FreezeColumns(3);
        Title(ws, p, total);

        string[] labels = { "年月", "日付", "曜日" };
        for (var i = 0; i < labels.Length; i++) Head(ws.Range(2, i + 1, 5, i + 1), labels[i], Header);

        for (var i = 0; i < p.Tasks.Count; i++)
        {
            var t = p.Tasks[i];
            var col = firstCol + i;
            var a = p.Assignees.FirstOrDefault(x => x.Id == t.AssigneeId);
            XLCellValue[] values = { t.Name, a?.Label ?? "", t.Days, $"{t.Progress}%" };
            for (var k = 0; k < values.Length; k++)
            {
                var cell = ws.Cell(2 + k, col);
                cell.Value = values[k];
                cell.Style.Font.FontSize = 10;
                Center(cell.Style);
                cell.Style.Fill.BackgroundColor = k == 0 ? TaskColor(p, t) : C(Header);
                Border(cell.AsRange(), Line);
                if (k != 0) continue;
                cell.Style.Font.Bold = true;
                cell.Style.Alignment.WrapText = true;
            }
        }

        var from = 0;
        for (var i = 0; i < dates.Count; i++)
        {
            var d = dates[i];
            var row = firstRow + i;
            var (bg, fg) = DayColors(d, hol);
            DayHead(ws.Cell(row, 2), d.Day, bg, fg);
            DayHead(ws.Cell(row, 3), Week[(int)d.DayOfWeek], bg, fg);
            if (miles.Contains(Schedule.Format(d)))
                foreach (var cell in new[] { ws.Cell(row, 2), ws.Cell(row, 3) })
                {
                    cell.Style.Border.LeftBorder = XLBorderStyleValues.Thick;
                    cell.Style.Border.LeftBorderColor = C(Mile);
                }
            for (var k = 0; k < p.Tasks.Count; k++)
            {
                var t = p.Tasks[k];
                var start = Schedule.Parse(t.Start) ?? dates[0];
                BarCell(ws.Cell(row, firstCol + k), d, hol, start, Schedule.Parse(t.End) ?? start, TaskColor(p, t));
            }
            var next = i + 1;
            if (next < dates.Count && dates[next].Month == d.Month && dates[next].Year == d.Year) continue;
            Head(ws.Range(firstRow + from, 1, row, 1), $"{d.Year}年 {d.Month}月", Month, true, 11);
            from = next;
        }

        ws.Column(1).Width = 14;
        ws.Column(2).Width = 7;
        ws.Column(3).Width = 7;
        for (var i = 0; i < p.Tasks.Count; i++) ws.Column(firstCol + i).Width = 10;
        ws.Row(2).Height = 36;
        for (var r = 3; r <= 5; r++) ws.Row(r).Height = 20;
        for (var i = 0; i < dates.Count; i++) ws.Row(firstRow + i).Height = 18;
        if (p.Note != "") Note(ws, p.Note, firstRow + dates.Count + 1, Math.Max(3, total), 60);
    }

    // ---- 取り込み ----
    /// <summary>「作業項目」の見出し行を探して、その下の工程を読む(工程名が空の行で終わり)。</summary>
    public static ImportResult Import(string path, IEnumerable<Assignee> current)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // Excel で開いたままでも読める
        using var wb = new XLWorkbook(stream);
        var ws = wb.Worksheets.FirstOrDefault() ?? throw new InvalidDataException("ワークシートが見つかりません");
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 0;
        var lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;

        int header = 0, nameCol = 0, assigneeCol = 0, daysCol = 0, progressCol = 0;
        for (var r = 1; r <= lastRow && header == 0; r++)
        {
            int name = 0, assignee = 0, days = 0, progress = 0;
            for (var c = 1; c <= lastCol; c++)
            {
                switch (ws.Cell(r, c).GetString().Trim())
                {
                    case "作業項目": name = c; break;
                    case "担当": assignee = c; break;
                    case "営業日": days = c; break;
                    case "進捗": progress = c; break;
                }
            }
            if (name > 0) (header, nameCol, assigneeCol, daysCol, progressCol) = (r, name, assignee, days, progress);
        }
        if (header == 0) throw new InvalidDataException("「作業項目」列を含むヘッダ行が見つかりませんでした");

        var assignees = current.Select(a => new Assignee { Id = a.Id, Label = a.Label, Color = a.Color }).ToList();
        string? AssigneeId(string label)
        {
            if (label == "") return null;
            var a = assignees.FirstOrDefault(x => x.Label == label);
            if (a is null) assignees.Add(a = new Assignee { Id = Schedule.NewId("a"), Label = label, Color = "#888888" });
            return a.Id;
        }

        var tasks = new List<TaskItem>();
        // ヘッダは縦に結合されているので、結合の下の端の次の行から読む
        var headerCell = ws.Cell(header, nameCol);
        var start = headerCell.IsMerged() ? headerCell.MergedRange().LastRow().RowNumber() + 1 : header + 1;
        for (var r = start; r <= lastRow; r++)
        {
            var cell = ws.Cell(r, nameCol);
            var name = cell.GetString().Trim();
            if (name == "") break;
            // グループの見出し行(横いっぱいに結合)は、工程ではない
            if (cell.IsMerged() && cell.MergedRange().ColumnCount() > 1) continue;
            tasks.Add(new TaskItem
            {
                Name = name,
                AssigneeId = assigneeCol > 0 ? AssigneeId(ws.Cell(r, assigneeCol).GetString().Trim()) : null,
                Days = daysCol > 0 ? ParseDays(ws.Cell(r, daysCol).Value) : 1,
                Progress = progressCol > 0 ? ParseProgress(ws.Cell(r, progressCol).Value) : 0,
            });
        }
        if (tasks.Count == 0) throw new InvalidDataException("工程データが見つかりませんでした");
        return new ImportResult(tasks, assignees);
    }

    private static int ParseDays(XLCellValue v)
    {
        double n = 0;
        if (v.IsNumber) n = v.GetNumber();
        else if (v.IsText && Regex.Match(v.GetText().Trim(), @"^\d+") is { Success: true } m) n = double.Parse(m.Value, CultureInfo.InvariantCulture);
        return n >= 1 ? (int)Math.Min(n, 9999) : 1;
    }

    private static int ParseProgress(XLCellValue v)
    {
        double n;
        if (v.IsNumber)
        {
            n = v.GetNumber();
            if (n <= 1) n *= 100; // パーセント書式のセルは 0〜1
        }
        else
        {
            var s = v.IsText ? v.GetText().Trim() : "";
            if (Regex.Match(s, @"-?\d+(\.\d+)?") is not { Success: true } m) return 0;
            n = double.Parse(m.Value, CultureInfo.InvariantCulture);
            if (!s.Contains('%') && n <= 1) n *= 100;
        }
        return (int)Math.Clamp(Math.Round(n, MidpointRounding.AwayFromZero), 0, 100);
    }
}
