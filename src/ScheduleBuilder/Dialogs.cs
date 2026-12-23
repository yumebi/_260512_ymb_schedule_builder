using System.Text.Json;
using ScheduleBuilder.Core;

namespace ScheduleBuilder;

/// <summary>ダイアログの共通部分(下に OK / キャンセル)。</summary>
internal abstract class DialogBase : Form
{
    protected readonly FlowLayoutPanel Footer = new() { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };

    protected DialogBase(string title, int width, int height)
    {
        Text = title;
        Font = new Font("Yu Gothic UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(width, height);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false; ShowIcon = false;
        Load += (_, _) => Theme.Apply(this);
    }

    protected static Button Btn(string text, DialogResult result = DialogResult.None, bool primary = false) =>
        Theme.Style(new Button { Text = text, AutoSize = true, MinimumSize = new Size(88, 30), DialogResult = result }, primary);

    protected void OkCancel(string okText = "OK")
    {
        var ok = Btn(okText, DialogResult.OK, primary: true);
        var cancel = Btn("キャンセル", DialogResult.Cancel);
        Footer.Controls.Add(cancel);
        Footer.Controls.Add(ok);
        AcceptButton = ok; CancelButton = cancel;
        Controls.Add(Footer);
    }
}

/// <summary>担当・祝日・マイルストーン・グループの一覧を編集する表。</summary>
internal sealed class ListEditDialog : DialogBase
{
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, RowHeadersVisible = false, BorderStyle = BorderStyle.None,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EnableHeadersVisualStyles = false,
        AllowUserToResizeRows = false, EditMode = DataGridViewEditMode.EditOnEnter,
    };

    /// <param name="columns">見出し</param>
    /// <param name="rows">各行の値。最後の要素は、画面に出さない識別子</param>
    public ListEditDialog(string title, string[] columns, IEnumerable<string[]> rows, string addText, Func<string[]> newRow, Control? top = null)
        : base(title, 520, 460)
    {
        foreach (var c in columns)
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = c, SortMode = DataGridViewColumnSortMode.NotSortable, FillWeight = c == "日付" ? 60 : 100 });
        _grid.Columns.Add(new DataGridViewButtonColumn { Name = "del", HeaderText = "", Text = "×", UseColumnTextForButtonValue = true, Width = 36, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, FlatStyle = FlatStyle.Flat });
        foreach (var r in rows) Add(r);
        _grid.CellContentClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "del") { _grid.EndEdit(); _grid.Rows.RemoveAt(e.RowIndex); }
        };
        _grid.DataError += (_, e) => e.ThrowException = false;

        var add = Btn(addText);
        add.Dock = DockStyle.Bottom;
        add.Click += (_, _) =>
        {
            Add(newRow());
            _grid.CurrentCell = _grid.Rows[^1].Cells[0];
            _grid.BeginEdit(true);
        };
        Controls.Add(_grid);
        Controls.Add(add);
        if (top is not null) { top.Dock = DockStyle.Top; Controls.Add(top); }
        OkCancel();
        Load += (_, _) =>
        {
            _grid.BackgroundColor = Theme.Card; _grid.GridColor = Theme.Line;
            _grid.DefaultCellStyle.BackColor = _grid.DefaultCellStyle.SelectionBackColor = Theme.Card;
            _grid.DefaultCellStyle.ForeColor = _grid.DefaultCellStyle.SelectionForeColor = Theme.Ink;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Page;
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Ink;
            _grid.EditingControlShowing += (_, ev) => { ev.Control.BackColor = Theme.Input; ev.Control.ForeColor = Theme.Ink; };
        };
    }

    public void Add(string[] values)
    {
        var i = _grid.Rows.Add(values.Take(_grid.ColumnCount - 1).Cast<object>().ToArray());
        _grid.Rows[i].Tag = values[^1];
    }

    /// <summary>いまの内容。各行の最後の要素は識別子。</summary>
    public List<string[]> Values()
    {
        _grid.EndEdit();
        return _grid.Rows.Cast<DataGridViewRow>()
            .Select(r => Enumerable.Range(0, _grid.ColumnCount - 1).Select(i => r.Cells[i].Value?.ToString()?.Trim() ?? "").Append(r.Tag as string ?? "").ToArray())
            .ToList();
    }

    /// <summary>日付として読める値は yyyy-MM-dd にする。読めなければ空。</summary>
    public static string Date(string s) => Schedule.TryUserDate(s, out var v) ? v : "";

    // 日付を書き間違えた行は、黙って消さずに、直してもらう
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (DialogResult != DialogResult.OK || _grid.Columns[0].HeaderText != "日付") return;
        _grid.EndEdit();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            var date = row.Cells[0].Value?.ToString()?.Trim() ?? "";
            var label = row.Cells[1].Value?.ToString()?.Trim() ?? "";
            if (Date(date) != "" || (date == "" && label == "")) continue;
            e.Cancel = true;
            _grid.CurrentCell = row.Cells[0];
            MessageBox.Show(this, $"日付を読み取れません: 「{date}」\n2026-04-01 の形で入力してください。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
    }

    /// <summary>祝日の自動取得(holidays-jp)の帯を付けた、祝日の編集。</summary>
    public static ListEditDialog Holidays(IEnumerable<Holiday> current, string defaultDate, HttpClient http)
    {
        var year = DateTime.Today.Year;
        var bar = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(6) };
        var from = new NumericUpDown { Minimum = 1955, Maximum = 2100, Value = year, Width = 70 };
        var to = new NumericUpDown { Minimum = 1955, Maximum = 2100, Value = year + 2, Width = 70 };
        var fetch = Btn("日本の祝日を自動取得");
        var status = new Label { AutoSize = true, Margin = new Padding(6, 8, 0, 0) };
        bar.Controls.AddRange(new Control[] { new Label { Text = "取得範囲", AutoSize = true, Margin = new Padding(0, 8, 4, 0) }, from, new Label { Text = "〜", AutoSize = true, Margin = new Padding(2, 8, 2, 0) }, to, fetch, status });

        var dlg = new ListEditDialog("祝日・休暇の編集", new[] { "日付", "名称（任意）" },
            current.Select(h => new[] { h.Date, h.Label, "" }), "＋ 祝日を追加", () => new[] { defaultDate, "", "" }, bar);

        fetch.Click += async (_, _) =>
        {
            fetch.Enabled = false;
            status.Text = "取得中…";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var json = await http.GetStringAsync("https://holidays-jp.github.io/api/v1/date.json", cts.Token);
                if (dlg.IsDisposed) return;
                var list = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
                var have = dlg.Values().Select(v => v[0]).ToHashSet();
                var added = 0;
                foreach (var (date, label) in list.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    if (Schedule.Parse(date) is not { } d || d.Year < from.Value || d.Year > to.Value || !have.Add(date)) continue;
                    dlg.Add(new[] { date, label, "" });
                    added++;
                }
                status.Text = $"取得完了: 新規追加 {added} 件";
            }
            catch (Exception e)
            {
                if (!dlg.IsDisposed) status.Text = "取得失敗: " + e.Message;
            }
            finally
            {
                if (!dlg.IsDisposed) fetch.Enabled = true;
            }
        };
        return dlg;
    }
}

