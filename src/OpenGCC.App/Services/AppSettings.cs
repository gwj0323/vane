using System.Text.Json;

namespace OpenGCC.App.Services;

/// <summary>
/// 用户偏好设置，持久化到 %LocalAppData%\Vane\settings.json（旧版 OpenGCC 目录会自动迁移）。
/// 非打包应用无法使用 ApplicationData.Current，因此自行读写 JSON。
/// </summary>
public sealed class AppSettings
{
    public const string ThemeSystem = "System";
    public const string ThemeLight = "Light";
    public const string ThemeDark = "Dark";

    public const string BackdropMica = "Mica";
    public const string BackdropMicaAlt = "MicaAlt";
    public const string BackdropAcrylic = "Acrylic";
    public const string BackdropNone = "None";

    /// <summary>System / Light / Dark。界面以深色为主设计，默认深色。</summary>
    public string Theme { get; set; } = ThemeDark;

    /// <summary>Mica / MicaAlt / Acrylic / None。默认 None：使用自绘的深色渐变 + 品牌光晕底色。</summary>
    public string Backdrop { get; set; } = BackdropNone;

    /// <summary>启动后默认打开的页面 Tag：dashboard / fan / rgb / system</summary>
    public string StartPage { get; set; } = "dashboard";

    /// <summary>过温保护触发阈值（°C）。</summary>
    public float ThermalThresholdCelsius { get; set; } = 95f;

    /// <summary>关闭窗口时缩到托盘继续运行（风扇曲线、过温保护保持生效）；false 则直接退出。</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>是否已经提示过"仍在后台运行"，只提示一次。</summary>
    public bool TrayHintShown { get; set; }

    /// <summary>用户给风扇接口起的名字（键为 FanChannel.Key）。</summary>
    public Dictionary<string, string> FanNames { get; set; } = new();

    /// <summary>灯珠通道顺序（RgbChannelOrder 名称）。大多数设备是 Rgb。</summary>
    public string RgbChannelOrder { get; set; } = nameof(OpenGCC.Bus.Payloads.RgbChannelOrder.Rgb);

    /// <summary>发送前做伽马校正，让灯光颜色接近屏幕上看到的颜色。</summary>
    public bool RgbGammaCorrect { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public OpenGCC.Bus.Payloads.RgbChannelOrder RgbOrder =>
        Enum.TryParse<OpenGCC.Bus.Payloads.RgbChannelOrder>(RgbChannelOrder, out var o) ? o : OpenGCC.Bus.Payloads.RgbChannelOrder.Rgb;

    public string FanName(OpenGCC.Modules.Hardware.FanChannel channel) =>
        FanNames.TryGetValue(channel.Key, out var name) && !string.IsNullOrWhiteSpace(name) ? name : channel.DefaultName;

    public static string FolderPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vane");

    private static string FilePath => Path.Combine(FolderPath, "settings.json");

    // 更名前（OpenGCC）的配置位置，首次运行新版本时迁移过来，避免用户设置丢失
    private static string LegacyFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenGCC", "settings.json");

    private static void MigrateLegacySettings()
    {
        try
        {
            if (!File.Exists(FilePath) && File.Exists(LegacyFilePath))
            {
                Directory.CreateDirectory(FolderPath);
                File.Copy(LegacyFilePath, FilePath);
            }
        }
        catch
        {
            // 迁移失败时按默认设置启动
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Current { get; private set; } = Load();

    public static AppSettings Load()
    {
        MigrateLegacySettings();
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                if (loaded is not null)
                {
                    loaded.ThermalThresholdCelsius = Math.Clamp(loaded.ThermalThresholdCelsius, 70f, 105f);
                    return loaded;
                }
            }
        }
        catch
        {
            // 配置损坏时回退默认值，绝不阻止程序启动
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // 写入失败（磁盘只读等）时静默忽略，设置仍在本次会话内生效
        }
    }

    public static void ResetToDefaults()
    {
        Current = new AppSettings();
        Current.Save();
    }
}
