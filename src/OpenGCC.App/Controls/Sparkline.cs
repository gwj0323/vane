using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace OpenGCC.App.Controls;

/// <summary>
/// 最近一段时间的数值走势折线（类似任务管理器的小图）。
/// 固定保留最近 Capacity 个采样点，按 Minimum/Maximum 缩放；Maximum 可随数据自动扩展。
/// </summary>
public sealed class Sparkline : Grid
{
    private readonly Queue<double> _values = new();
    private readonly Polyline _line = new() { StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
    private readonly Polygon _area = new();
    private Color _color = Color.FromArgb(255, 255, 100, 0);

    /// <summary>保留的采样点数（遥测 1.5s 一次，80 点约 2 分钟）。</summary>
    public int Capacity { get; set; } = 80;
    public double Minimum { get; set; }
    public double Maximum { get; set; } = 100;
    /// <summary>数据超过 Maximum 时自动放大量程。</summary>
    public bool AutoExpand { get; set; }

    public Sparkline()
    {
        Children.Add(_area);
        Children.Add(_line);
        SizeChanged += (_, _) => Redraw();
        ApplyColor();
    }

    public Color LineColor
    {
        get => _color;
        set { _color = value; ApplyColor(); }
    }

    public void Push(double value)
    {
        if (double.IsNaN(value)) return;
        _values.Enqueue(value);
        while (_values.Count > Capacity) _values.Dequeue();
        Redraw();
    }

    public void Clear()
    {
        _values.Clear();
        Redraw();
    }

    private void ApplyColor()
    {
        _line.Stroke = new SolidColorBrush(_color);
        var fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fill.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x40, _color.R, _color.G, _color.B), Offset = 0 });
        fill.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x00, _color.R, _color.G, _color.B), Offset = 1 });
        _area.Fill = fill;
    }

    private void Redraw()
    {
        _line.Points.Clear();
        _area.Points.Clear();
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0 || _values.Count < 2) return;

        var max = Maximum;
        if (AutoExpand)
        {
            var dataMax = _values.Max();
            if (dataMax > max) max = dataMax * 1.1;
        }
        var range = Math.Max(1e-6, max - Minimum);

        // 右对齐：最新点在最右侧，历史不足时左侧留空
        var step = w / (Capacity - 1);
        var x = w - step * (_values.Count - 1);
        _area.Points.Add(new Point(x, h));
        foreach (var v in _values)
        {
            var y = h - Math.Clamp((v - Minimum) / range, 0, 1) * (h - 2) - 1;
            var p = new Point(x, y);
            _line.Points.Add(p);
            _area.Points.Add(p);
            x += step;
        }
        _area.Points.Add(new Point(w, h));
    }
}
