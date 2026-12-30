using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using JustSchwab.Data;
using JustSchwab.Services;
using JustSchwab.Views;

namespace JustSchwab;

/// <summary>
/// 程序入口。启动顺序：确定数据目录 → 开日志、挂全局异常处理 → （Linux 首次运行时）自动导入 → 打开主窗口。
/// </summary>
internal class Program : Application
{
    public static readonly string Root = GetDataDirectory();

    /// <summary>
    /// 账本所在目录。非 Windows 下从程序位置向上找 JustSchwab.slnx，找到就用解决方案里的 data/，
    /// 这样开发版和发布版共用一份账本；否则用系统的本地应用数据目录。
    /// </summary>
    private static string GetDataDirectory()
    {
        if (!OperatingSystem.IsWindows())
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "JustSchwab.slnx")))
                {
                    return Path.Combine(dir.FullName, "data");
                }
            }
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustSchwab");
    }

    private static readonly string FileName = Path.Combine(Root, "JustSchwab.sqlite");

    /// <summary>独占账本旁的锁文件。进程退出后系统释放锁，文件可以保留。</summary>
    internal static FileStream LockLedger(string path)
    {
        return File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>初始化日志和账本，启动桌面应用。</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        Directory.CreateDirectory(Root);
        FileStream ledgerLock;
        try
        {
            ledgerLock = LockLedger(FileName);
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"无法锁定账本，请检查 JustSchwab 是否已运行。{e.Message}");
            Environment.ExitCode = 1;
            return;
        }

        using var instance = ledgerLock;
        Log.Start(Root);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error("未处理的异常", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject.ToString()));
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error("后台任务异常", e.Exception);
        Log.Information("启动 " + typeof(Program).Assembly.GetName().Version);
        // 还没有账本，且数据目录里恰好有一个嘉信导出的 CSV 时，直接导入它。
        // new Book(rows) 只用来校验：流水自相矛盾时会抛异常，避免写入坏数据。
        if (!OperatingSystem.IsWindows() && !File.Exists(FileName))
        {
            var files = Directory.GetFiles(Root, "*_Transactions_*.csv");
            if (files.Length == 1)
            {
                var rows = TradeImporter.ReadFromFile(files[0]);
                _ = new Book(rows);
                using var db = new Store(FileName);
                db.Save(rows);
                Log.Information($"自动导入成功：{rows.Count} 笔");
            }
        }

        // --init：只做上面的初始化，不打开界面。
        if (args.Contains("--init"))
        {
            return;
        }

        try
        {
            AppBuilder.Configure<Program>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
            Log.Information("退出");
        }
        catch (Exception e)
        {
            Log.Error("程序异常退出", e);
            throw;
        }
        finally
        {
            Log.Close();
        }
    }

    /// <summary>加载应用主题与样式。</summary>
    public override void Initialize()
    {
        Styles.Add(MainWindow.CreateAppTheme());
        RequestedThemeVariant = MainWindow.GetStartupTheme();
    }

    /// <summary>在桌面生命周期中创建主窗口。</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            try
            {
                life.MainWindow = new MainWindow(new Store(FileName));
            }
            catch (InvalidDataException e)
            {
                Log.Error("账本格式不兼容", e);
                life.MainWindow = AppFolders.CreateIncompatibleLedgerWindow(FileName);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
