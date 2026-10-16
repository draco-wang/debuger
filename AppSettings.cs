using System.Text.Json;
using System.Text.Json.Nodes;

namespace LaunchDeck;

/// <summary>
/// 程序级设置，存在用户配置目录下 <c>~/.config/launchdeck/appsettings.json</c> 的 <c>LaunchDeck</c> 节
/// （工作区清单不在这里，而是每个工作区一个 <c>~/.config/launchdeck/&lt;工作区名&gt;.json</c>，见 <see cref="Workspaces"/>）。
/// 保存时只更新本类对应的键，同一节里的 ActiveWorkspace 等其它键原样保留。
/// </summary>
public sealed class AppSettings
{
    public bool AutoScroll { get; set; } = true;
    public bool AutoStartOnOpen { get; set; } = false;
    public bool KillOnExit { get; set; } = true;

    /// <summary>全局设置文件路径（<c>~/.config/launchdeck/appsettings.json</c>）。</summary>
    public static string FilePath => AppConfig.Path;

    public static AppSettings Load()
    {
        // 候选文件按优先级排列：当前用户配置目录 → 上一版运行目录 config → 更早的用户配置目录
        var sections = AppConfig.SettingPaths.Select(Section).ToArray();
        if (sections.All(s => s is null))
            return new AppSettings();

        // 逐个键取值：前面的文件优先，缺哪个键就依次往旧布局回退
        var merged = new JsonObject();
        foreach (var key in Keys)
        {
            foreach (var section in sections)
            {
                if (section?[key] is JsonNode value)
                {
                    merged[key] = value.DeepClone();
                    break;
                }
            }
        }
        return merged.Deserialize<AppSettings>(AppConfig.ReadOptions) ?? new AppSettings();
    }

    /// <summary>本类在配置里占用的键。</summary>
    private static readonly string[] Keys = { "AutoScroll", "AutoStartOnOpen", "KillOnExit" };

    /// <summary>读指定文件的配置节（兼容更名前的 <c>Helper</c> 节）；文件缺失、无该节或解析失败返回 null。</summary>
    private static JsonObject? Section(string path)
    {
        try
        {
            var root = AppConfig.TryReadFile(path);
            return root is null ? null : AppConfig.FindSection(root);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把设置写回全局设置文件的配置节（保留 ActiveWorkspace 等其它键）。</summary>
    public void Save()
    {
        try
        {
            var root = AppConfig.ReadRootOrEmpty();
            var section = AppConfig.GetSection(root);
            section["Version"] = ConfigIO.CurrentVersion;
            section["AutoScroll"] = AutoScroll;
            section["AutoStartOnOpen"] = AutoStartOnOpen;
            section["KillOnExit"] = KillOnExit;
            AppConfig.Save(root);
        }
        catch
        {
            // 保存失败不影响使用
        }
    }
}
