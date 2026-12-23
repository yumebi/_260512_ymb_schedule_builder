using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ScheduleBuilder.Core;

/// <summary>ファイルの原子的な書き込み(一時ファイルに書いてから置き換える。途中で落ちても、元のファイルは壊れない)。</summary>
public static class AtomicFile
{
    public static void Write(string file, string text)
    {
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir ?? ".", $".{Path.GetFileName(file)}.{Environment.ProcessId}.{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(false).GetBytes(text);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            for (var attempt = 1; ; attempt++)
            {
                try { File.Move(tmp, file, true); return; }
                catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && attempt < 6)
                {
                    Thread.Sleep(25 * attempt); // ウイルス対策ソフト等が一瞬つかんでいる場合に、やり直す
                }
            }
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception) { /* 一時ファイルが無い */ }
            throw;
        }
    }
}

/// <summary>整数の欄は、小数・数字の文字列・null も受け付ける(1件ごと捨てないため)。</summary>
internal sealed class LooseInt : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.Number => (int)Math.Clamp(Math.Round(reader.GetDouble(), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue),
        JsonTokenType.String => double.TryParse(reader.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
            ? (int)Math.Clamp(Math.Round(d), int.MinValue, int.MaxValue) : 0,
        JsonTokenType.Null => 0,
        _ => throw new JsonException(),
    };

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal sealed class LooseBool : JsonConverter<bool>
{
    public override bool HandleNull => true;

    public override bool Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.True => true,
        JsonTokenType.False or JsonTokenType.Null => false,
        _ => throw new JsonException(),
    };

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
}

/// <summary>
/// プロジェクトファイル(.json)の読み書き。形式は Electron 版と同じ。
/// 祝日は、日付だけの <c>holidays</c> と、名称つきの <c>holidaysDetailed</c> の両方を書く(読むときは後者を優先)。
/// </summary>
public static class ProjectJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        PropertyNameCaseInsensitive = true,
        Converters = { new LooseInt(), new LooseBool() },
    };

    public static string Write(ProjectData p)
    {
        var node = new JsonObject
        {
            ["projectName"] = p.ProjectName,
            ["startDate"] = p.StartDate,
            ["targetDate"] = p.TargetDate,
            ["note"] = p.Note,
            ["holidays"] = new JsonArray(p.Holidays.Select(h => (JsonNode?)JsonValue.Create(h.Date)).ToArray()),
            ["holidaysDetailed"] = JsonSerializer.SerializeToNode(p.Holidays, Options),
            ["assignees"] = JsonSerializer.SerializeToNode(p.Assignees, Options),
            ["tasks"] = JsonSerializer.SerializeToNode(p.Tasks, Options),
            ["milestones"] = JsonSerializer.SerializeToNode(p.Milestones, Options),
            ["groups"] = JsonSerializer.SerializeToNode(p.Groups, Options),
        };
        return node.ToJsonString(Options);
    }

    /// <summary>読み込む。JSON として読めない・オブジェクトでない場合は例外。足りない項目は、空で補う。</summary>
    public static ProjectData Read(string text) => Read(text, out _);

    /// <param name="skipped">読めずに飛ばした件数</param>
    public static ProjectData Read(string text, out int skipped)
    {
        var bad = 0;
        var root = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("プロジェクトファイルの形式が正しくありません。");
        var p = new ProjectData
        {
            ProjectName = Str(root, "projectName"),
            StartDate = Str(root, "startDate"),
            TargetDate = Str(root, "targetDate"),
            Note = Str(root, "note"),
            Assignees = List<Assignee>(root, "assignees", ref bad),
            Tasks = List<TaskItem>(root, "tasks", ref bad),
            Milestones = List<Milestone>(root, "milestones", ref bad),
            Groups = List<Group>(root, "groups", ref bad),
        };
        if (root["holidaysDetailed"] is JsonArray detailed)
            p.Holidays = detailed.Select(n => Holiday(n)).Where(h => h is not null).Select(h => h!).ToList();
        else if (root["holidays"] is JsonArray plain)
            p.Holidays = plain.Select(n => Holiday(n)).Where(h => h is not null).Select(h => h!).ToList();
        Normalize(p);
        skipped = bad;
        return p;
    }

    private static string Str(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static List<T> List<T>(JsonObject o, string name, ref int skipped)
    {
        if (o[name] is not JsonArray a) return new();
        var list = new List<T>();
        foreach (var item in a)
        {
            if (item is null) continue;
            try { if (item.Deserialize<T>(Options) is { } v) list.Add(v); }
            catch (JsonException) { skipped++; }
        }
        return list;
    }

    private static Holiday? Holiday(JsonNode? n)
    {
        if (n is JsonValue v && v.TryGetValue<string>(out var s)) return new Holiday { Date = s };
        if (n is JsonObject o) return new Holiday { Date = Str(o, "date"), Label = Str(o, "label") };
        return null;
    }

    /// <summary>null や欠けた項目を、使える値に直す。</summary>
    public static void Normalize(ProjectData p)
    {
        foreach (var t in p.Tasks)
        {
            t.Name ??= "";
            t.Start ??= "";
            t.End ??= "";
            if (t.Days < 1) t.Days = 1;
            t.Progress = Math.Clamp(t.Progress, 0, 100);
            if (t.PredecessorId == "") t.PredecessorId = null;
            if (t.GroupId == "") t.GroupId = null;
        }
        foreach (var a in p.Assignees) { a.Label ??= ""; a.Color = string.IsNullOrEmpty(a.Color) ? "#888888" : a.Color; }
        foreach (var g in p.Groups) g.Name ??= "";
        // 空や重複の識別子は、付け直す(表示や再計算が、識別子で引くため)
        var ids = new HashSet<string>();
        foreach (var g in p.Groups) if (string.IsNullOrEmpty(g.Id) || !ids.Add(g.Id)) g.Id = Schedule.NewId("g");
        ids.Clear();
        foreach (var a in p.Assignees) if (string.IsNullOrEmpty(a.Id) || !ids.Add(a.Id)) a.Id = Schedule.NewId("a");
        ids.Clear();
        foreach (var t in p.Tasks) if (!string.IsNullOrEmpty(t.Uid) && !ids.Add(t.Uid)) t.Uid = null;
        foreach (var h in p.Holidays) { h.Date ??= ""; h.Label ??= ""; }
        foreach (var m in p.Milestones) { m.Date ??= ""; m.Label ??= ""; }
    }

    public static ProjectData Clone(ProjectData p) => Read(Write(p));
}

