using ScheduleBuilder.Core;

namespace ScheduleBuilder;

/// <summary>
/// 工程の表。1行が1工程で、グループは見出しの行になる。値の変更は <see cref="Edited"/> などで画面に伝え、
/// 表そのものはデータを書き換えない(元に戻す・再計算を、画面側にまとめるため)。
/// </summary>
internal sealed class TaskGrid : DataGridView
{
    private sealed record Option(string Id, string Label);

    public event Action<TaskItem, string, string>? Edited;      // 工程, 項目, 新しい値
    public event Action<TaskItem, string>? Command;              // up / down / dup / del
    public event Action<TaskItem, TaskItem>? Reordered;          // 動かす工程, 落とした先の工程
    public event Action<Group>? GroupToggled;

    private ProjectData _data = new();
    private Dictionary<string, string> _warnings = new();
    private Point _dragFrom;
    private TaskItem? _dragTask;
    private int _dropRow = -1;
    private bool _filling;

    public TaskGrid()
    {
        DoubleBuffered = true;
        AllowUserToAddRows = false; AllowUserToDeleteRows = false; AllowUserToResizeRows = false; AllowDrop = true;
        RowHeadersVisible = false; BorderStyle = BorderStyle.None; CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single; EnableHeadersVisualStyles = false;
        ColumnHeadersHeight = 30; ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        RowTemplate.Height = 30; SelectionMode = DataGridViewSelectionMode.CellSelect; MultiSelect = false;
        EditMode = DataGridViewEditMode.EditOnEnter; ShowCellToolTips = true;

        AddText("drag", "", 28, readOnly: true);
        AddText("name", "工程名", 220).AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        Columns["name"]!.MinimumWidth = 160;
        Combo("assigneeId", "担当", 130);
        AddText("days", "営業日", 60);
        AddText("start", "開始日", 112);
        AddText("end", "終了日", 112);
        AddText("progress", "進捗%", 58);
        Combo("predecessorId", "前工程", 140);
        Combo("groupId", "グループ", 120);
        AddText("color", "色", 40, readOnly: true);
        AddText("up", "", 28, readOnly: true);
        AddText("down", "", 28, readOnly: true);
        AddText("dup", "", 28, readOnly: true);
        AddText("del", "", 28, readOnly: true);
        // 日付の欄は、右端を空けて ▾ を残す(入力中も、カレンダーを開けるように)
        Columns["start"]!.DefaultCellStyle.Padding = Columns["end"]!.DefaultCellStyle.Padding = new Padding(0, 0, 18, 0);
        ApplyTheme();
    }

