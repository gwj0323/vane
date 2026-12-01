using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace OpenGCC.App.Controls;

/// <summary>
/// 替代 ProgressBar 的数值条（0–100）。
/// ProgressBar 在缓存页面重新加载时会重新套用模板，指示条先归零再跳满（闪一下），
/// 且数值更新是生硬跳变；这里宽度保存在控件自身，并用补间平滑过渡。
/// </summary>
public sealed class LevelBar : Grid
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(LevelBar),
        new PropertyMetadata(0.0, (d, e) => ((LevelBar)d).OnValueChanged((double)e.NewValue)));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(LevelBar),
        new PropertyMetadata(null, (d, e) => ((LevelBar)d)._fill.Background = (Brush)e.NewValue));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    private readonly Border _track;
    private readonly Border _fill;
    private readonly Tween _tween;

    public LevelBar()
    {
        _track = new Border { Background = new SolidColorBrush(Color.FromArgb(0x26, 0x80, 0x80, 0x80)) };
        _fill = new Border { HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        Children.Add(_track);
        Children.Add(_fill);

        _tween = new Tween(ApplyPercent);

        SizeChanged += (_, e) =>
        {
            var radius = new CornerRadius(e.NewSize.Height / 2);
            _track.CornerRadius = radius;
            _fill.CornerRadius = radius;
            ApplyPercent(_tween.Current);
        };
        // 卸载时停止逐帧回调并定格在目标值，避免泄漏和重新加载后的重播
        Unloaded += (_, _) => _tween.Snap(Clamp(Value));
    }

    private void OnValueChanged(double value)
    {
        // 尚未布局（首次创建 / 页面不可见）时直接定格，不从 0 开始播放
        if (ActualWidth <= 0 || !IsLoaded)
        {
            _tween.Snap(Clamp(value));
        }
        else
        {
            _tween.AnimateTo(Clamp(value));
        }
    }

    private void ApplyPercent(double percent)
    {
        var width = ActualWidth * percent / 100.0;
        // 有值时保证至少显示一个圆点，避免极小值完全看不见
        _fill.Width = percent <= 0 ? 0 : Math.Max(width, ActualHeight);
    }

    private static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 100);
}
