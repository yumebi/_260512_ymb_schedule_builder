using System.Drawing.Drawing2D;

namespace ScheduleBuilder;

/// <summary>起動中(と、テーマの切り替え中)に出す、読み込み中の小さな窓。別のスレッドで動かすので、動き続ける。</summary>
internal static class Splash
{
    private static Thread? _thread;
    private static Form? _form;

    public static void Start(bool dark)
    {
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            var f = new SplashForm(dark);
            _form = f;
            f.Shown += (_, _) => ready.Set();
            Application.Run(f);
        })
        { IsBackground = true, Name = "Splash" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(2000); // 窓が出てから、重い処理に進む
    }

    public static void Stop()
    {
        var f = _form;
        _form = null;
        try { if (f is { IsHandleCreated: true }) f.BeginInvoke(new Action(f.Close)); }
        catch (Exception) { /* すでに閉じている */ }
        _thread?.Join(1000);
        _thread = null;
    }
}

internal sealed class SplashForm : Form
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private readonly bool _dark;
    private int _tick;

    public SplashForm(bool dark)
    {
        _dark = dark;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        ClientSize = new Size(340, 130);
        BackColor = dark ? Color.FromArgb(0x2A, 0x2E, 0x37) : Color.White;
        _timer.Tick += (_, _) => { _tick++; Invalidate(new Rectangle(0, 100, Width, 12)); };
        _timer.Start();
#if DEBUG
        // 見た目の確認用: 指定があれば、少し待ってから、画像に書き出す
        if (Environment.GetEnvironmentVariable("YMB_SPLASH_SHOT") is { Length: > 0 } shot)
            Shown += async (_, _) =>
            {
                await Task.Delay(400);
                using var bmp = new Bitmap(Width, Height);
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
            };
#endif
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var ink = _dark ? Color.FromArgb(0xE6, 0xE8, 0xEC) : Color.FromArgb(0x1F, 0x24, 0x30);
        var muted = _dark ? Color.FromArgb(0x9A, 0xA0, 0xAB) : Color.FromArgb(0x66, 0x6B, 0x75);
        var line = _dark ? Color.FromArgb(0x45, 0x4A, 0x57) : Color.FromArgb(0xDD, 0xE0, 0xE6);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (var pen = new Pen(line)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        using (var red = new SolidBrush(Color.FromArgb(0xC3, 0x00, 0x2F))) e.Graphics.FillRectangle(red, 0, 0, Width, 3);
        using (var f1 = new Font("Yu Gothic UI", 15f, FontStyle.Bold))
        using (var b1 = new SolidBrush(ink)) e.Graphics.DrawString("YMB Schedule Builder", f1, b1, 28, 26);
        using (var f2 = new Font("Yu Gothic UI", 9.5f))
        using (var b2 = new SolidBrush(muted)) e.Graphics.DrawString("読み込み中…", f2, b2, 30, 68);

        // 動く帯(読み込みが続いていることを示す)
        var track = new Rectangle(30, 104, Width - 60, 4);
        using (var tb = new SolidBrush(line)) e.Graphics.FillRectangle(tb, track);
        var w = 90;
        var x = track.Left + (_tick * 6) % (track.Width + w) - w;
        var seg = Rectangle.Intersect(new Rectangle(x, track.Top, w, track.Height), track);
        if (seg.Width > 0)
            using (var ab = new SolidBrush(Color.FromArgb(0xC3, 0x00, 0x2F))) e.Graphics.FillRectangle(ab, seg);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
