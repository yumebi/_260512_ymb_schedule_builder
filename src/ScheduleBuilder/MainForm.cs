using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using ScheduleBuilder.Core;

namespace ScheduleBuilder;

internal sealed class MainForm : Form
{
    public const string UpdateRepo = "yumebi/_260512_ymb_schedule_builder";
    private const string AppName = "YMB Schedule Builder";
    private const int HistoryMax = 50;

    private readonly UserFiles _files;
    private readonly UiSettings _ui;
    private readonly HttpClient _http = new();
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 400 };

    private ProjectData _data = new();
    private string? _path;
    private readonly List<string> _undo = new();
    private readonly List<string> _redo = new();
    private string? _textBefore;
    private bool _renderPending, _loading, _loaded;

    private readonly MenuStrip _menu = new();
    private ToolStripMenuItem _recent = new();
    private readonly TextBox _name = new() { Width = 420, PlaceholderText = "プロジェクト名" };
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(16, 6, 0, 0) };
    private readonly Button _updateBadge = new() { AutoSize = true, Visible = false, Margin = new Padding(16, 0, 0, 0) };
    private readonly DateInput _startDate = new();
    private readonly DateInput _targetDate = new();
    private readonly ComboBox _zoom = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 56 };
    private readonly ComboBox _assigneeFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private readonly TextBox _search = new() { Width = 140, PlaceholderText = "工程名検索" };
    private readonly CheckBox _showMove = new() { Text = "並べ替えの矢印(↑↓)を表示", AutoSize = true, Margin = new Padding(8, 5, 0, 0) };
    private readonly TaskGrid _grid = new() { Dock = DockStyle.Fill };
    private readonly GanttView _gantt = new() { Dock = DockStyle.Fill };
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6 };
    private readonly TextBox _note = new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, PlaceholderText = "このスケジュールに関するメモ" };
    private List<string> _filterIds = new() { "" };
    private string _updateUrl = "";

    private static string AppVersion() =>
        typeof(MainForm).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    public MainForm(UserFiles files)
    {
        _files = files;
        _ui = files.LoadUi();
        Font = new Font("Yu Gothic UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1400, 900);
        MinimumSize = new Size(960, 600);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? Icon;
        Opacity = 0; // 組み立て中の途中の姿は見せない(読み込み中の窓を出している)

        BuildLayout();
        Theme.Apply(this);
        ApplyMenuTheme();
        RestoreWindow();

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _files.SaveLastSession(_data); };
        FormClosing += (_, _) =>
        {
            CommitEdits();
            _saveTimer.Stop();
            if (_loaded) _files.SaveLastSession(_data); // 読み込む前に閉じたときは、空で上書きしない
            SaveWindow();
        };

        Shown += async (_, _) =>
        {
            string? problem = null;
            try
            {
                Theme.NativeTheme(this);
                _split.Panel1MinSize = 120;
                _split.Panel2MinSize = 140;
                _split.SplitterDistance = Math.Clamp(_split.Height * 45 / 100, 120, Math.Max(120, _split.Height - 146));
                Load_(_files.LoadLastSession(out problem) ?? new ProjectData(), null);
                _saveTimer.Stop(); // 開いただけでは、書き直さない
                _loaded = true;
                Theme.NativeTheme(_grid); // 行が入って出てきたスクロールバーにも当てる
            }
            finally
            {
                // 途中で失敗しても、窓が透明のまま残らないようにする
                Opacity = 1;
                Splash.Stop();
            }
            if (problem is not null) Error(AppName, problem);
            await CheckUpdateAsync();
#if DEBUG
            if (Environment.GetEnvironmentVariable("YMB_SHOT") is { Length: > 0 } shot)
            {
                if (Environment.GetEnvironmentVariable("YMB_SHOT_TOGGLE") == "1") ToggleTheme();
                await Task.Delay(800);
                using var bmp = new Bitmap(Width, Height);
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
                Close();
            }
#endif
        };
    }

    // ---- 画面の組み立て ----
    private void BuildLayout()
    {
        BuildMenu();

        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 8, 12, 4), WrapContents = false };
        _name.Font = new Font("Yu Gothic UI", 12f, FontStyle.Bold);
        header.Controls.Add(_name);
        header.Controls.Add(_status);
        header.Controls.Add(new Label { Text = "v" + AppVersion(), AutoSize = true, Margin = new Padding(16, 7, 0, 0), ForeColor = Theme.Muted });
        Theme.Style(_updateBadge);
        _updateBadge.Click += (_, _) => OpenUpdatePage();
        header.Controls.Add(_updateBadge);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 2, 12, 8) };
        Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(8, 6, 2, 0) };
        Button B(string text, Action click, bool primary = false)
        {
            var b = Theme.Style(new Button { Text = text, AutoSize = true, MinimumSize = new Size(0, 30), Margin = new Padding(6, 0, 0, 0) }, primary);
            b.Click += (_, _) => click();
            return b;
        }
        // ラベルと入力欄は、折り返しで離れないように、ひとまとめにする
        void Pair(string label, Control input)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            p.Controls.Add(L(label));
            p.Controls.Add(input);
            bar.Controls.Add(p);
        }
        Pair("着手日", _startDate);
        Pair("デッドライン", _targetDate);
        bar.Controls.Add(B("日程を着手日から再計算", () => Mutate(() => Schedule.RecalcAll(_data))));
        bar.Controls.Add(B("担当マスタ…", EditAssignees));
        bar.Controls.Add(B("祝日設定…", EditHolidays));
        bar.Controls.Add(B("マイルストーン…", EditMilestones));
        bar.Controls.Add(B("グループ…", EditGroups));
        bar.Controls.Add(B("テンプレート…", Templates));
        _zoom.Items.AddRange(new object[] { "日", "週", "月" });
        _zoom.SelectedIndex = 0;
        Pair("表示", _zoom);
        _showMove.Checked = _ui.ShowMoveButtons;
        bar.Controls.Add(_showMove);
        Pair("担当フィルター", _assigneeFilter);
        Pair("検索", _search);
        bar.Controls.Add(B("＋ 工程を追加", AddTask, primary: true));

        var note = new Panel { Dock = DockStyle.Bottom, Height = 92, Padding = new Padding(12, 4, 12, 8) };
        note.Controls.Add(_note);
        note.Controls.Add(new Label { Text = "備考", Dock = DockStyle.Top, Height = 22 });

        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 0) };
        _split.BackColor = Theme.Gap;
        _split.Panel1.BackColor = _split.Panel2.BackColor = Theme.Card;
        _split.Panel1.Controls.Add(_grid);
        _split.Panel2.Controls.Add(_gantt);
        body.Controls.Add(_split);

        Controls.Add(body);
        Controls.Add(note);
        Controls.Add(bar);
        Controls.Add(header);
        Controls.Add(_menu);
        MainMenuStrip = _menu;

        _name.Enter += (_, _) => _textBefore = ProjectJson.Write(_data);
        _name.Leave += (_, _) => CommitText();
        _name.TextChanged += (_, _) => { if (!_loading) { _data.ProjectName = _name.Text; Autosave(); } };
        _note.Enter += (_, _) => _textBefore = ProjectJson.Write(_data);
        _note.Leave += (_, _) => CommitText();
        _note.TextChanged += (_, _) => { if (!_loading) { _data.Note = _note.Text.Replace("\r\n", "\n"); Autosave(); } };
        _startDate.ValueChanged += v => Mutate(() => { _data.StartDate = v; Schedule.RecalcAll(_data); });
        _targetDate.ValueChanged += v => Mutate(() => _data.TargetDate = v);
        _zoom.SelectedIndexChanged += (_, _) => _gantt.SetZoom(_zoom.SelectedIndex switch { 1 => "week", 2 => "month", _ => "day" });
        _showMove.CheckedChanged += (_, _) => { _ui.ShowMoveButtons = _showMove.Checked; _files.SaveUi(_ui); QueueRender(); };
        _assigneeFilter.SelectedIndexChanged += (_, _) => { if (!_loading) QueueRender(); };
        _search.TextChanged += (_, _) => QueueRender();

        _grid.Edited += OnEdited;
        _grid.Command += (t, cmd) => Deferred(() => OnCommand(t, cmd));
        _grid.Reordered += (from, to) => Deferred(() => Mutate(() =>
        {
            var at = _data.Tasks.IndexOf(to);
            _data.Tasks.Remove(from);
            _data.Tasks.Insert(Math.Min(at, _data.Tasks.Count), from);
        }));
        _grid.GroupToggled += g => Deferred(() => Mutate(() => g.Collapsed = !g.Collapsed));
        _gantt.GroupToggled += g => Deferred(() => Mutate(() => g.Collapsed = !g.Collapsed));
        _gantt.BarMoved += (t, s, e) => Mutate(() =>
        {
            t.Start = Schedule.Format(s);
            t.End = Schedule.Format(e);
            var days = Schedule.CalcBusinessDays(s, e, Schedule.HolidaySet(_data));
            t.Days = Math.Max(1, days);
        });
    }

    private void BuildMenu()
    {
        ToolStripMenuItem Item(string text, Action click, Keys keys = Keys.None)
        {
            var i = new ToolStripMenuItem(text) { ShortcutKeys = keys };
            i.Click += (_, _) => click();
            return i;
        }
        var file = new ToolStripMenuItem("ファイル(&F)");
        _recent = new ToolStripMenuItem("最近使ったファイル");
        _recent.DropDownItems.Add("（なし）");
        file.DropDownOpening += (_, _) => FillRecent();
        file.DropDownItems.AddRange(new ToolStripItem[]
        {
            Item("新規プロジェクト", NewProject, Keys.Control | Keys.N),
            Item("開く...", OpenProject, Keys.Control | Keys.O),
            _recent,
            new ToolStripSeparator(),
            Item("上書き保存", () => SaveProject(false), Keys.Control | Keys.S),
            Item("名前を付けて保存...", () => SaveProject(true), Keys.Control | Keys.Shift | Keys.S),
            new ToolStripSeparator(),
            Item("Excel出力...", ExportExcel, Keys.Control | Keys.E),
            Item("Excelから読み込み...", ImportExcel),
            new ToolStripSeparator(),
            Item("終了", Close),
        });
        var edit = new ToolStripMenuItem("編集(&E)");
        edit.DropDownItems.AddRange(new ToolStripItem[] { Item("元に戻す", Undo, Keys.Control | Keys.Z), Item("やり直し", Redo, Keys.Control | Keys.Y) });
        var view = new ToolStripMenuItem("表示(&V)");
        view.DropDownItems.Add(Item("ダークモード切替", ToggleTheme, Keys.Control | Keys.Shift | Keys.D));
        _menu.Items.AddRange(new ToolStripItem[] { file, edit, view });
    }

    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color MenuStripGradientBegin => Theme.Page;
        public override Color MenuStripGradientEnd => Theme.Page;
        public override Color ToolStripDropDownBackground => Theme.Card;
        public override Color ImageMarginGradientBegin => Theme.Card;
        public override Color ImageMarginGradientMiddle => Theme.Card;
        public override Color ImageMarginGradientEnd => Theme.Card;
        public override Color MenuBorder => Theme.Line;
        public override Color MenuItemBorder => Theme.Line;
        public override Color MenuItemSelected => Theme.Col(Theme.R.Hover);
        public override Color MenuItemSelectedGradientBegin => Theme.Col(Theme.R.Hover);
        public override Color MenuItemSelectedGradientEnd => Theme.Col(Theme.R.Hover);
        public override Color MenuItemPressedGradientBegin => Theme.Card;
        public override Color MenuItemPressedGradientEnd => Theme.Card;
        public override Color SeparatorDark => Theme.Line;
        public override Color SeparatorLight => Theme.Line;
    }

    private sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Ink : Theme.Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Ink;
            base.OnRenderArrow(e);
        }
    }

    private void ApplyMenuTheme()
    {
        _menu.Renderer = new MenuRenderer();
        _menu.BackColor = Theme.Page;
        _menu.ForeColor = Theme.Ink;
        _menu.Invalidate(true);
    }

    private void ToggleTheme()
    {
        var from = Theme.Dark;
        Theme.Dark = !from;
        _ui.Theme = Theme.Dark ? "dark" : "light";
        _files.SaveUi(_ui);
        SuspendLayout();
        Theme.Apply(this, from); // 画面を作り直さず、部品の色を、その場で付け替える
        ApplyMenuTheme();
        _split.BackColor = Theme.Gap;
        _split.Panel1.BackColor = _split.Panel2.BackColor = Theme.Card;
        _grid.ApplyTheme();
        ResumeLayout(true);
        Render();
    }

    // ---- 変更・描画・元に戻す ----
    /// <summary>データを書き換える。変化があれば「元に戻す」に積んで、描き直す。</summary>
    private void Mutate(Action change)
    {
        Change(change);
        Render();
    }

    /// <summary>データだけを、すぐに書き換える(表の操作中は、描き直しを後に回す)。</summary>
    private void Change(Action change)
    {
        var before = ProjectJson.Write(_data);
        change();
        Schedule.Refresh(_data);
        if (ProjectJson.Write(_data) == before) return;
        Push(before);
        Autosave();
    }

    /// <summary>入力途中の値を確定させる(保存・終了・元に戻すの前)。</summary>
    private void CommitEdits()
    {
        _grid.EndEdit();
        _startDate.Flush();
        _targetDate.Flush();
        CommitText();
    }

    /// <summary>文字の欄にカーソルを置いたまま差し替えた場合も、続きの入力を元に戻せるようにする。</summary>
    private void RearmText()
    {
        if (_name.Focused || _note.Focused) _textBefore = ProjectJson.Write(_data);
    }

    private void Push(string before)
    {
        _undo.Add(before);
        if (_undo.Count > HistoryMax) _undo.RemoveAt(0);
        _redo.Clear();
    }

    private void CommitText()
    {
        if (_textBefore is { } before && before != ProjectJson.Write(_data)) Push(before);
        _textBefore = null;
    }

    private void Undo() => Step(_undo, _redo);
    private void Redo() => Step(_redo, _undo);

    private void Step(List<string> from, List<string> to)
    {
        CommitEdits();
        if (from.Count == 0) return;
        to.Add(ProjectJson.Write(_data));
        _data = ProjectJson.Read(from[^1]);
        from.RemoveAt(from.Count - 1);
        Render();
        RearmText();
    }

    private void Autosave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>表の操作の途中で作り直すと壊れるので、次の順番に回す。</summary>
    private void Deferred(Action action) => BeginInvoke(action);

    private void QueueRender()
    {
        if (_renderPending || !IsHandleCreated) return;
        _renderPending = true;
        BeginInvoke(() => { _renderPending = false; Render(); });
    }

    private void Render()
    {
        Schedule.Refresh(_data);
        _loading = true;
        if (_name.Text != _data.ProjectName) _name.Text = _data.ProjectName;
        var note = _data.Note.Replace("\r\n", "\n").Replace("\n", "\r\n");
        if (_note.Text != note) _note.Text = note;
        _startDate.Value = _data.StartDate;
        _targetDate.Value = _data.TargetDate;
        var selected = _assigneeFilter.SelectedIndex > 0 && _assigneeFilter.SelectedIndex < _filterIds.Count ? _filterIds[_assigneeFilter.SelectedIndex] : "";
        _filterIds = _data.Assignees.Select(a => a.Id).Prepend("").ToList();
        _assigneeFilter.Items.Clear();
        _assigneeFilter.Items.Add("全員");
        _assigneeFilter.Items.AddRange(_data.Assignees.Select(a => (object)a.Label).ToArray());
        var index = Math.Max(0, _filterIds.IndexOf(selected));
        _assigneeFilter.SelectedIndex = index;
        _loading = false;

        var filterId = _filterIds[index];
        var query = _search.Text.Trim();
        var entries = Schedule.DisplayEntries(_data)
            .Where(e => e.Task is not { } t
                || ((filterId == "" || t.AssigneeId == filterId) && (query == "" || t.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))))
            .ToList();
        var warnings = Schedule.AssigneeOverlaps(_data);
        _grid.Fill(_data, entries, warnings, _ui.ShowMoveButtons);
        _gantt.SetData(_data, entries, warnings);
        RenderStatus();
        Autosave();
    }

    private void RenderStatus()
    {
        if (_data.Tasks.Count == 0 || Schedule.ForecastEnd(_data) is not { } end) { _status.Text = ""; return; }
        var over = Schedule.Parse(_data.TargetDate) is { } target && end > target;
        _status.Text = $"予測完了日: {end:yyyy/MM/dd} {(over ? "⚠ 納期オーバー" : "✓ オンスケジュール")} ／ 全体進捗: {Schedule.OverallProgress(_data)}%";
        _status.Font = new Font(Font, FontStyle.Bold);
        _status.ForeColor = over ? Theme.Col(Theme.R.Danger) : Theme.Ink;
    }

    // ---- 工程の操作 ----
    private void OnEdited(TaskItem t, string field, string value)
    {
        // 値はすぐに反映する(直後の保存や終了に間に合わせる)。表の作り直しは、後で
        if (field == "name")
        {
            if (t.Name == value) return;
            Change(() => t.Name = value);
        }
        else Change(() => Set(t, field, value));
        QueueRender();
    }

    private void Set(TaskItem t, string field, string value)
    {
        var hol = Schedule.HolidaySet(_data);
        void EndFromStart()
        {
            if (Schedule.Parse(t.Start) is { } s) t.End = Schedule.Format(Schedule.CalcEndDate(s, t.Days, hol));
        }
        switch (field)
        {
            case "days":
                t.Days = int.TryParse(value, out var days) ? Math.Clamp(days, 1, 9999) : 1;
                EndFromStart();
                break;
            case "start":
                if (ListEditDialog.Date(value) is not { Length: > 0 } start) return;
                t.Start = start;
                EndFromStart();
                break;
            case "end":
                if (ListEditDialog.Date(value) is not { Length: > 0 } end || Schedule.Parse(t.Start) is not { } from || Schedule.Parse(end) is not { } to || to < from) return;
                t.End = end;
                t.Days = Math.Max(1, Schedule.CalcBusinessDays(from, to, hol));
                break;
            case "assigneeId":
                t.AssigneeId = value;
                if (string.IsNullOrEmpty(t.Color)) t.Color = _data.Assignees.FirstOrDefault(a => a.Id == value)?.Color;
                break;
            case "progress":
                t.Progress = int.TryParse(value.TrimEnd('%', ' '), out var p) ? Math.Clamp(p, 0, 100) : 0;
                break;
            case "predecessorId":
                var pred = value == "" ? null : value;
                if (!Schedule.WouldCreateCycle(_data, _data.Tasks.IndexOf(t), pred)) t.PredecessorId = pred;
                break;
            case "groupId":
                t.GroupId = value == "" ? null : value;
                break;
            case "color":
                t.Color = value;
                break;
        }
    }

    private void OnCommand(TaskItem t, string command)
    {
        var i = _data.Tasks.IndexOf(t);
        if (i < 0) return;
        Mutate(() =>
        {
            switch (command)
            {
                case "up" when i > 0:
                    (_data.Tasks[i - 1], _data.Tasks[i]) = (_data.Tasks[i], _data.Tasks[i - 1]);
                    break;
                case "down" when i < _data.Tasks.Count - 1:
                    (_data.Tasks[i + 1], _data.Tasks[i]) = (_data.Tasks[i], _data.Tasks[i + 1]);
                    break;
                case "del":
                    _data.Tasks.RemoveAt(i);
                    foreach (var o in _data.Tasks.Where(o => o.PredecessorId == t.Uid)) o.PredecessorId = null;
                    break;
                case "dup":
                    // 複製元を前工程にして、直下に置く
                    _data.Tasks.Insert(i + 1, new TaskItem
                    {
                        Uid = Schedule.NewId("u"), Name = t.Name + " (コピー)", AssigneeId = t.AssigneeId, Days = t.Days, Start = t.Start, End = t.End,
                        Color = t.Color, Progress = t.Progress, GroupId = t.GroupId, PredecessorId = t.Uid,
                    });
                    break;
            }
        });
    }

    private void AddTask() => Mutate(() =>
    {
        var hol = Schedule.HolidaySet(_data);
        var from = _data.Tasks.LastOrDefault() is { } last && Schedule.Parse(last.End) is { } end
            ? end.AddDays(1)
            : Schedule.Parse(_data.StartDate) ?? DateTime.Today;
        var start = Schedule.NextBusinessDayOnOrAfter(from, hol);
        var a = _data.Assignees.FirstOrDefault();
        _data.Tasks.Add(new TaskItem
        {
            Name = "新規工程", AssigneeId = a?.Id ?? "", Days = 1, Start = Schedule.Format(start), End = Schedule.Format(start),
            Color = a?.Color ?? "#888888",
        });
    });

    // ---- マスタの編集 ----
    private void EditAssignees()
    {
        using var dlg = new ListEditDialog("担当マスタの編集", new[] { "担当名" }, _data.Assignees.Select(a => new[] { a.Label, a.Id }),
            "＋ 担当を追加", () => new[] { "新規担当", Schedule.NewId("a") });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var rows = dlg.Values().Where(v => v[0] != "").ToList();
        Mutate(() =>
        {
            var colors = _data.Assignees.ToDictionary(a => a.Id, a => a.Color);
            _data.Assignees = rows.Select(v => new Assignee { Id = v[1], Label = v[0], Color = colors.GetValueOrDefault(v[1], "#888888") }).ToList();
            var ids = _data.Assignees.Select(a => a.Id).ToHashSet();
            foreach (var t in _data.Tasks.Where(t => !ids.Contains(t.AssigneeId ?? ""))) t.AssigneeId = _data.Assignees.FirstOrDefault()?.Id ?? "";
        });
    }

    private string DefaultDate() => _data.StartDate != "" ? _data.StartDate : Schedule.Format(DateTime.Today);

    private void EditHolidays()
    {
        using var dlg = ListEditDialog.Holidays(_data.Holidays, DefaultDate(), _http);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var list = dlg.Values().Select(v => new Holiday { Date = ListEditDialog.Date(v[0]), Label = v[1] })
            .Where(h => h.Date != "").OrderBy(h => h.Date, StringComparer.Ordinal).ToList();
        Mutate(() =>
        {
            _data.Holidays = list;
            var hol = Schedule.HolidaySet(_data);
            foreach (var t in _data.Tasks)
                if (Schedule.Parse(t.Start) is { } s && t.End != "") t.End = Schedule.Format(Schedule.CalcEndDate(s, t.Days, hol));
        });
    }

    private void EditMilestones()
    {
        using var dlg = new ListEditDialog("マイルストーンの編集", new[] { "日付", "名称（任意）" }, _data.Milestones.Select(m => new[] { m.Date, m.Label, "" }),
            "＋ マイルストーンを追加", () => new[] { DefaultDate(), "", "" });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var list = dlg.Values().Select(v => new Milestone { Date = ListEditDialog.Date(v[0]), Label = v[1] })
            .Where(m => m.Date != "").OrderBy(m => m.Date, StringComparer.Ordinal).ToList();
        Mutate(() => _data.Milestones = list);
    }

    private void EditGroups()
    {
        using var dlg = new ListEditDialog("グループ（フェーズ）の編集", new[] { "グループ名" }, _data.Groups.Select(g => new[] { g.Name, g.Id }),
            "＋ グループを追加", () => new[] { "新規グループ", Schedule.NewId("g") });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var rows = dlg.Values().Where(v => v[0] != "").ToList();
        Mutate(() =>
        {
            var collapsed = _data.Groups.Where(g => g.Collapsed).Select(g => g.Id).ToHashSet();
            _data.Groups = rows.Select(v => new Group { Id = v[1], Name = v[0], Collapsed = collapsed.Contains(v[1]) }).ToList();
            var ids = _data.Groups.Select(g => g.Id).ToHashSet();
            foreach (var t in _data.Tasks.Where(t => t.GroupId is not null && !ids.Contains(t.GroupId))) t.GroupId = null;
        });
    }

    private void Templates()
    {
        using var dlg = new TemplateDialog(_files, name => new Template
        {
            Id = Schedule.NewId("t"),
            Name = name,
            Tasks = _data.Tasks.Select(t => new TemplateTask { Name = t.Name, AssigneeId = t.AssigneeId, Days = t.Days, Color = t.Color, GroupId = t.GroupId }).ToList(),
            Groups = _data.Groups.Select(g => new Group { Id = g.Id, Name = g.Name, Collapsed = g.Collapsed }).ToList(),
        });
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Selected is not { } tpl) return;
        Mutate(() =>
        {
            var groupIds = new Dictionary<string, string>();
            var groups = tpl.Groups.Select(g =>
            {
                var id = Schedule.NewId("g");
                groupIds[g.Id] = id;
                return new Group { Id = id, Name = g.Name, Collapsed = g.Collapsed };
            }).ToList();
            var tasks = tpl.Tasks.Select(t =>
            {
                var a = _data.Assignees.FirstOrDefault(x => x.Id == t.AssigneeId);
                return new TaskItem
                {
                    Name = string.IsNullOrEmpty(t.Name) ? "工程" : t.Name, AssigneeId = a?.Id ?? "", Days = Math.Max(1, t.Days),
                    Color = !string.IsNullOrEmpty(t.Color) ? t.Color : a?.Color ?? "#888888",
                    GroupId = t.GroupId is { } g && groupIds.TryGetValue(g, out var id) ? id : null,
                };
            }).ToList();
            if (dlg.Append) { _data.Tasks.AddRange(tasks); _data.Groups.AddRange(groups); }
            else { _data.Tasks = tasks; _data.Groups = groups; }
            Schedule.RecalcAll(_data);
        });
    }

    // ---- ファイル ----
    private void Load_(ProjectData data, string? path)
    {
        _grid.CancelEdit();
        _textBefore = null;
        _data = data;
        _path = path;
        _undo.Clear();
        _redo.Clear();
        _gantt.ResetScroll();
        Text = path is null ? $"{AppName} v{AppVersion()}" : $"{AppName} v{AppVersion()} - {Path.GetFileName(path)}";
        Render();
        RearmText();
    }

    private bool Confirm(string message, string title) =>
        MessageBox.Show(this, message, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;

    private void Error(string title, string message) => MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private void NewProject()
    {
        if (Confirm("現在の編集内容は破棄されます。新規プロジェクトを作成しますか？", "新規プロジェクト")) Load_(new ProjectData(), null);
    }

    private void OpenProject()
    {
        using var dlg = new OpenFileDialog { Title = "プロジェクトを開く", Filter = "Schedule Project|*.json;*.schedule" };
        if (dlg.ShowDialog(this) == DialogResult.OK) Open(dlg.FileName);
    }

    private void Open(string path)
    {
        try
        {
            var data = ProjectJson.Read(File.ReadAllText(path));
            Load_(data, path);
            _files.AddRecent(path);
        }
        catch (Exception e)
        {
            Error("読み込みエラー", $"ファイルを開けませんでした:\n{path}\n\n{e.Message}");
            if (e is FileNotFoundException or DirectoryNotFoundException) _files.RemoveRecent(path);
        }
    }

    private void FillRecent()
    {
        _recent.DropDownItems.Clear();
        var list = _files.LoadRecent();
        if (list.Count == 0)
        {
            _recent.DropDownItems.Add(new ToolStripMenuItem("（なし）") { Enabled = false });
            return;
        }
        foreach (var path in list)
        {
            var item = new ToolStripMenuItem(Path.GetFileName(path).Replace("&", "&&")) { ToolTipText = path };
            item.Click += (_, _) => Open(path);
            _recent.DropDownItems.Add(item);
        }
        _recent.DropDownItems.Add(new ToolStripSeparator());
        var clear = new ToolStripMenuItem("最近使ったファイルを消去");
        clear.Click += (_, _) =>
        {
            try { _files.SaveRecent(new()); }
            catch (Exception e) { Error(AppName, e.Message); }
        };
        _recent.DropDownItems.Add(clear);
    }

    private void SaveProject(bool saveAs)
    {
        CommitEdits();
        var path = saveAs ? null : _path;
        if (path is null)
        {
            using var dlg = new SaveFileDialog { Title = "名前を付けて保存", Filter = "Schedule Project|*.json", FileName = _path is null ? "schedule.json" : Path.GetFileName(_path) };
            if (_path is not null) dlg.InitialDirectory = Path.GetDirectoryName(_path);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            path = dlg.FileName;
        }
        try
        {
            AtomicFile.Write(path, ProjectJson.Write(_data));
            _path = path;
            Text = $"{AppName} v{AppVersion()} - {Path.GetFileName(path)}";
            _files.AddRecent(path);
        }
        catch (Exception e) { Error("保存エラー", e.Message); }
    }

    private static string SafeName(string name) =>
        string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim() is { Length: > 0 } s ? s : "schedule";

    private void ExportExcel()
    {
        CommitEdits();
        using var option = new ExportDialog();
        if (option.ShowDialog(this) != DialogResult.OK) return;
        using var dlg = new SaveFileDialog { Title = "Excelとして出力", Filter = "Excel Workbook|*.xlsx", FileName = SafeName(_data.ProjectName) + ".xlsx" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        UseWaitCursor = true;
        try
        {
            if (ExcelIo.Export(dlg.FileName, _data, option.Vertical) is > 0 and var cut)
                Error("Excel出力", $"期間が長いため、日付の欄は先頭の {ExcelIo.MaxDays} 日分までを出力しました（{cut} 日分は省略）。");
        }
        catch (Exception e) { Error("Excel出力エラー", e.Message); }
        finally { UseWaitCursor = false; }
    }

    private void ImportExcel()
    {
        if (!Confirm("現在の工程を置き換えます。よろしいですか？", "Excelから読み込み")) return;
        using var dlg = new OpenFileDialog { Title = "Excelから読み込み", Filter = "Excel Workbook|*.xlsx" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        ExcelIo.ImportResult result;
        try { result = ExcelIo.Import(dlg.FileName, _data.Assignees); }
        catch (Exception e) { Error("Excel読み込みエラー", e.Message); return; }
        Mutate(() =>
        {
            _data.Assignees = result.Assignees;
            foreach (var t in result.Tasks) t.Color = result.Assignees.FirstOrDefault(a => a.Id == t.AssigneeId)?.Color ?? "#888888";
            _data.Tasks = result.Tasks;
            Schedule.RecalcAll(_data);
        });
    }

    // ---- ウインドウの位置 ----
    private void RestoreWindow()
    {
        StartPosition = FormStartPosition.CenterScreen;
        if (_files.LoadWindow() is not { } w) return;
        var rect = new Rectangle(w.X, w.Y, Math.Max(w.Width, MinimumSize.Width), Math.Max(w.Height, MinimumSize.Height));
        // タイトルバーがつかめない位置(モニタを外した等)なら、いちばん近い画面の中へ戻す
        var strip = new Rectangle(rect.X, rect.Y, rect.Width, 40);
        if (!Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, strip) is { Width: >= 160, Height: >= 30 }))
        {
            var area = Screen.FromRectangle(rect).WorkingArea;
            rect.Width = Math.Min(rect.Width, area.Width);
            rect.Height = Math.Min(rect.Height, area.Height);
            rect.X = Math.Clamp(rect.X, area.Left, area.Right - rect.Width);
            rect.Y = Math.Clamp(rect.Y, area.Top, area.Bottom - rect.Height);
        }
        StartPosition = FormStartPosition.Manual;
        Bounds = rect;
        if (w.IsMaximized) WindowState = FormWindowState.Maximized;
    }

    private void SaveWindow()
    {
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _files.SaveWindow(new Core.WindowState { X = b.X, Y = b.Y, Width = b.Width, Height = b.Height, IsMaximized = WindowState == FormWindowState.Maximized });
    }

    // ---- 更新の確認 ----
    private async Task CheckUpdateAsync()
    {
        var latest = await UpdateCheck.FetchLatestAsync(UpdateRepo, _http);
        if (IsDisposed || latest is null || latest.Url == "" || !UpdateCheck.IsNewer(latest.Version, AppVersion())) return;
        _updateUrl = latest.Url;
        _updateBadge.Text = $"新しい版 v{latest.Version}";
        _updateBadge.Visible = true;
    }

    private void OpenUpdatePage()
    {
        if (!UpdateCheck.IsAllowedUrl(_updateUrl, UpdateRepo)) return;
        try { Process.Start(new ProcessStartInfo(_updateUrl) { UseShellExecute = true }); }
        catch (Exception e) { Error(AppName, e.Message); }
    }

    // ---- 二重起動のとき、先に開いている窓を前面に出す ----
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);

    public static void ActivateExisting()
    {
        using var me = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName(me.ProcessName))
        {
            using (p)
            {
                if (p.Id == me.Id || p.MainWindowHandle == IntPtr.Zero) continue;
                if (IsIconic(p.MainWindowHandle)) ShowWindowAsync(p.MainWindowHandle, 9);
                SetForegroundWindow(p.MainWindowHandle);
                return;
            }
        }
    }
}
