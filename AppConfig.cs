using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LaunchDeck;

/// <summary>
/// 配置文件的统一读写入口：<b>用户配置目录</b>下的 <c>.config/LaunchDeck</c> 文件夹
/// （<c>~/.config/LaunchDeck</c>，或环境变量 <c>XDG_CONFIG_HOME</c> 指定位置下的 <c>LaunchDeck</c>）。
///
/// <code>
/// ~/.config/LaunchDeck/appsettings.json   全局设置 + 当前工作区（LaunchDeck:ActiveWorkspace）
/// ~/.config/LaunchDeck/主站.json           一个工作区一个文件（名称 / 根目录 / 服务清单）
/// ~/.config/LaunchDeck/后台.json
/// </code>
///
/// 工作区文件的名字取自工作区名称（见 <see cref="WorkspaceFileName"/>），
/// 因此改名会同步改名文件；内容与 <c>appsettings.json</c> 同构，可直接拷给同事或用于导入。
/// 首次运行会创建该文件夹：有旧布局的配置就迁移过来，否则用程序目录里的模板种一份。
/// </summary>
internal static class AppConfig
{
    /// <summary>配置文件夹名（位于用户配置目录下）。</summary>
    public const string ConfigFolderName = "LaunchDeck";

    /// <summary>全局设置文件名（不含工作区清单）。</summary>
    public const string GlobalFileName = "appsettings.json";

    /// <summary>本程序在 JSON 里占用的配置节名。</summary>
    public const string SectionName = "LaunchDeck";

    /// <summary>
    /// 旧版（更名前叫 Helper）在 JSON 里用的配置节名，读取时按顺序回退，保证老配置仍能加载。
    /// 只用于<b>读</b>；新写入一律用 <see cref="SectionName"/>。
    /// </summary>
    public static readonly string[] LegacySectionNames = { "Helper" };

