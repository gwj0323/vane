using System.Diagnostics;
using Microsoft.UI.Xaml.Media;

namespace OpenGCC.App.Controls;

/// <summary>
/// 轻量补间：用 CompositionTarget.Rendering 逐帧插值（ease-out cubic）。
/// 比 Storyboard 更可控——停止/重定向不会把值"弹回"本地值，也不会在控件重新加载时从 0 重播。
/// </summary>
internal sealed class Tween
{
    private readonly Action<double> _apply;
    private readonly double _durationSeconds;
    private double _from;
    private double _to;
    private long _startTimestamp;
    private bool _running;

    public double Current { get; private set; }

    public Tween(Action<double> apply, double durationSeconds = 0.45)
    {
        _apply = apply;
        _durationSeconds = durationSeconds;
    }

    /// <summary>从当前值平滑过渡到目标值。</summary>
    public void AnimateTo(double target)
    {
        if (Math.Abs(target - Current) < 1e-4 && !_running) return;

        _from = Current;
        _to = target;
        _startTimestamp = Stopwatch.GetTimestamp();
        if (!_running)
        {
            _running = true;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    /// <summary>直接跳到目标值（首次显示、尺寸变化、控件卸载时使用）。</summary>
    public void Snap(double value)
    {
        Stop();
        Current = _to = value;
        _apply(Current);
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
        Current = _to;
    }

    private void OnRendering(object? sender, object e)
    {
        var t = Stopwatch.GetElapsedTime(_startTimestamp).TotalSeconds / _durationSeconds;
        if (t >= 1)
        {
            t = 1;
        }

        var eased = 1 - Math.Pow(1 - t, 3);
        Current = _from + (_to - _from) * eased;
        _apply(Current);

        if (t >= 1)
        {
            Stop();
        }
    }
}
