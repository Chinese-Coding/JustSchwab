using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace JustSchwab.Views;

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
        Accent = new();

    private static void Palette(bool dark)
    {
        Set(Ink, "#14263B", "#EDF3FC");
        Set(Green, "#006D62", "#62DFC5");
        Set(Muted, "#536882", "#A3B4CA");
        Set(Canvas, "#F3F6FA", "#0C131F");
        Set(Surface, "#FFFFFF", "#151F2F");
        Set(Edge, "#E1E8F0", "#29394C");
        Set(Tint, "#DEF5EF", "#143D3E");
        Set(Hover, "#F1FAF8", "#1A3040");
        Set(Loss, "#B13650", "#FF8997");
        Set(Accent, "#007767", "#087568");
        return;

        void Set(SolidColorBrush b, string light, string night)
        {
            b.Color = Color.Parse(dark ? night : light);
        }
    }

    private static readonly string ThemePath = Path.Combine(Program.Root, "appearance.txt");
    private static readonly ThemeVariant[] Modes = [ThemeVariant.Default, ThemeVariant.Light, ThemeVariant.Dark];

    public static ThemeVariant StartupTheme()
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

    private ComboBox ThemePicker()
    {
        var picker = new ComboBox
        {
            ItemsSource = new[] { "跟随系统", "浅色模式", "深色模式" },
            SelectedIndex = Array.IndexOf(Modes, Application.Current!.RequestedThemeVariant),
            Width = 116,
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
            Application.Current!.RequestedThemeVariant = theme;
            try
            {
                File.WriteAllText(ThemePath, theme.Key.ToString());
            }
            catch (Exception e)
            {
                await Message("已切换，无法保存偏好", e.Message);
            }
        };
        return picker;
    }

    private static Border Card(Control child, double radius = 14)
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

    private static Control Mark()
    {
        var bars = Line();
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
