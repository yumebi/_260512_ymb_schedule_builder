using System.Globalization;

namespace ScheduleBuilder.Core;

/// <summary>表示順の1行分。グループの見出しか、工程のどちらか。</summary>
public sealed record Entry(Group? Group, TaskItem? Task, int TaskIndex)
{
    public bool IsGroup => Group is not null;
}

/// <summary>営業日の計算・日程の再計算・前工程の連鎖・担当の重なり。画面には依存しない。</summary>
public static class Schedule
{
    private const int Guard = 20000; // 休日だらけの設定で、無限に進まないための上限

    // ---- 日付の変換 ----
    public static DateTime? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return DateTime.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= MinYear and <= MaxYear ? d.Date : null; // 端の年は、計算があふれる
    }

    private const int MinYear = 1900, MaxYear = 2200;

    /// <summary>手で入力した日付(年-月-日、年/月/日)を、yyyy-MM-dd にする。</summary>
    public static bool TryUserDate(string? s, out string value)
    {
        value = "";
        if (!DateTime.TryParseExact(s?.Trim(), new[] { "yyyy-M-d", "yyyy/M/d" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            || d.Year is < MinYear or > MaxYear) return false;
        value = Format(d);
        return true;
    }

    public static string Format(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string NewId(string prefix) =>
        prefix + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + Random.Shared.Next(0, 100000);

    // ---- 営業日 ----
    public static HashSet<string> HolidaySet(ProjectData p) =>
        new(p.Holidays.Select(h => h.Date).Where(d => !string.IsNullOrEmpty(d)));

    public static bool IsBusinessDay(DateTime d, HashSet<string> hol) =>
        d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !hol.Contains(Format(d));

    public static DateTime NextBusinessDayOnOrAfter(DateTime d, HashSet<string> hol)
    {
        for (var i = 0; i < Guard && !IsBusinessDay(d, hol); i++) d = d.AddDays(1);
        return d;
    }

    public static DateTime NextBusinessDay(DateTime d, HashSet<string> hol) => NextBusinessDayOnOrAfter(d.AddDays(1), hol);

    /// <summary>開始日から、営業日で days 日目の日(開始日が休みなら、次の営業日から数える)。</summary>
    public static DateTime CalcEndDate(DateTime start, int days, HashSet<string> hol)
    {
        var cur = NextBusinessDayOnOrAfter(start, hol);
        var added = 0;
        for (var i = 0; i < Guard && added < days; i++)
        {
            if (IsBusinessDay(cur, hol)) added++;
            if (added < days) cur = cur.AddDays(1);
        }
        return cur;
    }

    /// <summary>開始日〜終了日の営業日数(最小1)。開始が終了より後なら0。</summary>
    public static int CalcBusinessDays(DateTime start, DateTime end, HashSet<string> hol)
    {
        if (start > end) return 0;
        var count = 0;
        for (var cur = start; cur <= end; cur = cur.AddDays(1))
            if (IsBusinessDay(cur, hol)) count++;
        return count > 0 ? count : 1;
    }

    // ---- 日程の計算 ----
    /// <summary>着手日から、工程を順に数珠つなぎで並べ直す。</summary>
    public static void RecalcAll(ProjectData p)
    {
        if (Parse(p.StartDate) is not { } start) return;
        var hol = HolidaySet(p);
        var cur = NextBusinessDayOnOrAfter(start, hol);
        foreach (var t in p.Tasks)
        {
            t.Start = Format(cur);
            var end = CalcEndDate(cur, t.Days, hol);
            t.End = Format(end);
            cur = NextBusinessDay(end, hol);
        }
    }

    /// <summary>開始日・終了日が空の工程だけ、前の工程の続きに置く。</summary>
    public static void EnsureTaskDates(ProjectData p)
    {
        if (Parse(p.StartDate) is not { } start) return;
        var hol = HolidaySet(p);
        var cur = NextBusinessDayOnOrAfter(start, hol);
        foreach (var t in p.Tasks)
        {
            if (string.IsNullOrEmpty(t.Start) || string.IsNullOrEmpty(t.End))
            {
                t.Start = Format(cur);
                var end = CalcEndDate(cur, t.Days, hol);
                t.End = Format(end);
                cur = NextBusinessDay(end, hol);
            }
            else
            {
                cur = NextBusinessDay(Parse(t.End) ?? cur, hol);
            }
        }
    }

    public static void EnsureUids(ProjectData p)
    {
        foreach (var t in p.Tasks)
            if (string.IsNullOrEmpty(t.Uid)) t.Uid = NewId("u");
    }

    /// <summary>この工程の前工程を、predecessorId にすると、循環になるか。</summary>
    public static bool WouldCreateCycle(ProjectData p, int taskIndex, string? predecessorId)
    {
        if (string.IsNullOrEmpty(predecessorId)) return false;
        var taskId = taskIndex >= 0 && taskIndex < p.Tasks.Count ? p.Tasks[taskIndex].Uid : null;
        if (predecessorId == taskId) return true;
        var cur = predecessorId;
        var visited = new HashSet<string>();
        while (!string.IsNullOrEmpty(cur))
        {
            if (cur == taskId) return true;
            if (!visited.Add(cur)) break;
            cur = p.Tasks.FirstOrDefault(x => x.Uid == cur)?.PredecessorId;
        }
        return false;
    }

    /// <summary>前工程の終了日をもとに、後続の工程を連鎖的に再計算する(循環は、それ以上たどらない)。</summary>
    public static void ApplyPredecessorShifts(ProjectData p)
    {
        EnsureUids(p);
        var hol = HolidaySet(p);
        var byUid = new Dictionary<string, TaskItem>();
        foreach (var t in p.Tasks) byUid[t.Uid!] = t;
        var visiting = new HashSet<string>();
        var resolved = new HashSet<string>();

        void Resolve(TaskItem t)
        {
            if (resolved.Contains(t.Uid!)) return;
            if (string.IsNullOrEmpty(t.PredecessorId) || !byUid.ContainsKey(t.PredecessorId)) { resolved.Add(t.Uid!); return; }
            if (visiting.Contains(t.Uid!)) { resolved.Add(t.Uid!); return; }
            visiting.Add(t.Uid!);
            var pred = byUid[t.PredecessorId];
            Resolve(pred);
            if (Parse(pred.End) is { } predEnd)
            {
                var newStart = NextBusinessDay(predEnd, hol);
                t.Start = Format(newStart);
                t.End = Format(CalcEndDate(newStart, t.Days, hol));
            }
            visiting.Remove(t.Uid!);
            resolved.Add(t.Uid!);
        }

        foreach (var t in p.Tasks) Resolve(t);
    }

    /// <summary>表示する前に毎回行う整え(空の日付の補完 → 前工程の連鎖)。</summary>
    public static void Refresh(ProjectData p)
    {
        EnsureUids(p);
        EnsureTaskDates(p);
        ApplyPredecessorShifts(p);
    }

    // ---- 担当の重なり ----
    /// <summary>同じ担当の工程同士が、日付で重なっている担当 → 警告の文言。</summary>
    public static Dictionary<string, string> AssigneeOverlaps(ProjectData p)
    {
        var result = new Dictionary<string, List<string>>();
        foreach (var grp in p.Tasks.Where(t => !string.IsNullOrEmpty(t.AssigneeId) && t.Start != "" && t.End != "").GroupBy(t => t.AssigneeId!))
        {
            var list = grp.ToList();
            for (var i = 0; i < list.Count; i++)
                for (var j = i + 1; j < list.Count; j++)
                {
                    var (a, b) = (list[i], list[j]);
                    if (Parse(a.Start) is not { } aS || Parse(a.End) is not { } aE || Parse(b.Start) is not { } bS || Parse(b.End) is not { } bE) continue;
                    if (aS > bE || bS > aE) continue;
                    if (!result.TryGetValue(grp.Key, out var names)) result[grp.Key] = names = new();
                    if (!names.Contains(a.Name)) names.Add(a.Name);
                    if (!names.Contains(b.Name)) names.Add(b.Name);
                }
        }
        return result.ToDictionary(kv => kv.Key, kv => "同時進行: " + string.Join(", ", kv.Value));
    }

    // ---- 表示順 ----
    /// <summary>グループごとにまとめた表示順。折りたたまれたグループの工程は含めない。</summary>
    public static List<Entry> DisplayEntries(ProjectData p)
    {
        var groupById = p.Groups.ToDictionary(g => g.Id, g => g);
        var buckets = new Dictionary<string, List<(TaskItem, int)>>();
        var ungrouped = new List<(TaskItem, int)>();
        for (var i = 0; i < p.Tasks.Count; i++)
        {
            var t = p.Tasks[i];
            if (!string.IsNullOrEmpty(t.GroupId) && groupById.ContainsKey(t.GroupId))
            {
                if (!buckets.TryGetValue(t.GroupId, out var l)) buckets[t.GroupId] = l = new();
                l.Add((t, i));
            }
            else ungrouped.Add((t, i));
        }
        var entries = new List<Entry>();
        foreach (var g in p.Groups)
        {
            entries.Add(new Entry(g, null, -1));
            if (!g.Collapsed && buckets.TryGetValue(g.Id, out var items))
                foreach (var (t, i) in items) entries.Add(new Entry(null, t, i));
        }
        foreach (var (t, i) in ungrouped) entries.Add(new Entry(null, t, i));
        return entries;
    }

    /// <summary>Excel 出力用: グループ順の並び。工程の無いグループは出さない。折りたたみは無視する。</summary>
    public static List<Entry> ExportEntries(ProjectData p)
    {
        if (p.Groups.Count == 0) return p.Tasks.Select((t, i) => new Entry(null, t, i)).ToList();
        var groupById = p.Groups.ToDictionary(g => g.Id, g => g);
        var buckets = new Dictionary<string, List<(TaskItem, int)>>();
        var ungrouped = new List<(TaskItem, int)>();
        for (var i = 0; i < p.Tasks.Count; i++)
        {
            var t = p.Tasks[i];
            if (!string.IsNullOrEmpty(t.GroupId) && groupById.ContainsKey(t.GroupId))
            {
                if (!buckets.TryGetValue(t.GroupId, out var l)) buckets[t.GroupId] = l = new();
                l.Add((t, i));
            }
            else ungrouped.Add((t, i));
        }
        var entries = new List<Entry>();
        foreach (var g in p.Groups)
        {
            if (!buckets.TryGetValue(g.Id, out var items) || items.Count == 0) continue;
            entries.Add(new Entry(g, null, -1));
            foreach (var (t, i) in items) entries.Add(new Entry(null, t, i));
        }
        foreach (var (t, i) in ungrouped) entries.Add(new Entry(null, t, i));
        return entries;
    }

    // ---- 集計 ----
    /// <summary>全体の進捗(営業日数で加重平均)。</summary>
    public static int OverallProgress(ProjectData p)
    {
        double total = 0, weighted = 0;
        foreach (var t in p.Tasks)
        {
            var d = Math.Max(0, t.Days);
            total += d;
            weighted += d * t.Progress;
        }
        return total > 0 ? (int)Math.Round(weighted / total, MidpointRounding.AwayFromZero) : 0;
    }

    /// <summary>予測完了日(いちばん遅い終了日)。</summary>
    public static DateTime? ForecastEnd(ProjectData p)
    {
        DateTime? max = null;
        foreach (var t in p.Tasks)
            if (Parse(t.End) is { } e && (max is null || e > max)) max = e;
        return max;
    }
}
