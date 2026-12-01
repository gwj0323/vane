using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenGCC.App.Services;

namespace OpenGCC.App.Controls;

/// <summary>
/// 纯文字分段选择器（类似系统设置里的分段按钮）。选中段用强调色，其余透明。
/// </summary>
public sealed class SegmentedControl : Grid
{
    private readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly List<Button> _buttons = [];
    private int _selectedIndex = -1;

    /// <summary>用户点击切换时触发（代码设置 SelectedIndex 不触发）。</summary>
    public event EventHandler<int>? SelectionChanged;

    public SegmentedControl()
    {
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(2);
        BorderThickness = new Thickness(1);
        Children.Add(_panel);
        Loaded += (_, _) => ApplyChrome();
        ActualThemeChanged += (_, _) => ApplyChrome();
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            _selectedIndex = value;
            RefreshButtons();
        }
    }

    public void SetItems(params string[] labels)
    {
        _panel.Children.Clear();
        _buttons.Clear();
        for (int i = 0; i < labels.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Content = labels[i],
                Padding = new Thickness(14, 5, 14, 5),
                MinWidth = 56,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(0)
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, labels[i]);
            button.Click += (_, _) =>
            {
                if (_selectedIndex == index) return;
                SelectedIndex = index;
                SelectionChanged?.Invoke(this, index);
            };
            _buttons.Add(button);
            _panel.Children.Add(button);
        }
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        for (int i = 0; i < _buttons.Count; i++)
        {
            var b = _buttons[i];
            if (i == _selectedIndex)
            {
                b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                b.ClearValue(Control.BackgroundProperty);
            }
            else
            {
                b.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
                b.Background = new SolidColorBrush(Colors.Transparent);
            }
            b.BorderThickness = new Thickness(0);
        }
    }

    private void ApplyChrome()
    {
        Background = ThemeBrushes.Get(this, "GccRowBackgroundBrush");
        BorderBrush = ThemeBrushes.Get(this, "GccTileStrokeBrush");
    }
}
