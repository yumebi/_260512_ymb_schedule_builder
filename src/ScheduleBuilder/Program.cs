using ScheduleBuilder.Core;

namespace ScheduleBuilder;

internal static class Program
{
    private const string DataDirEnv = "YMB_SCHEDULE_DATA_DIR";

    [STAThread]
    private static void Main()
    {
        // Electron 版と同じフォルダ(前回の内容・最近のファイル・テンプレートを、そのまま引き継ぐ)
        var dir = Environment.GetEnvironmentVariable(DataDirEnv) is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "schedule_builder");
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dir)))[..16];
        using var mutex = new Mutex(true, $@"Local\YmbScheduleBuilder-{key}", out var first);
        if (!first) { MainForm.ActivateExisting(); return; }

        ApplicationConfiguration.Initialize();
        var files = new UserFiles(dir);
        Theme.Dark = files.LoadUi().Theme == "dark";
        Splash.Start(Theme.Dark);
        try { Application.Run(new MainForm(files)); }
        finally { Splash.Stop(); }
    }
}