/// <summary>テンプレートの保存・適用・削除。</summary>
internal sealed class TemplateDialog : DialogBase
{
    private readonly UserFiles _files;
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly RadioButton _replace = new() { Text = "現在の工程を全置換", Checked = true, AutoSize = true };
    private List<Template> _templates = new();

    public Template? Selected { get; private set; }
    public bool Append => !_replace.Checked;

    public TemplateDialog(UserFiles files, Func<string, Template> build) : base("テンプレート", 520, 420)
    {
        _files = files;
        var name = new TextBox { Width = 280, PlaceholderText = "テンプレート名" };
        var save = Btn("現在の工程を保存");
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
        top.Controls.Add(name); top.Controls.Add(save);
        var mode = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 0, 8, 4) };
        mode.Controls.Add(new Label { Text = "適用方法:", AutoSize = true, Margin = new Padding(0, 4, 8, 0) });
        mode.Controls.Add(_replace);
        mode.Controls.Add(new RadioButton { Text = "末尾に追加", AutoSize = true });

        save.Click += (_, _) =>
        {
            if (name.Text.Trim() == "") { name.Focus(); return; }
            _templates.Add(build(name.Text.Trim()));
            Save();
            name.Text = "";
        };
        var apply = Btn("適用", primary: true);
        var delete = Btn("削除");
        var close = Btn("閉じる", DialogResult.Cancel);
        apply.Click += (_, _) => Apply();
        _list.DoubleClick += (_, _) => Apply();
        delete.Click += (_, _) =>
        {
            var i = _list.SelectedIndex;
            if (i < 0 || MessageBox.Show(this, $"テンプレート「{_templates[i].Name}」を削除しますか？", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            _templates.RemoveAt(i);
            Save();
        };
        Footer.Controls.Add(close); Footer.Controls.Add(delete); Footer.Controls.Add(apply);
        CancelButton = close;

        Controls.Add(_list);
        Controls.Add(mode);
        Controls.Add(top);
        Controls.Add(Footer);
        _templates = files.LoadTemplates();
        Show_();
    }

    private void Apply()
    {
        if (_list.SelectedIndex < 0) return;
        Selected = _templates[_list.SelectedIndex];
        DialogResult = DialogResult.OK;
    }

    private void Save()
    {
        try { _files.SaveTemplates(_templates); }
        catch (Exception e) { MessageBox.Show(this, "テンプレートを保存できませんでした。\n" + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        Show_();
    }

    private void Show_()
    {
        _list.Items.Clear();
        foreach (var t in _templates) _list.Items.Add($"{t.Name}（{t.Tasks.Count}件）");
    }
}

/// <summary>Excel の出力方向の選択。</summary>
internal sealed class ExportDialog : DialogBase
{
    private readonly ComboBox _combo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Location = new Point(16, 40) };

    public bool Vertical => _combo.SelectedIndex == 1;

    public ExportDialog() : base("Excel出力", 340, 150)
    {
        FormBorderStyle = FormBorderStyle.FixedDialog;
        _combo.Items.AddRange(new object[] { "横方向（日付を列に展開）", "縦方向（日付を行に展開）" });
        _combo.SelectedIndex = 0;
        Controls.Add(new Label { Text = "出力方向を選択してください。", AutoSize = true, Location = new Point(14, 14) });
        Controls.Add(_combo);
        OkCancel("出力");
    }
}