    private DataGridViewColumn AddText(string name, string header, int width, bool readOnly = false)
    {
        var c = new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width, ReadOnly = readOnly, SortMode = DataGridViewColumnSortMode.NotSortable, Resizable = DataGridViewTriState.False };
        if (name is "drag" or "color" or "up" or "down" or "dup" or "del") c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        Columns.Add(c);
        return c;
    }

    private void Combo(string name, string header, int width) =>
        Columns.Add(new DataGridViewComboBoxColumn
        {
            Name = name, HeaderText = header, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable,
            FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing,
            ValueMember = nameof(Option.Id), DisplayMember = nameof(Option.Label),
        });

    public void ApplyTheme()
    {
        BackgroundColor = Theme.Card;
        GridColor = Theme.Line;
        DefaultCellStyle.BackColor = Theme.Card;
        DefaultCellStyle.ForeColor = Theme.Ink;
        DefaultCellStyle.SelectionBackColor = Theme.Card;
        DefaultCellStyle.SelectionForeColor = Theme.Ink;
        ColumnHeadersDefaultCellStyle.BackColor = Theme.Page;
        ColumnHeadersDefaultCellStyle.ForeColor = Theme.Ink;
        ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Page;
        ColumnHeadersDefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
        Theme.NativeTheme(this);
        Invalidate(true);
    }

    /// <summary>表を作り直す。スクロールの位置は保つ。</summary>
    public void Fill(ProjectData data, IReadOnlyList<Entry> entries, Dictionary<string, string> warnings, bool showMove)
    {
        var top = RowCount > 0 ? FirstDisplayedScrollingRowIndex : -1;
        var current = CurrentCell is { } cc && Rows[cc.RowIndex].Tag is TaskItem ct ? (ct.Uid, cc.ColumnIndex) : (null, -1);
        _data = data;
        _warnings = warnings;
        _filling = true;
        CancelEdit();
        CurrentCell = null;
        Rows.Clear();
        Columns["up"]!.Visible = showMove;
        Columns["down"]!.Visible = showMove;

        var assignees = data.Assignees.Select(a => new Option(a.Id, a.Label)).Prepend(new Option("", "")).ToList();
        var groups = data.Groups.Select(g => new Option(g.Id, g.Name)).Prepend(new Option("", "(未所属)")).ToList();
        var target = Schedule.Parse(data.TargetDate);

        foreach (var e in entries)
        {
            var row = Rows[Rows.Add()];
            if (e.Group is { } g)
            {
                row.Tag = g;
                row.Height = 26;
                for (var i = 0; i < row.Cells.Count; i++)
                {
                    // 差し替えた古いセルは行から外れる(列番号が -1 になる)ので、番号で回す
                    if (row.Cells[i] is DataGridViewComboBoxCell) row.Cells[i] = new DataGridViewTextBoxCell();
                    row.Cells[i].ReadOnly = true;
                    row.Cells[i].Style.BackColor = row.Cells[i].Style.SelectionBackColor = Theme.Page;
                }
                continue;
            }
            var t = e.Task!;
            row.Tag = t;
            var preds = data.Tasks.Where((o, i) => i != e.TaskIndex && !Schedule.WouldCreateCycle(data, e.TaskIndex, o.Uid))
                .Select(o => new Option(o.Uid!, o.Name)).Prepend(new Option("", "なし")).ToList();
            Set(row, "assigneeId", assignees, t.AssigneeId);
            Set(row, "predecessorId", preds, t.PredecessorId);
            Set(row, "groupId", groups, t.GroupId);
            row.Cells["drag"].Value = "≡";
            row.Cells["name"].Value = t.Name;
            row.Cells["days"].Value = t.Days.ToString();
            row.Cells["start"].Value = t.Start;
            row.Cells["end"].Value = t.End;
            row.Cells["progress"].Value = t.Progress.ToString();
            row.Cells["up"].Value = "↑"; row.Cells["up"].ToolTipText = "上へ";
            row.Cells["down"].Value = "↓"; row.Cells["down"].ToolTipText = "下へ";
            row.Cells["dup"].Value = "⧉"; row.Cells["dup"].ToolTipText = "複製";
            row.Cells["del"].Value = "×"; row.Cells["del"].ToolTipText = "削除";
            if (target is { } dl && Schedule.Parse(t.End) is { } end && end > dl)
            {
                row.Cells["end"].Style.ForeColor = row.Cells["end"].Style.SelectionForeColor = Theme.Col(Theme.R.Danger);
                row.Cells["end"].Style.Font = new Font(Font, FontStyle.Bold);
            }
            if (t.AssigneeId is { } aid && warnings.TryGetValue(aid, out var w)) row.Cells["assigneeId"].ToolTipText = "⚠ " + w;
        }

        _filling = false;
        ClearSelection();
        if (top >= 0 && RowCount > 0) FirstDisplayedScrollingRowIndex = Math.Min(top, RowCount - 1);
        if (current.Item1 is { } uid && current.Item2 > 0 && Columns[current.Item2].Visible)
            foreach (DataGridViewRow r in Rows)
                if (r.Tag is TaskItem t && t.Uid == uid) { CurrentCell = r.Cells[current.Item2]; break; }
    }

    private static void Set(DataGridViewRow row, string col, List<Option> options, string? value)
    {
        var cell = (DataGridViewComboBoxCell)row.Cells[col];
        cell.DataSource = options;
        cell.ValueMember = nameof(Option.Id);
        cell.DisplayMember = nameof(Option.Label);
        cell.Value = options.Any(o => o.Id == (value ?? "")) ? value ?? "" : "";
    }

    protected override void OnDataError(bool displayErrorDialogIfNoHandler, DataGridViewDataErrorEventArgs e) => e.ThrowException = false;

    // 選んだ時点で反映する(コンボは、欄を移るまで確定しないため)
    protected override void OnCurrentCellDirtyStateChanged(EventArgs e)
    {
        base.OnCurrentCellDirtyStateChanged(e);
        if (IsCurrentCellDirty && CurrentCell is DataGridViewComboBoxCell) CommitEdit(DataGridViewDataErrorContexts.Commit);
    }

    protected override void OnCellValueChanged(DataGridViewCellEventArgs e)
    {
        base.OnCellValueChanged(e);
        if (_filling || e.RowIndex < 0 || e.ColumnIndex < 0 || Rows[e.RowIndex].Tag is not TaskItem t) return;
        var name = Columns[e.ColumnIndex].Name;
        Edited?.Invoke(t, name, Rows[e.RowIndex].Cells[e.ColumnIndex].Value?.ToString() ?? "");
    }

    protected override void OnEditingControlShowing(DataGridViewEditingControlShowingEventArgs e)
    {
        base.OnEditingControlShowing(e);
        e.Control!.BackColor = Theme.Input;
        e.Control.ForeColor = Theme.Ink;
        e.CellStyle!.BackColor = Theme.Input;
        e.CellStyle.ForeColor = Theme.Ink;
        Theme.NativeTheme(e.Control);
        EditingPanel.MouseDown -= PanelMouseDown;
        EditingPanel.MouseDown += PanelMouseDown;
        EditingPanel.Paint -= PanelPaint;
        EditingPanel.Paint += PanelPaint;
    }

    private void PanelPaint(object? sender, PaintEventArgs e)
    {
        if (CurrentCell is not { } c || !IsDateColumn(c.ColumnIndex) || sender is not Control p) return;
        TextRenderer.DrawText(e.Graphics, "▾", Font, new Rectangle(p.Width - 18, 0, 16, p.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
    }

    private void PanelMouseDown(object? sender, MouseEventArgs e)
    {
        if (CurrentCell is not { } c || !IsDateColumn(c.ColumnIndex) || sender is not Control p || e.X < p.Width - 20) return;
        if (Rows[c.RowIndex].Tag is not TaskItem t) return;
        var name = Columns[c.ColumnIndex].Name;
        var cell = GetCellDisplayRectangle(c.ColumnIndex, c.RowIndex, false);
        EndEdit();
        Popup.Calendar(this, new Point(cell.Left, cell.Bottom), name == "start" ? t.Start : t.End, v => Edited?.Invoke(t, name, v));
    }

    /// <summary>日付の欄の右端(カレンダーを開く場所)。</summary>
    private bool IsDateColumn(int col) => col >= 0 && Columns[col].Name is "start" or "end";

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex >= 0 && Rows[e.RowIndex].Tag is Group)
        {
            e.PaintBackground(e.CellBounds, false);
            e.Handled = true; // 見出しの文字は、行を塗り終えてから、横いっぱいに書く
            return;
        }
        base.OnCellPainting(e);
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || Rows[e.RowIndex].Tag is not TaskItem t) return;
        var name = Columns[e.ColumnIndex].Name;
        if (name == "color")
        {
            e.PaintBackground(e.CellBounds, false);
            var r = new Rectangle(e.CellBounds.X + 8, e.CellBounds.Y + 7, e.CellBounds.Width - 16, e.CellBounds.Height - 15);
            using var b = new SolidBrush(Popup.ParseColor(t.Color));
            e.Graphics!.FillRectangle(b, r);
            e.Handled = true;
        }
        else if (IsDateColumn(e.ColumnIndex))
        {
            e.Paint(e.CellBounds, DataGridViewPaintParts.All);
            TextRenderer.DrawText(e.Graphics!, "▾", Font, new Rectangle(e.CellBounds.Right - 18, e.CellBounds.Y, 16, e.CellBounds.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            e.Handled = true;
        }
        else if (Columns[e.ColumnIndex] is DataGridViewComboBoxColumn)
        {
            // 標準の▼ボタンは、ダークでも白いので、自分で描く
            e.Paint(e.CellBounds, DataGridViewPaintParts.All);
            TextRenderer.DrawText(e.Graphics!, "▾", Font, new Rectangle(e.CellBounds.Right - 18, e.CellBounds.Y, 16, e.CellBounds.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            if (name == "assigneeId" && t.AssigneeId is { } aid && _warnings.ContainsKey(aid))
            TextRenderer.DrawText(e.Graphics!, "⚠", Font, new Rectangle(e.CellBounds.Right - 36, e.CellBounds.Y, 18, e.CellBounds.Height), Color.FromArgb(0xD9, 0x8C, 0x00), TextFormatFlags.VerticalCenter);
            e.Handled = true;
        }
    }

    protected override void OnRowPostPaint(DataGridViewRowPostPaintEventArgs e)
    {
        base.OnRowPostPaint(e);
        if (Rows[e.RowIndex].Tag is Group g)
        {
            using var bold = new Font(Font, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, $"{(g.Collapsed ? "▶" : "▼")}  {g.Name}", bold,
                new Rectangle(e.RowBounds.X + 8, e.RowBounds.Y, e.RowBounds.Width - 8, e.RowBounds.Height), Theme.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        }
        if (e.RowIndex == _dropRow)
        {
            using var pen = new Pen(Theme.Accent, 2);
            e.Graphics.DrawLine(pen, e.RowBounds.Left, e.RowBounds.Top + 1, e.RowBounds.Right, e.RowBounds.Top + 1);
        }
    }

    protected override void OnCellMouseClick(DataGridViewCellMouseEventArgs e)
    {
        base.OnCellMouseClick(e);
        if (e.Button != MouseButtons.Left || e.RowIndex < 0 || e.ColumnIndex < 0) return;
        var tag = Rows[e.RowIndex].Tag;
        if (tag is Group g) { GroupToggled?.Invoke(g); return; }
        if (tag is not TaskItem t) return;
        var name = Columns[e.ColumnIndex].Name;
        var cell = GetCellDisplayRectangle(e.ColumnIndex, e.RowIndex, false);
        if (name is "up" or "down" or "dup" or "del") Command?.Invoke(t, name);
        else if (name == "color") Popup.Colors(this, new Point(cell.Left, cell.Bottom), t.Color ?? "#888888", c => Edited?.Invoke(t, "color", c));
        else if (IsDateColumn(e.ColumnIndex) && e.X >= cell.Width - 20)
        {
            EndEdit();
            Popup.Calendar(this, new Point(cell.Left, cell.Bottom), name == "start" ? t.Start : t.End, v => Edited?.Invoke(t, name, v));
        }
    }

    // ---- ドラッグ(≡)で並べ替え ----
    protected override void OnMouseDown(MouseEventArgs e)
    {
        var hit = HitTest(e.X, e.Y);
        _dragTask = e.Button == MouseButtons.Left && hit.RowIndex >= 0 && hit.ColumnIndex == 0 ? Rows[hit.RowIndex].Tag as TaskItem : null;
        _dragFrom = e.Location;
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragTask is null || e.Button != MouseButtons.Left) return;
        var size = SystemInformation.DragSize;
        if (Math.Abs(e.X - _dragFrom.X) < size.Width && Math.Abs(e.Y - _dragFrom.Y) < size.Height) return;
        DoDragDrop(_dragTask, DragDropEffects.Move);
        _dragTask = null;
        SetDropRow(-1);
    }

    private int RowAt(DragEventArgs e)
    {
        var p = PointToClient(new Point(e.X, e.Y));
        return HitTest(p.X, p.Y).RowIndex;
    }

    private void SetDropRow(int row)
    {
        if (_dropRow == row) return;
        _dropRow = row;
        Invalidate();
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        var row = RowAt(e);
        var ok = e.Data?.GetDataPresent(typeof(TaskItem)) == true && row >= 0 && Rows[row].Tag is TaskItem;
        e.Effect = ok ? DragDropEffects.Move : DragDropEffects.None;
        SetDropRow(ok ? row : -1);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        var row = RowAt(e);
        SetDropRow(-1);
        if (_dragTask is { } from && row >= 0 && Rows[row].Tag is TaskItem to && !ReferenceEquals(from, to)) Reordered?.Invoke(from, to);
    }
}
