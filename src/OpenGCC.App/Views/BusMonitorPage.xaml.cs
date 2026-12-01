using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using OpenGCC.Bus;
using Windows.UI;

namespace OpenGCC.App.Views;

/// <summary>模块状态卡片的展示模型（状态颜色在这里算好，模板只做绑定）。</summary>
public sealed record ModuleCardItem(
    string DisplayName,
    string NodeId,
    string StateText,
    string StatusMessage,
    Brush DotBrush,
    Brush ChipBrush,
    Brush ChipForeground);

public sealed partial class BusMonitorPage : Page
{
    private readonly ObservableCollection<BusFrame> _frames = [];
    private readonly DispatcherTimer _moduleRefreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private IDisposable? _sub;
    private long _clearedBeforeSequence;
    private const int MaxUiRows = 200;

    public BusMonitorPage()
    {
        InitializeComponent();
        FrameList.ItemsSource = _frames;
        _frames.CollectionChanged += (_, _) => FrameCountText.Text = $"{_frames.Count} 条";
        // 心跳只更新诊断表、不产生总线帧，需要定时拉取才能看到模块状态变化
        _moduleRefreshTimer.Tick += (_, _) => RefreshModules();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshModules();
        _moduleRefreshTimer.Start();
        RebuildFromHistory();

        _sub = App.Bus.SubscribeAll(frame =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (frame.ArbitrationId == BusArbitrationId.NodeStatusChanged)
                {
                    RefreshModules();
                }

                if (PauseToggle.IsChecked == true || !MatchesFilter(frame)) return;

                _frames.Insert(0, frame);
                while (_frames.Count > MaxUiRows)
                {
                    _frames.RemoveAt(_frames.Count - 1);
                }
            });
            return Task.CompletedTask;
        });
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _moduleRefreshTimer.Stop();
        _sub?.Dispose();
        _sub = null;
        base.OnNavigatedFrom(e);
    }

    private void RefreshModules()
    {
        ModuleRepeater.ItemsSource = App.Bus.GetRegisteredNodes().Select(ToCard).ToList();
    }

    private static ModuleCardItem ToCard(EcuNodeInfo n)
    {
        var (text, color) = n.State switch
        {
            EcuNodeState.Online => ("运行中", ColorHelper.FromArgb(255, 16, 185, 129)),
            EcuNodeState.Starting => ("启动中", ColorHelper.FromArgb(255, 56, 189, 248)),
            EcuNodeState.Faulted => ("异常", ColorHelper.FromArgb(255, 239, 68, 68)),
            _ => ("离线", ColorHelper.FromArgb(255, 107, 114, 128))
        };
        return new ModuleCardItem(
            n.DisplayName,
            n.NodeId,
            text,
            n.StatusMessage,
            new SolidColorBrush(color),
            new SolidColorBrush(Color.FromArgb(0x2A, color.R, color.G, color.B)),
            new SolidColorBrush(color));
    }

    private bool MatchesFilter(BusFrame frame)
    {
        if (frame.SequenceNumber <= _clearedBeforeSequence) return false;

        var filter = FilterBox.Text?.Trim();
        return string.IsNullOrEmpty(filter)
            || frame.ArbitrationIdHex.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || frame.ArbitrationName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || frame.SourceNodeId.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || frame.Summary.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>从总线环形缓冲区按当前过滤条件重建列表（输入过滤词或恢复刷新时调用）。</summary>
    private void RebuildFromHistory()
    {
        _frames.Clear();
        foreach (var frame in App.Bus.GetRecentFrames(500).Where(MatchesFilter).Take(MaxUiRows))
        {
            _frames.Add(frame);
        }
    }

    private void FilterBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => RebuildFromHistory();

    private void PauseToggle_Unchecked(object sender, RoutedEventArgs e) => RebuildFromHistory();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        // 记住清空位置，避免重新过滤/恢复刷新时把已清空的历史帧又加载回来
        _clearedBeforeSequence = App.Bus.GetRecentFrames(1).FirstOrDefault()?.SequenceNumber ?? _clearedBeforeSequence;
        _frames.Clear();
    }
}
