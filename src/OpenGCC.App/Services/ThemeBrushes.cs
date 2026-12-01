using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace OpenGCC.App.Services;

/// <summary>
/// 在代码中按"元素实际主题"取主题画刷。
/// 主题是通过根元素 RequestedTheme 切换的，而 Application.Current.Resources[key] 只返回应用启动时主题的版本，
/// 所以代码里动态创建的控件必须用这里的方法取色，否则切到深色后边框/文字仍是浅色主题的颜色。
/// 只查 App.xaml 中自定义的 ThemeDictionaries（结构可控）。
/// </summary>
public static class ThemeBrushes
{
    public static Brush Get(FrameworkElement scope, string key)
    {
        var themeKey = scope.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out var dict)
            && dict is ResourceDictionary rd
            && rd.TryGetValue(key, out var value)
            && value is Brush brush)
        {
            return brush;
        }
        return (Brush)Application.Current.Resources[key];
    }
}
