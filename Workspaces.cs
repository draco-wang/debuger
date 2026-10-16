using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LaunchDeck;

/// <summary>
/// 一个工作区（= 一个项目）：一块根目录 + 它自己的一套服务清单。
/// 服务项里的相对目录相对 <see cref="Root"/> 解析；切换工作区即整份切换左侧的服务列表。
/// ---------- 一个工作区一个文件 ----------
/// 每个工作区存在<b>用户配置目录</b>下的 <c>~/.config/launchdeck/&lt;工作区名&gt;.json</c>
/// （如 <c>~/.config/launchdeck/主站.json</c>、<c>~/.config/launchdeck/后台.json</c>）：
/// <code>
/// {
///   "Version": 3,
///   "Name": "主站",                   // 界面显示名，同时决定文件名
///   "Root": "/path/to/site",          // 本工作区根目录
///   "Services": [ … ]                 // 本工作区自己的服务清单
/// }
/// </code>
/// 全局设置与「当前是哪个工作区」存在同目录的 <c>appsettings.json</c>（见 <see cref="AppConfig"/>）。
/// </summary>
public sealed class WorkspaceDef
{
    /// <summary>工作区名称（界面下拉里显示；也是配置文件名的来源）。</summary>
    public string Name { get; set; } = "";

    /// <summary>工作区根目录；留空表示未设置（相对目录将无法解析成绝对路径）。</summary>
    public string Root { get; set; } = "";

    /// <summary>本工作区自己的服务清单。</summary>
    public List<ServiceDef> Services { get; set; } = new();

    /// <summary>配置文件结构版本号（写进每个工作区文件，便于以后按版本迁移）。</summary>
    public int Version { get; set; } = ConfigIO.CurrentVersion;

    /// <summary>
    /// 是不是「配置目录里一个工作区都没有」时凭空兜底出来的空工作区。
    /// 这种工作区<b>不落盘</b>：否则用户正准备自己写配置文件、或另有一个实例还在跑时，
    /// 容易被这个空壳覆盖（见 <see cref="Workspaces.Save"/>）。
    /// </summary>
    [JsonIgnore]
    internal bool Synthetic { get; set; }

    // ---------- 计算属性（不写回配置文件） ----------

    /// <summary>配置文件所在的文件名（含扩展名），如 <c>主站.json</c>。</summary>
    [JsonIgnore]
    public string FileName => AppConfig.WorkspaceFileName(Name) + ".json";

    /// <summary>配置文件路径的简短显示，如 <c>launchdeck/主站.json</c>。</summary>
    [JsonIgnore]
    public string FileDisplay => $"{AppConfig.ConfigFolderName}/{FileName}";

    /// <summary>界面显示名：未命名时用根目录的最后一段。</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? DefaultName(Root) : Name.Trim();

    /// <summary>根目录的显示文本（未设置时给提示语）。</summary>
    [JsonIgnore]
    public string RootDisplay => string.IsNullOrWhiteSpace(Root) ? "未设置根目录" : Root.Trim();

    /// <summary>下拉里的副标题：根目录 · N 个服务。</summary>
    [JsonIgnore]
    public string Summary => $"{RootDisplay} · {(Services?.Count ?? 0)} 个服务";

    /// <summary>未命名工作区用根目录的最后一段命名（再为空则「默认工作区」）。</summary>
    public static string DefaultName(string? root)
    {
        var trimmed = (root ?? "").Trim().TrimEnd('\\', '/');
        var name = trimmed.Length == 0 ? "" : Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? "默认工作区" : name;
    }

    /// <summary>
    /// 复制一份「外壳」：名称与根目录独立，<b>服务清单与新对象共享同一份引用</b>。
    /// 供「工作区」对话框只改名称/根目录时使用——共享引用让主窗口能据此判断
    /// 当前工作区是否被换掉（引用相同 = 还是同一个工作区，不必重建服务列表）。
    /// </summary>
    public WorkspaceDef ShallowCopy() => new()
    {
        Name = Name,
        Root = Root,
        Services = Services ?? new List<ServiceDef>(),
    };
}

/// <summary>
/// 工作区集合的读写入口：扫描用户配置目录下 <c>~/.config/launchdeck/*.json</c>（跳过 appsettings.json）得到全部工作区，
/// 每个工作区一个文件；<see cref="Save"/> 时按当前名称写回各自文件，改名会同步改名文件，
/// 删除工作区会删掉对应文件。
/// 程序启动时 <see cref="Load"/> 读一次；旧布局的配置（上一版的运行目录 <c>config</c> 文件夹，
/// 或更早的用户配置目录里的 <c>Helper:Workspaces</c> / <c>WorkspaceRoot</c> + <c>Services</c>）
/// 会在首次运行时自动迁移过来。
/// 切换工作区时 <see cref="Activate"/> 立即更新 <see cref="AppState.WorkspaceRoot"/> 与
/// <see cref="ServiceDef.All"/>，并把选择写回全局设置的 <c>ActiveWorkspace</c>。
/// </summary>
public static class Workspaces
{
    /// <summary>全部工作区（顺序即下拉里的顺序）。</summary>
    public static List<WorkspaceDef> All { get; private set; } = new();