/// <summary>
/// アプリのデータフォルダ(Electron 版と同じ %APPDATA%\schedule_builder)の中の、設定・最近のファイル・テンプレート・前回の内容。
/// </summary>
public sealed class UserFiles
{
    public const int RecentMax = 8;
    private readonly string _dir;

    public UserFiles(string dir) { _dir = dir; }

    public string Dir => _dir;
    private string P(string name) => Path.Combine(_dir, name);

    private static T? ReadJson<T>(string file)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file, Encoding.UTF8), ProjectJson.Options); }
        catch (Exception) { return default; }
    }

    private static void WriteJson<T>(string file, T value) => AtomicFile.Write(file, JsonSerializer.Serialize(value, ProjectJson.Options));

    // ---- 前回の内容(自動保存) ----
    private bool _sessionBlocked, _templatesBlocked;

    /// <summary>読めないファイルを、別名で残す。残せなければ false。</summary>
    private static string? Keep(string file)
    {
        try
        {
            var copy = $"{file}.bad-{DateTime.Now:yyyyMMdd-HHmmssfff}";
            File.Copy(file, copy);
            return copy;
        }
        catch (Exception) { return null; }
    }

    public ProjectData? LoadLastSession() => LoadLastSession(out _);

    /// <param name="problem">読めなかった内容があるときの説明。ファイルが無いだけなら null。</param>
    public ProjectData? LoadLastSession(out string? problem)
    {
        problem = null;
        _sessionBlocked = false;
        var file = P("lastSession.json");
        if (!File.Exists(file)) return null;
        ProjectData? data = null;
        var skipped = 0;
        try { data = ProjectJson.Read(File.ReadAllText(file, Encoding.UTF8), out skipped); }
        catch (Exception) { }
        if (data is not null && skipped == 0) return data;

        var copy = Keep(file);
        _sessionBlocked = copy is null;
        problem = (data is null ? "前回の内容を読み込めませんでした。" : $"前回の内容のうち {skipped} 件を読み込めませんでした。")
            + (copy is null ? "\n元のファイルを守るため、自動保存を止めています。" : $"\n元のファイルは、次の場所に残しています:\n{copy}");
        return data;
    }

    public bool SaveLastSession(ProjectData p)
    {
        if (_sessionBlocked) return false;
        try { AtomicFile.Write(P("lastSession.json"), ProjectJson.Write(p)); return true; }
        catch (Exception) { return false; }
    }

    // ---- 最近使ったファイル ----
    public List<string> LoadRecent() => ReadJson<List<string>>(P("recentFiles.json")) ?? new();

    public void SaveRecent(List<string> list) => WriteJson(P("recentFiles.json"), list);

    public List<string> AddRecent(string path)
    {
        var list = LoadRecent();
        list = new[] { path }.Concat(list.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase))).Take(RecentMax).ToList();
        try { SaveRecent(list); } catch (Exception) { /* 履歴が書けなくても、本処理は止めない */ }
        return list;
    }

    public List<string> RemoveRecent(string path)
    {
        var list = LoadRecent().Where(p => p != path).ToList();
        try { SaveRecent(list); } catch (Exception) { }
        return list;
    }

    // ---- テンプレート ----
    public List<Template> LoadTemplates()
    {
        _templatesBlocked = false;
        var file = P("templates.json");
        var list = new List<Template>();
        if (!File.Exists(file)) return list;
        var bad = false;
        try
        {
            foreach (var node in (JsonArray)JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8))!)
            {
                try
                {
                    var t = node.Deserialize<Template>(ProjectJson.Options)!;
                    t.Name ??= ""; t.Tasks ??= new(); t.Groups ??= new();
                    t.Tasks.RemoveAll(x => x is null); t.Groups.RemoveAll(x => x is null);
                    foreach (var g in t.Groups) g.Id ??= "";
                    list.Add(t);
                }
                catch (Exception) { bad = true; }
            }
        }
        catch (Exception) { bad = true; }
        if (bad) _templatesBlocked = Keep(file) is null;
        return list;
    }

    public void SaveTemplates(List<Template> list)
    {
        if (_templatesBlocked) throw new IOException("読めないテンプレートがあり、退避もできないため、上書きしません。");
        WriteJson(P("templates.json"), list);
    }

    // ---- 画面の好み ----
    public UiSettings LoadUi() => ReadJson<UiSettings>(P("uiSettings.json")) ?? new();

    public void SaveUi(UiSettings s)
    {
        try { WriteJson(P("uiSettings.json"), s); } catch (Exception) { }
    }

    // ---- ウインドウの位置 ----
    public WindowState? LoadWindow()
    {
        var w = ReadJson<WindowState>(P("windowState.json"));
        return w is { Width: > 0, Height: > 0 } ? w : null;
    }

    public void SaveWindow(WindowState w)
    {
        try { WriteJson(P("windowState.json"), w); } catch (Exception) { }
    }
}
