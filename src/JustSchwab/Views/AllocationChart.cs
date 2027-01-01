using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using JustSchwab.Models;
using JustSchwab.Services;

namespace JustSchwab.Views;

/// <summary>期末资产占比饼图。</summary>
internal partial class MainWindow
{
    private const double PieSize = 180;

    // 避开红和绿：界面里这两种颜色只表示盈亏。数量与 Valuation.MaxAllocationSlices 一致。
    private static readonly string[] SliceColors =
        ["#2A78D6", "#EDA100", "#7B61C9", "#E87BA4", "#0F9FB5", "#EB6834", "#8C6D55", "#8592A6"];

    /// <summary>左边饼图，右边图例。估值不完整时只显示原因。</summary>
    private static Control CreateAllocationChart(decimal? accountValue, decimal cash, List<HoldingRow> holdings)
    {
        if (accountValue == null)
        {
            return CreateChartNote("估值不完整，暂不显示饼图。");
        }

        var slices = Valuation.BuildAllocationSlices(cash, holdings);
        if (slices.Count == 0)
        {
            return CreateChartNote("没有可画的正值资产。");
        }

        var pie = new Panel { Width = PieSize, Height = PieSize };
        var legend = new StackPanel { Spacing = 6, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        // 从 12 点方向开始顺时针画。
        var start = -90d;
        for (var i = 0; i < slices.Count; i++)
        {
            var slice = slices[i];
            var color = new SolidColorBrush(Color.Parse(SliceColors[i]));
            var sweep = (double)slice.Share * 360;
            // 只有一块时画整圆，360 度的扇形画不出来。
            Shape shape = slices.Count == 1
                ? new Ellipse()
                : new Sector { StartAngle = start, SweepAngle = sweep };
            shape.Width = shape.Height = PieSize;
            shape.Fill = color;
            ToolTip.SetTip(shape, $"{slice.Name}   {FormatAmount(slice.Value)}   {slice.Share:P2}");
            pie.Children.Add(shape);
            start += sweep;

            var line = CreateTextRow(slice.Name, slice.Share.ToString("P2"), Ink);
            var swatch = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                Background = color,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            DockPanel.SetDock(swatch, Avalonia.Controls.Dock.Left);
            line.Children.Insert(0, swatch);
            legend.Children.Add(line);
        }

        var chart = new DockPanel { Name = "AllocationChart", Margin = new Thickness(0, 12) };
        pie.Margin = new Thickness(0, 0, 24, 0);
        DockPanel.SetDock(pie, Avalonia.Controls.Dock.Left);
        chart.Children.Add(pie);
        chart.Children.Add(legend);
        if (cash >= 0 && holdings.TrueForAll(h => h.Value >= 0))
        {
            return chart;
        }

        // 有负值时，图中的分母和下表的期末估值不同。
        return new StackPanel
        {
            Children = { chart, CreateChartNote("饼图不含负现金和空头市值，占比与下表不同。") }
        };
    }

    /// <summary>饼图位置的说明文字。</summary>
    private static TextBlock CreateChartNote(string text)
    {
        var note = CreateLabel(text, 12);
        note.Foreground = Muted;
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 6);
        return note;
    }
}