    /// <summary>用户配置根目录：优先环境变量 <c>XDG_CONFIG_HOME</c>，否则 <c>~/.config</c>。</summary>
    public static string UserConfigHome
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
                return xdg!;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return System.IO.Path.Combine(home, ".config");
        }
    }

    /// <summary>用户配置目录下的 LaunchDeck 文件夹：全部配置都放这里（如 <c>~/.config/LaunchDeck</c>）。</summary>
    public static string ConfigDir => System.IO.Path.Combine(UserConfigHome, ConfigFolderName);

    /// <summary>全局设置文件：<c>~/.config/LaunchDeck/appsettings.json</c>。</summary>
    public static string Path => System.IO.Path.Combine(ConfigDir, GlobalFileName);

    /// <summary>程序目录里的模板配置（首次运行用来种下 ConfigDir/appsettings.json）。</summary>
    public static string TemplatePath => System.IO.Path.Combine(AppContext.BaseDirectory, GlobalFileName);

    // ---------- 工作区文件 ----------

    /// <summary>某个工作区文件的完整路径（<paramref name="stem"/> 为不含扩展名的文件名）。</summary>
    public static string WorkspacePath(string stem)
        => System.IO.Path.Combine(ConfigDir, $"{stem}.json");

    /// <summary>把工作区名称转成文件名（去掉路径非法字符；为空则用 workspace）。</summary>
    public static string WorkspaceFileName(string? name)
    {
        var raw = (name ?? "").Trim();
        var chars = raw.Select(ch => ch < ' ' || "\\/:*?\"<>|".Contains(ch) ? '-' : ch).ToArray();
        var cleaned = new string(chars).Trim().Trim('.', ' ', '-');
        if (cleaned.Length == 0)
            return "workspace";
        if (string.Equals(cleaned, GlobalFileName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(cleaned, System.IO.Path.GetFileNameWithoutExtension(GlobalFileName), StringComparison.OrdinalIgnoreCase))
            return "workspace";
        return cleaned;
    }

    /// <summary>判断是否是配置目录里的全局设置文件（读取工作区文件时要跳过）。</summary>
    public static bool IsGlobalFile(string path)
        => string.Equals(System.IO.Path.GetFileName(path), GlobalFileName, StringComparison.OrdinalIgnoreCase);

    // ---------- 旧布局（仅供首次迁移读取） ----------

    /// <summary>
    /// 上一版把配置放在<b>运行目录</b>（程序所在目录）下的 <c>config</c> 文件夹，这里用于首次运行迁移读一次。
    /// </summary>
    public static string LegacyRunConfigDir => System.IO.Path.Combine(AppContext.BaseDirectory, "config");

    /// <summary>
    /// 更早版本的用户配置目录：Windows <c>%APPDATA%\Helper</c>、macOS <c>~/Library/Application Support/Helper</c>、
    /// Linux <c>$XDG_CONFIG_HOME/Helper</c>。新版本不再往这里写，只在首次运行迁移时读一次。
    /// </summary>
    public static string LegacyUserConfigDir
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (OperatingSystem.IsWindows())
            {
                return System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Helper");
            }
            if (OperatingSystem.IsMacOS())
                return System.IO.Path.Combine(home, "Library", "Application Support", "Helper");
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            return System.IO.Path.Combine(
                string.IsNullOrWhiteSpace(xdg) ? System.IO.Path.Combine(home, ".config") : xdg!, "Helper");
        }
    }

    /// <summary>
    /// 更名前（叫 Helper）的用户配置目录：<c>~/.config/helper</c>（或 <c>$XDG_CONFIG_HOME/helper</c>）。
    /// 更名后新目录是 <c>~/.config/LaunchDeck</c>；这里只在首次运行迁移与读取时回退用一次。
    /// </summary>
    public static string LegacyFlatConfigDir => System.IO.Path.Combine(UserConfigHome, "helper");

    /// <summary>
    /// 改名前的用户配置目录（小写）：<c>~/.config/launchdeck</c>。当前主目录是 <c>~/.config/LaunchDeck</c>，
    /// 这里只在首次运行迁移与读取时回退用一次（macOS 大小写不敏感，两者实为同一目录）。
    /// </summary>
    public static string LegacyLowercaseConfigDir => System.IO.Path.Combine(UserConfigHome, "launchdeck");

    /// <summary>旧布局的配置目录，按迁移优先级排列（先改名前的 launchdeck，再更名前的 helper、运行目录 config，最后更早的用户配置目录）。</summary>
    public static IReadOnlyList<string> LegacyConfigDirs { get; } =
        new[] { LegacyLowercaseConfigDir, LegacyFlatConfigDir, LegacyRunConfigDir, LegacyUserConfigDir };

    /// <summary>各旧布局的全局设置文件（appsettings.json）路径，按迁移优先级排列。</summary>
    public static IEnumerable<string> LegacyGlobalPaths
    {
        get
        {
            foreach (var dir in LegacyConfigDirs)
                yield return System.IO.Path.Combine(dir, GlobalFileName);
        }
    }

    /// <summary>读取设置的候选文件：当前用户配置目录优先，其次依次回退到旧布局的全局文件（逐个键取值）。</summary>
    public static IReadOnlyList<string> SettingPaths { get; } =
        new[] { Path }.Concat(LegacyGlobalPaths).ToArray();

    // ---------- 首次运行准备 ----------

    /// <summary>
    /// 准备配置文件夹：不存在就创建；没有其中的 appsettings.json 时，
    /// 若旧布局里有配置（由 <see cref="Workspaces.Load"/> 负责迁移）则先留空，
    /// 否则用程序目录里的模板种一份。失败不抛异常，由界面提示路径。
    /// </summary>
    public static void EnsureConfigDir()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            if (File.Exists(Path))
                return;
            if (HasLegacyConfig())
                return;      // 交给迁移一并写出（含全局设置）
            var template = TemplatePath;
            if (File.Exists(template) && !string.Equals(template, Path, StringComparison.Ordinal))
                File.Copy(template, Path, overwrite: false);
            else
                File.WriteAllText(Path, MinimalGlobalJson);
        }
        catch
        {
            // 用户配置目录不可写：后续读取按「无配置」处理，界面会提示
        }
    }

    /// <summary>旧布局里是否存在可迁移的配置（全局文件，或任一工作区文件）。</summary>
    public static bool HasLegacyConfig()
    {
        foreach (var dir in LegacyConfigDirs)
        {
            try
            {
                if (!Directory.Exists(dir))
                    continue;
                if (File.Exists(System.IO.Path.Combine(dir, GlobalFileName)))
                    return true;
                if (Directory.EnumerateFiles(dir, "*.json").Any(f => !IsGlobalFile(f)))
                    return true;
            }
            catch
            {
                // 目录不可读：当它没有配置
            }
        }
        return false;
    }

    /// <summary>配置文件夹（<c>~/.config/LaunchDeck</c>）是否可写。</summary>
    public static bool IsConfigDirWritable()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var probe = System.IO.Path.Combine(ConfigDir, ".write-probe");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private const string MinimalGlobalJson =
        "{\n  \"LaunchDeck\": {\n    \"Version\": 3,\n    \"ActiveWorkspace\": \"\",\n" +
        "    \"AutoScroll\": true,\n    \"AutoStartOnOpen\": false,\n    \"KillOnExit\": true\n  }\n}\n";

    // ---------- 读取 ----------

    /// <summary>读取用选项：大小写不敏感、容忍尾逗号与注释。</summary>
    public static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>写回用选项：缩进 2 空格、不转义中文。</summary>
    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>解析用文档选项：容忍尾逗号与注释（用户手改配置文件时不至于整个失效）。</summary>
    internal static readonly JsonDocumentOptions DocOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>读取全局设置文件（<c>~/.config/LaunchDeck/appsettings.json</c>）根对象；文件缺失/解析失败返回 null。</summary>
    public static JsonObject? TryReadRoot() => TryReadFile(Path);

    /// <summary>读取指定 JSON 文件的根对象；缺失/解析失败返回 null。</summary>
    public static JsonObject? TryReadFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            return JsonNode.Parse(File.ReadAllText(path), documentOptions: DocOptions) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取根对象，缺失时返回空对象（供“保存”路径使用）。</summary>
    public static JsonObject ReadRootOrEmpty() => TryReadRoot() ?? new JsonObject();

    /// <summary>
    /// 在根对象里找本程序的配置节：先用当前节名 <see cref="SectionName"/>，找不到再依次回退旧节名
    /// （<see cref="LegacySectionNames"/>，即更名前叫 Helper 时的 <c>Helper</c> 节）。都没有返回 null。
    /// </summary>
    public static JsonObject? FindSection(JsonObject root)
    {
        if (root[SectionName] is JsonObject section)
            return section;
        foreach (var name in LegacySectionNames)
        {
            if (root[name] is JsonObject legacy)
                return legacy;
        }
        return null;
    }

    /// <summary>取出（必要时创建）配置节；读取时兼容旧节名，创建时一律用 <see cref="SectionName"/>。</summary>
    public static JsonObject GetSection(JsonObject root, bool create = true)
    {
        if (FindSection(root) is JsonObject section)
            return section;
        if (!create)
            return new JsonObject();
        var created = new JsonObject();
        root[SectionName] = created;
        return created;
    }

    // ---------- 写入 ----------

    /// <summary>把根对象写回全局设置文件（目录不存在时创建）。失败抛异常，由调用方提示。</summary>
    public static void Save(JsonObject root)
        => SaveTo(Path, root);

    /// <summary>把根对象写到指定文件（目录不存在时创建）。失败抛异常，由调用方提示。</summary>
    public static void SaveTo(string path, JsonObject root)
    {
        var dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, root.ToJsonString(WriteOptions) + Environment.NewLine);
    }

    /// <summary>安静地删除一个配置文件（不存在或删除失败都忽略）。</summary>
    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 删不掉不影响使用：该文件下次仍会被读成工作区
        }
    }
}