    /// <summary>当前工作区；正常运行期不为 null。</summary>
    public static WorkspaceDef? Active { get; private set; }

    /// <summary>当前工作区显示名（界面标题用）。</summary>
    public static string ActiveName => Active?.DisplayName ?? "";

    /// <summary>当前工作区配置文件的简短显示，如 <c>launchdeck/主站.json</c>。</summary>
    public static string ActiveFileDisplay => Active is null ? "" : $"{AppConfig.ConfigFolderName}/{AppConfig.WorkspaceFileName(Active.Name)}.json";

    /// <summary>加载过程中的问题（文件解析失败等），供界面写进「系统 / 工具日志」。</summary>
    public static List<string> LoadWarnings { get; } = new();

    /// <summary>本次运行读到的（也即本程序管理的）工作区文件名，用于改名/删除时清理旧文件。</summary>
    private static readonly HashSet<string> KnownFiles = new(StringComparer.OrdinalIgnoreCase);

    // ---------- 读取 / 迁移 ----------

    /// <summary>
    /// 读配置目录并激活当前工作区。目录里一个工作区都没有时：
    /// 先尝试从旧布局迁移；仍然没有就给一个空的「默认工作区」，
    /// 这样界面照旧能引导导入配置或新建服务。
    /// </summary>
    public static void Load()
    {
        var list = new List<WorkspaceDef>();
        string? activeName = null;
        bool needsSave = false;

        LoadWarnings.Clear();
        KnownFiles.Clear();

        // 1) 全局设置里的「当前工作区」
        var globalRoot = AppConfig.TryReadRoot();
        if (globalRoot is not null)
            activeName = ReadString(AppConfig.GetSection(globalRoot, create: false), "ActiveWorkspace");

        // 2) 配置目录下的工作区文件（一个文件一个工作区）
        foreach (var file in EnumerateWorkspaceFiles(AppConfig.ConfigDir))
        {
            var root = AppConfig.TryReadFile(file);
            if (root is null)
            {
                LoadWarnings.Add($"工作区文件解析失败：{file}");
                continue;
            }
            var def = Parse(file, root);
            if (def is null)
            {
                LoadWarnings.Add($"跳过不认识的文件（既没有 Services 也没有 Root/Name）：{file}");
                continue;
            }
            KnownFiles.Add(Path.GetFileName(file));
            list.Add(def);
        }

        // 3) 首次使用新布局：把旧布局（运行目录 config / 早期用户配置目录）里的工作区迁移过来
        if (list.Count == 0 && TryMigrate(out var migrated, out var migratedActive))
        {
            list.AddRange(migrated);
            activeName = migratedActive ?? activeName;
            LoadWarnings.Add($"已把旧配置迁移到 {AppConfig.ConfigDir}（{migrated.Count} 个工作区）；原文件保留未动。");
            needsSave = true;
        }

        Normalize(list);

        if (list.Count == 0)
        {
            // 配置目录里一个工作区都没有：给一个只存在于内存里的空工作区供界面落脚，
            // 但不落盘（用户可能正准备自己写配置文件，别凭空生成一个空壳覆盖过去）
            list.Add(new WorkspaceDef
            {
                Name = "默认工作区",
                Root = AppState.FindWorkspaceRoot(),
                Services = new List<ServiceDef>(),
                Synthetic = true,
            });
        }

        All = list;
        Active = list.FirstOrDefault(w => SameName(w, activeName)) ?? list[0];
        AppState.WorkspaceRoot = Active.Root?.Trim() ?? "";
        ServiceDef.SetAll(Active.Services);

        if (needsSave)
            Save();
    }

