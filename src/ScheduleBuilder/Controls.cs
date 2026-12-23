using ScheduleBuilder.Core;

namespace ScheduleBuilder;

/// <summary>部品の下に出す小窓(カレンダー・色の選択)。</summary>
internal static class Popup
{
    private static ToolStripDropDown Host(Control content)
    {
        var host = new ToolStripControlHost(content) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = content.Size };
        var drop = new ToolStripDropDown { Padding = new Padding(1), BackColor = Theme.Line };
        drop.Items.Add(host);
        drop.Closed += (_, _) => drop.BeginInvoke(drop.Dispose);
        return drop;
    }

    public static void Calendar(Control owner, Point at, string current, Action<string> picked)
    {
        var cal = new MonthCalendar { MaxSelectionCount = 1 };
        if (Schedule.Parse(current) is { } d && d >= cal.MinDate && d <= cal.MaxDate) cal.SetDate(d);
        cal.CreateControl();
        var drop = Host(cal);
        cal.DateSelected += (_, e) => { drop.Close(); picked(Schedule.Format(e.Start)); };
        drop.Show(owner, at);
    }

    private static readonly string[] Presets =
    {
        "#ef4444", "#f97316", "#f59e0b", "#eab308", "#84cc16", "#22c55e",
        "#10b981", "#14b8a6", "#06b6d4", "#0ea5e9", "#3b82f6", "#6366f1",
        "#8b5cf6", "#a855f7", "#ec4899", "#f43f5e", "#64748b", "#334155",
    };

    public static void Colors(Control owner, Point at, string current, Action<string> picked)
    {
        var flow = new FlowLayoutPanel { Size = new Size(176, 116), Padding = new Padding(4), BackColor = Theme.Card };
        var drop = Host(flow);
        void Pick(string c) { drop.Close(); picked(c); }
        foreach (var hex in Presets)
        {
            var b = new Button { Size = new Size(24, 24), Margin = new Padding(2), BackColor = ParseColor(hex), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderSize = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            b.FlatAppearance.BorderColor = Theme.Ink;
            b.Click += (_, _) => Pick(hex);
            flow.Controls.Add(b);
        }
        var more = Theme.Style(new Button { Text = "その他の色...", Size = new Size(164, 26), Margin = new Padding(2) });
        more.Click += (_, _) =>
        {
            drop.Close();
            using var dlg = new ColorDialog { Color = ParseColor(current), FullOpen = true };
            if (dlg.ShowDialog(owner.FindForm()) == DialogResult.OK)
                picked($"#{dlg.Color.R:x2}{dlg.Color.G:x2}{dlg.Color.B:x2}");
        };
        flow.Controls.Add(more);
        drop.Show(owner, at);
    }

    public static Color ParseColor(string? hex)
    {
        try { return string.IsNullOrEmpty(hex) ? Color.FromArgb(0x88, 0x88, 0x88) : ColorTranslator.FromHtml(hex); }
        catch (Exception) { return Color.FromArgb(0x88, 0x88, 0x88); }
    }
}

/// <summary>日付の入力欄(yyyy-MM-dd を直接入力するか、▾ のカレンダーから選ぶ)。</summary>
internal sealed class DateInput : FlowLayoutPanel
{
    private readonly TextBox _text = new() { Width = 90, PlaceholderText = "年-月-日", Margin = new Padding(0, 2, 0, 0) };
    private string _value = "";

    public event Action<string>? ValueChanged;

    public DateInput()
    {
        AutoSize = true; WrapContents = false; Margin = Padding.Empty;
        var pick = Theme.Style(new Button { Text = "▾", Width = 24, Height = 26, Margin = new Padding(2, 1, 0, 0), TabStop = false });
        pick.Click += (_, _) => Popup.Calendar(pick, new Point(0, pick.Height), _value, Commit);
        _text.Leave += (_, _) => Flush();
        _text.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Flush(); } };
        Controls.Add(_text);
        Controls.Add(pick);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Value
    {
        get => _value;
        set { _value = value; _text.Text = value; }
    }

    /// <summary>入力中の文字を確定させる。日付として読めなければ、元に戻す。</summary>
    public void Flush()
    {
        var t = _text.Text.Trim();
        if (t == _value) return;
        if (t == "") Commit("");
        else if (Schedule.TryUserDate(t, out var v)) Commit(v);
        else _text.Text = _value;
    }

    private void Commit(string v)
    {
        if (v == _value) { _text.Text = v; return; }
        Value = v;
        ValueChanged?.Invoke(v);
    }
}
