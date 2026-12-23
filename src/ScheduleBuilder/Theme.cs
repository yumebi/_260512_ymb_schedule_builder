using System.Runtime.InteropServices;

namespace ScheduleBuilder;

/// <summary>
/// 色(ライト/ダーク)。切り替えは、画面を作り直さず、部品の色をその場で付け替える(数十ミリ秒で終わる)。
/// 色は「役割」ごとに、ライトとダークの値を持つ。付け替えは、「いまの色 → 切り替え先の色」の対応で行う。
/// </summary>
internal static class Theme
{
    public static readonly Color Accent = Color.FromArgb(0xC3, 0x00, 0x2F);
    public static readonly Color AccentHover = Color.FromArgb(0xA3, 0x00, 0x27);

    public static bool Dark { get; set; }

    /// <summary>色の役割。表(Pal)の並びと、同じ順にする。</summary>
    public enum R { Muted, Ink, Line, Hover, Page, Card, Gap, BtnBg, BtnBorder, BtnHover, Danger, Input }

    // (ライト, ダーク)。入力欄(Input)以外は、ライト同士・ダーク同士で重ならないこと(色の付け替えに使うため)
    private static readonly (int L, int D)[] Pal =
    {
        (0x666B75, 0x9AA0AB), // Muted   薄い文字
        (0x1F2430, 0xE6E8EC), // Ink     文字
        (0xDDE0E6, 0x454A57), // Line    線
        (0xECEEF2, 0x3A3F4B), // Hover
        (0xF5F6F8, 0x1E2026), // Page    画面の背景
        (0xFFFFFF, 0x2A2E37), // Card    カード
        (0xE6E8ED, 0x14161A), // Gap     仕切り
        (0xE3E6EC, 0x3E4452), // BtnBg   ボタン(背景から、はっきり見分けられる色)
        (0xB4BAC6, 0x6A7283), // BtnBorder
        (0xD2D6DF, 0x50586A), // BtnHover
        (0xB3261E, 0xFF8A80), // Danger  削除など
        (0xFFFFFF, 0x1B1D23), // Input   入力欄
    };

    public static Color Col(R r, bool? dark = null) =>
        Color.FromArgb(unchecked((int)0xFF000000) | ((dark ?? Dark) ? Pal[(int)r].D : Pal[(int)r].L));

    public static Color Muted => Col(R.Muted);
    public static Color Ink => Col(R.Ink);
    public static Color Line => Col(R.Line);
    public static Color Page => Col(R.Page);
    public static Color Card => Col(R.Card);
    public static Color Gap => Col(R.Gap);
    public static Color Input => Col(R.Input);

    /// <summary>枠の薄い、平らなボタンにする。マウスを乗せると、色が変わる。</summary>
    public static Button Style(Button b, bool primary = false)
    {
        b.FlatStyle = FlatStyle.Flat; b.UseVisualStyleBackColor = false; b.Cursor = Cursors.Hand;
        b.BackColor = Col(R.BtnBg); b.ForeColor = Ink;
        b.FlatAppearance.BorderColor = Col(R.BtnBorder); b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = Col(R.BtnHover); b.FlatAppearance.MouseDownBackColor = Col(R.BtnBorder);
        if (primary)
        {
            b.BackColor = Accent; b.ForeColor = Color.White; b.Font = new Font(b.Font, FontStyle.Bold); b.FlatAppearance.BorderColor = Accent;
            b.FlatAppearance.MouseOverBackColor = AccentHover; b.FlatAppearance.MouseDownBackColor = AccentHover;
        }
        return b;
    }

    private static bool IsInput(Control c) => c is TextBox or ComboBox or ListBox or ListView or NumericUpDown;

    /// <summary>
    /// 画面(ダイアログ)ができたときの色づけ。fromDark が null なら、最初の色づけ。
    /// 値があれば、その状態から、いまの状態へ、色を付け替える。
    /// </summary>
    public static void Apply(Control root, bool? fromDark = null)
    {
        var map = new Dictionary<int, Color>();
        if (fromDark is { } from)
        {
            foreach (var r in Enum.GetValues<R>())
                if (r != R.Input) map[Col(r, from).ToArgb()] = Col(r);
        }
        else if (root is Form)
        {
            root.BackColor = Page;
            root.ForeColor = Ink;
        }
        Recolor(root, map);
        NativeTheme(root);
        root.Invalidate(true);
    }

    private static void Recolor(Control c, Dictionary<int, Color> map)
    {
        Color M(Color x) => map.TryGetValue(x.ToArgb(), out var y) ? y : x;
        if (c is Button { FlatStyle: not FlatStyle.Flat } plain && map.Count == 0) Style(plain);
        if (c is Button && c.BackColor == Accent) return; // 赤いボタン(白い文字)は、どちらの色でも同じ
        if (IsInput(c))
        {
            c.BackColor = Input;
            c.ForeColor = Ink;
        }
        else
        {
            var bg = M(c.BackColor); if (bg != c.BackColor) c.BackColor = bg;
            var fg = M(c.ForeColor); if (fg != c.ForeColor) c.ForeColor = fg;
        }
        if (c is Button { FlatStyle: FlatStyle.Flat } b)
        {
            b.FlatAppearance.BorderColor = M(b.FlatAppearance.BorderColor);
            b.FlatAppearance.MouseOverBackColor = M(b.FlatAppearance.MouseOverBackColor);
            b.FlatAppearance.MouseDownBackColor = M(b.FlatAppearance.MouseDownBackColor);
        }
        foreach (Control child in c.Controls) Recolor(child, map);
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hWnd, string? subAppName, string? subIdList);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);

    /// <summary>スクロールバー、入力欄、ドロップダウン、タイトルバーを、ダーク/ライトの見た目にする。</summary>
    public static void NativeTheme(Control c)
    {
        if (c.IsHandleCreated)
        {
            if (c is TextBox or ComboBox or NumericUpDown) SetWindowTheme(c.Handle, Dark ? "DarkMode_CFD" : null, null);
            else if (c is ListBox or ListView or ScrollBar or ScrollableControl { AutoScroll: true }) SetWindowTheme(c.Handle, Dark ? "DarkMode_Explorer" : null, null);
            if (c is Form f)
            {
                var v = Dark ? 1 : 0;
                _ = DwmSetWindowAttribute(f.Handle, 20, ref v, sizeof(int)); // 20 = タイトルバーをダークにする
            }
        }
        foreach (Control child in c.Controls) NativeTheme(child);
    }
}

/// <summary>ボタンを押したときに、押された部品を見える位置へ、勝手にスクロールしない欄(キー操作の移動は、そのまま)。</summary>
internal sealed class QuietFlowPanel : FlowLayoutPanel
{
    protected override Point ScrollToControl(Control activeControl) =>
        activeControl is Button ? DisplayRectangle.Location : base.ScrollToControl(activeControl);
}
