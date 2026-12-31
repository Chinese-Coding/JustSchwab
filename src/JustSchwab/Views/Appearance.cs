using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using JustSchwab.Services;
using Microsoft.Extensions.Logging;

namespace JustSchwab.Views;

/// <summary>主窗口外观和主题偏好。</summary>
internal partial class MainWindow
{
    // Shared brushes update both the ledger and any open dialogs.
    private static readonly SolidColorBrush Ink = new(),
        Green = new(),
        Muted = new(),
        Canvas = new(),
        Surface = new(),
        Edge = new(),
        Tint = new(),
        Loss = new(),
        Hover = new(),
        Link = new(),
        Accent = new();

    /// <summary>
    /// 按浅色/深色设置各画刷的颜色。
    /// </summary>
    private static void ApplyPalette(bool dark)
    {
        Set(Ink, "#14263B", "#EDF3FC");
        Set(Green, "#006D62", "#62DFC5");
        Set(Muted, "#536882", "#A3B4CA");
        Set(Canvas, "#F3F6FA", "#0C131F");
        Set(Surface, "#FFFFFF", "#151F2F");
        Set(Edge, "#E1E8F0", "#29394C");
        Set(Tint, "#E3EDFD", "#1D3252");
        Set(Hover, "#F0F5FD", "#1B283C");
        // Green and Loss mean profit and loss only; anything clickable uses the blue family.
        Set(Link, "#1D5BC4", "#8AB6FF");
        Set(Loss, "#B13650", "#FF8997");
        Set(Accent, AccentLight, AccentDark);
        return;

        void Set(SolidColorBrush b, string light, string night)
        {
            b.Color = Color.Parse(dark ? night : light);
        }
    }

    private const string AccentLight = "#2463D1", AccentDark = "#2F6FDB";

    /// <summary>
    /// Fluent 主题，只改强调色。
    /// </summary>
    public static FluentTheme CreateAppTheme()
    {
        return new FluentTheme
        {
            Palettes =
            {
                [ThemeVariant.Light] = new ColorPaletteResources { Accent = Color.Parse(AccentLight) },
                [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse(AccentDark) }
            }
        };
    }

    /// <summary>
    /// Applied to the main window and every dialog so that inputs and buttons look the same everywhere.
    /// </summary>
    private static void Decorate(Window window)
    {
        window.Background = Canvas;
        var r = window.Resources;
        foreach (var control in new[] { "TextControl", "ComboBox" })
        {
            r[control + "BorderBrush"] = Edge;
            r[control + "BorderBrushPointerOver"] = Muted;
            r[control + "Background"] = Surface;
            r[control + "BackgroundPointerOver"] = Surface;
        }

        r["TextControlBackgroundFocused"] = Surface;
        r["TextControlBorderBrushFocused"] = Link;
        foreach (var part in new[] { "ExpanderHeader", "ExpanderContent" })
        {
            r[part + "Background"] = Surface;
            r[part + "BorderBrush"] = Edge;
        }

        // Fluent repaints buttons grey on hover and press; keep each button's own colors instead.
        foreach (var (state, opacity) in new[] { (":pointerover", .8), (":pressed", .65), (":disabled", .4) })
        {
            window.Styles.Add(new Style(x => x.OfType<Button>().Class(state).Template().OfType<ContentPresenter>())
            {
                Setters =
                {
                    Keep(ContentPresenter.BackgroundProperty, BackgroundProperty),
                    Keep(ContentPresenter.ForegroundProperty, ForegroundProperty),
                    Keep(ContentPresenter.BorderBrushProperty, BorderBrushProperty),
                    new Setter(OpacityProperty, opacity)
                }
            });
        }

        return;

        static Setter Keep(AvaloniaProperty target, AvaloniaProperty source)
        {
            return new Setter(target, new TemplateBinding(source));
        }
    }

    private static readonly string ThemePath = Path.Combine(Program.Root, "appearance.txt");
    private static readonly ThemeVariant[] Modes = [ThemeVariant.Default, ThemeVariant.Light, ThemeVariant.Dark];

    /// <summary>
    /// 读取上次保存的外观选择，读不到就跟随系统。
    /// </summary>
    public static ThemeVariant GetStartupTheme()
    {
        try
        {
            var saved = File.ReadAllText(ThemePath).Trim();
            return Modes.FirstOrDefault(m => m.Key.ToString() == saved) ?? ThemeVariant.Default;
        }
        catch (IOException)
        {
            return ThemeVariant.Default;
        }
        catch (UnauthorizedAccessException)
        {
            return ThemeVariant.Default;
        }
    }

    /// <summary>
    /// 底部的外观下拉框，选择后立即生效并保存。
    /// </summary>
    private ComboBox CreateThemePicker()
    {
        var picker = new ComboBox
        {
            ItemsSource = new[] { "跟随系统", "浅色模式", "深色模式" },
            SelectedIndex = Array.IndexOf(Modes, Application.Current!.RequestedThemeVariant),
            Width = 116,
            FontSize = 12,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        ToolTip.SetTip(picker, "外观 · WSL 下可手动选择深色或浅色");
        picker.SelectionChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0)
            {
                return;
            }

            var theme = Modes[picker.SelectedIndex];
            Application.Current.RequestedThemeVariant = theme;
            try
            {
                await File.WriteAllTextAsync(ThemePath, theme.Key.ToString());
                _logger.LogInformation("外观偏好已保存：{Theme}", theme.Key);
            }
            catch (Exception e)
            {
                _logger.LogFailure("无法保存外观偏好", e);
                await ShowMessageAsync("已切换，无法保存偏好", e.Message);
            }
        };
        return picker;
    }

    /// <summary>
    /// 圆角卡片容器。
    /// </summary>
    private static Border CreateCard(Control child, double radius = 14)
    {
        return new Border
        {
            Child = child,
            Background = Surface,
            CornerRadius = new CornerRadius(radius),
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };
    }

    /// <summary>
    /// 标题栏左侧的三根柱子图标。
    /// </summary>
    private static Control CreateMark()
    {
        var bars = CreateRowPanel();
        bars.Spacing = 3;
        foreach (var height in new[] { 9, 16, 23 })
        {
            bars.Children.Add(new Border
            {
                Background = Brushes.White,
                Width = 5,
                Height = height,
                CornerRadius = new CornerRadius(2),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom
            });
        }

        return new Border
            { Background = Accent, CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 9), Child = bars };
    }
}