    /// <summary>指定目录下除 appsettings.json 之外的所有 .json 文件（按文件名的自然顺序）。</summary>
    private static IEnumerable<string> EnumerateWorkspaceFiles(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
                return Array.Empty<string>();
            return Directory.EnumerateFiles(dir, "*.json")
                .Where(f => !AppConfig.IsGlobalFile(f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// 把一个工作区文件解析成 <see cref="WorkspaceDef"/>；不是工作区文件时返回 null。
    /// 容忍三种写法：直接写工作区字段、包一层 <c>LaunchDeck</c>（或更名前的 <c>Helper</c>）、或包一层 <c>Workspace</c>。
    /// </summary>
    private static WorkspaceDef? Parse(string file, JsonObject root)
    {
        var body = root["Workspace"] as JsonObject
                   ?? AppConfig.FindSection(root)
                   ?? root;

        // 既没有服务清单又没有根目录/名称 → 不是工作区文件（例如误放进来的其它 json）
        if (body["Services"] is not JsonArray && body["Root"] is not JsonValue && body["Name"] is not JsonValue)
            return null;

        var stem = Path.GetFileNameWithoutExtension(file);
        return new WorkspaceDef
        {
            Name = ReadString(body, "Name") ?? stem,
            Root = ReadString(body, "Root") ?? "",
            Services = ServiceDef.FromNode(body["Services"]),
        };
    }

    /// <summary>
    /// 从旧布局迁移工作区：按 <see cref="AppConfig.LegacyConfigDirs"/> 的顺序找第一个有工作区的目录。
    /// 目录里既支持「一个工作区一个文件」（上一版的运行目录 config），也支持单个全局文件里的
    /// <c>Workspaces</c> 数组 / <c>WorkspaceRoot</c> + <c>Services</c>（更早的用户配置目录）。
    /// 顺带带回旧布局记住的当前工作区名。
    /// </summary>
    private static bool TryMigrate(out List<WorkspaceDef> workspaces, out string? activeName)
    {
        workspaces = new List<WorkspaceDef>();
        activeName = null;

        foreach (var dir in AppConfig.LegacyConfigDirs)
        {
            var global = AppConfig.TryReadFile(Path.Combine(dir, AppConfig.GlobalFileName));
            var section = AppConfig.GetSection(global ?? new JsonObject(), create: false);
            var name = ReadString(section, "ActiveWorkspace");

            // a) 一个工作区一个文件（上一版的运行目录 config 布局）
            var list = new List<WorkspaceDef>();
            foreach (var file in EnumerateWorkspaceFiles(dir))
            {
                var root = AppConfig.TryReadFile(file);
                if (root is null)
                    continue;
                var def = Parse(file, root);
                if (def is not null)
                    list.Add(def);
            }

            // b) 单个全局文件里的工作区（更早的用户配置目录布局）
            if (list.Count == 0)
                list = ConfigIO.ReadWorkspaces(section);

            if (list.Count > 0)
            {
                workspaces = list;
                activeName = name;
                return true;
            }
        }
        return false;
    }

    // ---------- 切换 / 修改 ----------

    /// <summary>切换当前工作区：更新根目录与服务清单，并把选择写回全局设置的 ActiveWorkspace。</summary>
    public static void Activate(WorkspaceDef target) => SetAll(All, target);

    /// <summary>
    /// 整份替换工作区集合（“工作区”对话框保存、整份导入后用）并指定当前工作区；
    /// <paramref name="active"/> 不在集合里时退回第一个。
    /// </summary>
    public static void SetAll(IEnumerable<WorkspaceDef> workspaces, WorkspaceDef? active, bool persist = true)
    {
        var list = workspaces.Where(w => w is not null).ToList();
        Normalize(list);

        if (list.Count == 0)
        {
            list.Add(new WorkspaceDef
            {
                Name = "默认工作区",
                Root = AppState.FindWorkspaceRoot(),
                Services = new List<ServiceDef>(),
                Synthetic = true,
            });
        }

        All = list;
        Active = active is not null && list.Contains(active)
            ? active
            : list.FirstOrDefault(w => SameName(w, active?.DisplayName)) ?? list[0];

        AppState.WorkspaceRoot = Active.Root?.Trim() ?? "";
        ServiceDef.SetAll(Active.Services);

        if (persist)
            Save();
    }

    /// <summary>替换当前工作区的服务清单（「服务设置」保存后用）并落盘。</summary>
    public static void ReplaceActiveServices(IEnumerable<ServiceDef> defs)
    {
        if (Active is null)
            return;
        var list = defs.ToList();
        Active.Services = list;
        ServiceDef.SetAll(list);
        Save();
    }

    /// <summary>新建一个工作区对象（名称自动去重；服务清单为空）。</summary>
    public static WorkspaceDef Create(string? name, string? root)
    {
        var used = new HashSet<string>(All.Select(w => w.DisplayName), StringComparer.OrdinalIgnoreCase);
        var wanted = string.IsNullOrWhiteSpace(name) ? WorkspaceDef.DefaultName(root) : name.Trim();
        return new WorkspaceDef
        {
            Name = UniqueName(wanted, used),
            Root = (root ?? "").Trim(),
            Services = new List<ServiceDef>(),
        };
    }

    /// <summary>往已用名称集合里放一个不冲突的名称（同名依次加 “ 2”“ 3”）。</summary>
    public static string UniqueName(string wanted, ISet<string> used)
    {
        var name = string.IsNullOrWhiteSpace(wanted) ? "默认工作区" : wanted.Trim();
        if (used.Add(name))
            return name;
        for (int i = 2; ; i++)
        {
            var candidate = $"{name} {i}";
            if (used.Add(candidate))
                return candidate;
        }
    }

    // ---------- 落盘 ----------

    /// <summary>
    /// 把每个工作区写到 <c>~/.config/launchdeck/&lt;工作区名&gt;.json</c>（改名即改名文件、删除即删文件），
    /// 并把「当前工作区」写回同目录的 <c>appsettings.json</c>。
    /// 兜底出来的空工作区（<see cref="WorkspaceDef.Synthetic"/>）不落盘，
    /// 免得启动时目录为空的那个实例关闭时把用户新写的配置盖掉。
    /// </summary>
    public static void Save()
    {
        try
        {
            // 1) 先按名称分配文件名（同名冲突时依次加 “ 2”），再写文件
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var planned = new Dictionary<WorkspaceDef, string>();

            foreach (var w in All)
            {
                if (w.Synthetic && IsEmpty(w))
                    continue;                  // 凭空兜底的空壳：不写盘
                w.Synthetic = false;           // 有内容了 → 从此按普通工作区对待
                var stem = UniqueStem(w.Name, used);
                planned[w] = stem;
                AppConfig.SaveTo(AppConfig.WorkspacePath(stem), Node(w));
            }

            // 2) 清理不再需要的工作区文件（改过名/被删掉的工作区留下旧文件）
            var keep = new HashSet<string>(planned.Values.Select(s => s + ".json"), StringComparer.OrdinalIgnoreCase);
            foreach (var old in KnownFiles.Where(f => !keep.Contains(f)).ToArray())
                AppConfig.TryDelete(Path.Combine(AppConfig.ConfigDir, old));

            KnownFiles.Clear();
            foreach (var file in keep)
                KnownFiles.Add(file);

            // 3) 全局文件：只更新版本与当前工作区，设置项保持原样
            var root = AppConfig.ReadRootOrEmpty();
            var section = AppConfig.GetSection(root);
            section["Version"] = ConfigIO.CurrentVersion;
            if (Active is not null && !(Active.Synthetic && IsEmpty(Active)))
                section["ActiveWorkspace"] = Active.DisplayName;
            AppConfig.Save(root);
        }
        catch
        {
            // 保存失败不影响使用（界面会提示配置目录是否可写）
        }
    }

    /// <summary>工作区是否还是「空壳」：没有服务、也没设根目录。</summary>
    private static bool IsEmpty(WorkspaceDef w)
        => (w.Services?.Count ?? 0) == 0 && string.IsNullOrWhiteSpace(w.Root);

    /// <summary>工作区文件的 JSON 内容（工作区名 → 文件名，其余字段原样）。</summary>
    private static JsonObject Node(WorkspaceDef w)
    {
        var node = JsonSerializer.SerializeToNode(w, AppConfig.WriteOptions) as JsonObject ?? new JsonObject();
        node["Version"] = ConfigIO.CurrentVersion;
        node["Name"] = w.DisplayName;      // 未命名时落盘为实际使用的名字，文件名与名字保持一致
        return node;
    }

    /// <summary>按工作区名生成不冲突的文件名（不含扩展名）。</summary>
    private static string UniqueStem(string? name, HashSet<string> used)
    {
        var stem = AppConfig.WorkspaceFileName(name);
        if (used.Add(stem))
            return stem;
        for (int i = 2; ; i++)
        {
            var candidate = $"{stem} {i}";
            if (used.Add(candidate))
                return candidate;
        }
    }

    // ---------- 内部工具 ----------

    /// <summary>补齐空清单、补全空名称并去重（配置文件手改后也能安全加载）。</summary>
    private static void Normalize(List<WorkspaceDef> list)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in list)
        {
            w.Services ??= new List<ServiceDef>();
            var wanted = string.IsNullOrWhiteSpace(w.Name) ? WorkspaceDef.DefaultName(w.Root) : w.Name.Trim();
            w.Name = UniqueName(wanted, used);
        }
    }

    private static bool SameName(WorkspaceDef? w, string? name)
        => w is not null && !string.IsNullOrWhiteSpace(name)
           && string.Equals(w.DisplayName, name!.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>读字符串键（类型不对/不存在时返回 null，不抛异常）。</summary>
    private static string? ReadString(JsonObject obj, string key)
    {
        try
        {
            return obj[key] is JsonValue value ? value.GetValue<string>() : null;
        }
        catch
        {
            return null;
        }
    }
}
