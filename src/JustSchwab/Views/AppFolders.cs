using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using JustSchwab.Services;
using Microsoft.Extensions.Logging;

namespace JustSchwab.Views;

/// <summary>主窗口和旧账本提示共用的目录入口。</summary>
internal static class AppFolders
{
    public const string LedgerLabel = "打开账本文件夹";
    public const string LogsLabel = "打开日志文件夹";
    public static string Logs => Path.Combine(Program.Root, "logs");

    /// <summary>交给系统文件管理器打开目录。失败时提供可手动打开的路径。</summary>
    public static async Task OpenAsync(Window window, string path, ILogger logger)
    {
        try
        {
            if (await window.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path)))
            {
                return;
            }
        }
        catch (Exception e)
        {
            logger.LogFailure("打开文件夹失败", e);
        }

        throw new IOException("无法启动文件管理器，请手动打开：\n" + path);
    }

    /// <summary>旧库无法进入主窗口时仍可定位账本与日志。</summary>
    public static Window CreateIncompatibleLedgerWindow(string file, ILogger logger)
    {
        var window = new Window
        {
            Title = "账本格式不兼容",
            Width = 500,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var error = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        window.Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = "现有账本未改动", FontSize = 20, FontWeight = FontWeight.SemiBold },
                new SelectableTextBlock { Text = file, TextWrapping = TextWrapping.Wrap },
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "请先确认有完整的交易 CSV。打开账本文件夹，关闭程序后移走旧账本，再启动程序并导入交易。" +
                           "手记、分类、报价、历史收盘价和操作记录不会随 CSV 恢复。"
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children =
                    {
                        FolderButton(LedgerLabel, Path.GetDirectoryName(file)!),
                        FolderButton(LogsLabel, Logs)
                    }
                },
                error
            }
        };
        return window;

        Button FolderButton(string label, string path)
        {
            var button = new Button { Content = label };
            button.Click += async (_, _) =>
            {
                error.IsVisible = false;
                try
                {
                    await OpenAsync(window, path, logger);
                }
                catch (IOException e)
                {
                    error.Text = e.Message;
                    error.IsVisible = true;
                }
            };
            return button;
        }
    }
}
