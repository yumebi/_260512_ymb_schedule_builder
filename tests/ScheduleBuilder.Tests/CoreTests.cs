using ScheduleBuilder.Core;

namespace ScheduleBuilder.Tests;

public class CoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sb-test").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static DateTime D(string s) => Schedule.Parse(s)!.Value;

    private static ProjectData Sample()
    {
        var p = new ProjectData { ProjectName = "試験", StartDate = "2026-06-01", Note = "備考" };
        p.Assignees.Add(new Assignee { Id = "a1", Label = "担当A", Color = "#ef4444" });
        p.Tasks.Add(new TaskItem { Name = "設計", AssigneeId = "a1", Days = 3, Progress = 50 });
        p.Tasks.Add(new TaskItem { Name = "実装", AssigneeId = "a1", Days = 2 });
        Schedule.Refresh(p);
        return p;
    }

    [Fact]
    public void 営業日は土日と祝日を飛ばす()
    {
        var hol = new HashSet<string> { "2026-06-08" };
        Assert.Equal(D("2026-06-09"), Schedule.CalcEndDate(D("2026-06-05"), 2, hol));
        Assert.Equal(2, Schedule.CalcBusinessDays(D("2026-06-05"), D("2026-06-09"), hol));
        Assert.Equal(0, Schedule.CalcBusinessDays(D("2026-06-09"), D("2026-06-05"), hol));
    }

    [Fact]
    public void 工程は数珠つなぎに並ぶ()
    {
        var p = Sample();
        Assert.Equal("2026-06-03", p.Tasks[0].End);
        Assert.Equal("2026-06-04", p.Tasks[1].Start);
        Assert.Equal("2026-06-05", p.Tasks[1].End);
    }

    [Fact]
    public void 前工程が延びると後続がずれ_循環は作れない()
    {
        var p = Sample();
        p.Tasks[1].PredecessorId = p.Tasks[0].Uid;
        p.Tasks[0].Days = 5;
        p.Tasks[0].End = "2026-06-05";
        Schedule.Refresh(p);
        Assert.Equal("2026-06-08", p.Tasks[1].Start);
        Assert.True(Schedule.WouldCreateCycle(p, 0, p.Tasks[1].Uid));
        Assert.False(Schedule.WouldCreateCycle(p, 1, p.Tasks[0].Uid));
    }

    [Fact]
    public void 重なりと進捗()
    {
        var p = Sample();
        Assert.Empty(Schedule.AssigneeOverlaps(p));
        p.Tasks[1].Start = "2026-06-02";
        Assert.Contains("設計", Schedule.AssigneeOverlaps(p)["a1"]);
        Assert.Equal(30, Schedule.OverallProgress(p));
    }

    [Fact]
    public void JSONは往復で保たれ_古い形式の祝日も読める()
    {
        var p = Sample();
        p.Holidays.Add(new Holiday { Date = "2026-07-20", Label = "海の日" });
        var text = ProjectJson.Write(p);
        Assert.Contains("\"holidaysDetailed\"", text);
        Assert.Contains("\"_uid\"", text);
        var q = ProjectJson.Read(text);
        Assert.Equal("海の日", q.Holidays[0].Label);
        Assert.Equal(p.Tasks[0].Uid, q.Tasks[0].Uid);
        Assert.Equal("2026-01-01", ProjectJson.Read("""{"holidays":["2026-01-01"]}""").Holidays[0].Date);
        var lax = ProjectJson.Read("""{"tasks":[{"name":null,"days":"3","assigneeId":""}]}""");
        Assert.Equal(3, lax.Tasks[0].Days);
        Assert.Equal("", lax.Tasks[0].Name);
    }

    [Fact]
    public void Excel横出力は取り込み直せる()
    {
        var p = Sample();
        p.Groups.Add(new Group { Id = "g1", Name = "前半" });
        p.Tasks[0].GroupId = "g1";
        var file = Path.Combine(_dir, "h.xlsx");
        ExcelIo.Export(file, p, vertical: false);
        var r = ExcelIo.Import(file, p.Assignees);
        Assert.Equal(new[] { "設計", "実装" }, r.Tasks.Select(t => t.Name));
        Assert.Equal(3, r.Tasks[0].Days);
        Assert.Equal(50, r.Tasks[0].Progress);
        Assert.Equal("a1", r.Tasks[0].AssigneeId);
        Assert.Single(r.Assignees);
    }

    [Fact]
    public void Excel縦出力と空の出力()
    {
        var v = Path.Combine(_dir, "v.xlsx");
        ExcelIo.Export(v, Sample(), vertical: true);
        var e = Path.Combine(_dir, "e.xlsx");
        ExcelIo.Export(e, new ProjectData(), vertical: false);
        Assert.True(new FileInfo(v).Length > 0 && new FileInfo(e).Length > 0);
        Assert.Throws<InvalidDataException>(() => ExcelIo.Import(e, []));
    }

    [Fact]
    public void 最近使ったファイルは8件まで()
    {
        var u = new UserFiles(_dir);
        for (var i = 0; i < 10; i++) u.AddRecent($"C:\\x\\{i}.json");
        u.AddRecent("C:\\x\\5.json");
        Assert.Equal(8, u.LoadRecent().Count);
        Assert.Equal("C:\\x\\5.json", u.LoadRecent()[0]);
    }

    [Fact]
    public void LooseValuesAreKept_AndDuplicateIdsAreRenumbered()
    {
        var p = ProjectJson.Read("""{"groups":[{"id":"g","name":"a","collapsed":null},{"id":"g","name":"b"}],"tasks":[{"name":"x","days":2.5},{"name":"y","days":null}]}""", out var skipped);
        Assert.Equal(0, skipped);
        Assert.Equal(new[] { 3, 1 }, p.Tasks.Select(t => t.Days));
        Assert.NotEqual(p.Groups[0].Id, p.Groups[1].Id);
        Schedule.DisplayEntries(p);
    }

    [Fact]
    public void UnreadableSessionIsKeptAside()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "lastSession.json"), "{ broken");
            var files = new UserFiles(dir);
            Assert.Null(files.LoadLastSession(out var problem));
            Assert.NotNull(problem);
            files.SaveLastSession(new ProjectData());
            Assert.Equal("{ broken", File.ReadAllText(Directory.GetFiles(dir, "*.bad-*").Single()));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("2026/4/1", "2026-04-01")]
    [InlineData("2026/2/30", "")]
    [InlineData("12:00", "")]
    [InlineData("9999-12-31", "")]
    public void UserDates(string input, string expected)
    {
        Schedule.TryUserDate(input, out var value);
        Assert.Equal(expected, value);
    }
}
