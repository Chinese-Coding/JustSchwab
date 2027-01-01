using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using JustSchwab.Data;
using JustSchwab.Migrations;
using JustSchwab.Services;
using JustSchwab.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace JustSchwab;

/// <summary>
/// 程序入口。锁定账本后初始化日志和全局异常处理，再启动桌面应用。
/// </summary>
internal class Program(Func<MainWindow> createWindow, ILogger<Program> logger, SettingsService settings) : Application
{
    // 限制单文件大小，保留近一个月的排障记录。
    private const int MaxFileBytes = 5 * 1024 * 1024;
    private const int RetentionDays = 30;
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
        using var services = BuildServices(FileName, AppFolders.Logs);
        var startupLogger = services.GetRequiredService<ILogger<Program>>();
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnTaskException;
        try
        {
            startupLogger.LogInformation("启动 {Version}", typeof(Program).Assembly.GetName().Version);
            AppBuilder.Configure(() => new Program(services.GetRequiredService<MainWindow>, startupLogger,
                    services.GetRequiredService<SettingsService>()))
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime(args);

            startupLogger.LogInformation("退出");
        }
        catch (Exception e)
        {
            startupLogger.LogFailure("程序异常退出", e);
            throw;
        }
        finally
        {
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
            TaskScheduler.UnobservedTaskException -= OnTaskException;
        }

        return;

        void OnUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
            startupLogger.LogFailure("未处理的异常", e.ExceptionObject as Exception ?? new Exception());

        void OnTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
            startupLogger.LogFailure("后台任务异常", e.Exception);
    }

    /// <summary>注册应用服务，在创建主窗口时打开账本并检查格式。</summary>
    internal static ServiceProvider BuildServices(string file, string logs)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddSerilog(CreateLogger(logs), dispose: true));
        services.AddSingleton(provider => new Store(file, provider.GetRequiredService<ILogger<Store>>()));
        services.AddSingleton<QuoteUpdate>();
        services.AddSingleton<HistoryFill>();
        services.AddSingleton(provider =>
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
            var error = MigrationRunner.Run(folder, provider.GetRequiredService<ILogger<Program>>());
            return new SettingsService(folder, error);
        });
        services.AddSingleton<AutomaticBackup>();
        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider();
    }

    /// <summary>写日志失败由 Serilog 内部处理，不会影响记账。</summary>
    internal static Serilog.Core.Logger CreateLogger(string folder)
    {
        return new LoggerConfiguration()
            .WriteTo.File(
                Path.Combine(folder, "justschwab-.log"),
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} {Level:u4} {Message:lj}{NewLine}",
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: MaxFileBytes,
                rollOnFileSizeLimit: true,
                // 默认最多保留 31 个文件，按大小分出的文件会挤掉旧日期，所以只按时间清理。
                retainedFileCountLimit: null,
                retainedFileTimeLimit: TimeSpan.FromDays(RetentionDays)
            )
            .CreateLogger();
    }


    /// <summary>加载应用主题与样式。</summary>
    public override void Initialize()
    {
        Styles.Add(MainWindow.CreateAppTheme());
        RequestedThemeVariant = MainWindow.GetStartupTheme(settings.Current.Appearance.Theme);
    }

    /// <summary>在桌面生命周期中创建主窗口。</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            try
            {
                life.MainWindow = createWindow();
            }
            catch (InvalidDataException e)
            {
                logger.LogFailure("账本格式不兼容", e);
                life.MainWindow = AppFolders.CreateIncompatibleLedgerWindow(FileName, logger);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
