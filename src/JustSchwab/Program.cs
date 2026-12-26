using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using JustSchwab.Data;
using JustSchwab.Models;
using JustSchwab.Services;
using JustSchwab.Views;

namespace JustSchwab;

internal class Program : Application
{
    public static readonly string Root = DataDirectory();

    private static string DataDirectory()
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

    [STAThread]
    private static void Main(string[] args)
    {
        Directory.CreateDirectory(Root);
        if (!OperatingSystem.IsWindows() && !File.Exists(FileName))
        {
            var files = Directory.GetFiles(Root, "*_Transactions_*.csv");
            if (files.Length == 1)
            {
                var rows = Trade.Read(files[0]);
                _ = new Book(rows);
                using var db = new Store(FileName);
                db.Save([], rows);
            }
        }

        if (args.Contains("--init"))
        {
            return;
        }

        AppBuilder.Configure<Program>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = MainWindow.StartupTheme();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            life.MainWindow = new MainWindow(new Store(FileName));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
