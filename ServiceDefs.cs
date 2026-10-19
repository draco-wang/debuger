using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LaunchDeck;

/// <summary>
/// 一个服务项的部署配置。所有字段留空即按所选框架（<see cref="Frameworks"/>）的默认值执行，
/// 只有需要偏离默认时才写值——这样同一套部署流程能适配任意技术栈。
/// </summary>
public sealed class DeployConfig
{
    /// <summary>是否可部署；留空（null）= 按框架默认（框架给了部署方式即可部署）。</summary>
    public bool? Enabled { get; set; }

    /// <summary>部署方式（<see cref="DeployKinds"/>）；留空 = 按框架默认。</summary>
    public string Kind { get; set; } = "";

    /// <summary>远端应用/容器名；留空 = 用服务 Id。</summary>
    public string Name { get; set; } = "";

    /// <summary>部署主机，如 root@1.2.3.4；留空 = 读环境变量 DEPLOY_HOST。</summary>
    public string Host { get; set; } = "";

    /// <summary>容器内监听端口；留空 = 用服务项的第一个端口。</summary>
    public int? Port { get; set; }

    /// <summary>静态站点的远端目录（如 /root/caddy/mysite）。</summary>
    public string Target { get; set; } = "";

    /// <summary>容器入口：dll / js / jar；留空 = 按框架默认（支持 {Project} 占位）。</summary>
    public string Entry { get; set; } = "";

    /// <summary>本地构建命令；留空 = 按框架默认（如 npm run build）。</summary>
    public string BuildCommand { get; set; } = "";

    /// <summary>构建产物目录（相对项目目录）；留空 = 按框架默认（如 dist）。</summary>
    public string OutputDir { get; set; } = "";

    /// <summary>依赖安装命令；留空 = 按框架默认（如 npm install / pip install -r requirements.txt）。</summary>
    public string InstallCommand { get; set; } = "";

    /// <summary>运行时基础镜像；留空 = 按框架默认。</summary>
    public string BaseImage { get; set; } = "";

    /// <summary>docker run 的额外参数（如 --cap-add NET_ADMIN --security-opt seccomp=unconfined）。</summary>
    public string ExtraCaps { get; set; } = "";

    /// <summary>传给容器的额外环境变量，形如 <c>KEY=VALUE KEY2=VALUE2</c>。</summary>
    public string Env { get; set; } = "";

    /// <summary>远端部署根目录；留空 = /root/deploy。</summary>
    public string RemoteRoot { get; set; } = "";

    /// <summary>部署方式选「自定义脚本」时执行的脚本片段（bash，工作目录为工作区根）。</summary>
    public string Script { get; set; } = "";
}

/// <summary>
/// 一个调试进程的定义——启动命令、参数、工作目录、部署方式都在这里结构化配置。
/// ---------- 唯一来源：工作区配置文件 ----------
/// 清单读自用户配置目录（<c>~/.config/LaunchDeck/&lt;工作区名&gt;.json</c>）里当前工作区的 <c>Services</c> 数组，
/// 也可用主窗口的「导入配置 / 导出配置」整份读写。
/// 代码不内置默认清单——文件缺失/为空即无服务（界面会引导导入或新建）。
/// 选定 <see cref="Framework"/> 后，命令/参数/端口/部署方式的默认值来自 <see cref="Frameworks"/> 档案；
/// 本类里显式填写的字段优先于档案默认值。
/// </summary>
public sealed class ServiceDef
{
    /// <summary>标识（界面/配置内区分用，同时作为容器名与远端目录名的默认值）。</summary>
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>备注（界面显示用）。</summary>
    public string Notes { get; set; } = "";

    /// <summary>框架类型（<see cref="Frameworks"/> 里的档案 Key）；留空按自定义处理。</summary>
    public string Framework { get; set; } = "";

    /// <summary>工作目录：相对工作区根，也可以直接写绝对路径。</summary>
    public string WorkingDirectory { get; set; } = "";

    /// <summary>
    /// 启动命令：<c>dotnet</c> 直接执行 dotnet（Windows 上优先 Program Files 里的 dotnet.exe）；
    /// 其它命令（<c>npm</c> / <c>node</c> / <c>pnpm</c> / <c>go</c> …）经平台 shell 执行
    /// （Windows <c>cmd.exe /d /c</c>，macOS/Linux <c>/bin/sh -c</c>），以便解析 npm.cmd 与 PATH。
    /// </summary>
    public string Command { get; set; } = "";

    /// <summary>命令参数，如 <c>watch --no-hot-reload</c> / <c>run dev</c>。</summary>
    public string Arguments { get; set; } = "";

    /// <summary>页面上「打开页面」按钮的地址；非 HTTP 服务留空。</summary>
    public string? Url { get; set; }

    /// <summary>勾选后「全部启动」/「打开时自动启动」会拉起本服务。</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// 启动前自动安装依赖：工程里有 <c>package.json</c> 但 <c>node_modules</c> 不存在（或为空）时，
    /// 先执行安装命令（<see cref="DeployConfig.InstallCommand"/> → 框架默认 → 按 lockfile/包管理器推导的
    /// <c>npm install</c> / <c>pnpm install</c> …），成功后再启动进程；安装失败则中止启动。
    /// </summary>
    public bool AutoInstall { get; set; } = true;

    /// <summary>该服务占用的端口：启动前清理残留监听、串行启动时等就绪、容器端口默认取第一个。</summary>
    public int[] Ports { get; set; } = Array.Empty<int>();

    private DeployConfig _deploy = new();

    /// <summary>部署配置（缺省为空对象 = 全按框架默认）。</summary>
    public DeployConfig Deploy
    {
        get => _deploy;
        set => _deploy = value ?? new DeployConfig();
    }

    // ---------- 计算属性（不写回配置文件） ----------

    /// <summary>所选框架档案（未知/为空时为「自定义」档案）。</summary>
    [JsonIgnore]
    public FrameworkProfile Profile => Frameworks.Get(Framework);

    /// <summary>是否 dotnet 命令（决定是否直接执行 dotnet 与注入 ASPNETCORE_ENVIRONMENT）。</summary>
    [JsonIgnore]
    public bool IsDotNet => string.Equals((Command ?? "").Trim(), "dotnet", StringComparison.OrdinalIgnoreCase);

    /// <summary>展示用整条命令行（计算属性，不写回配置文件）。</summary>
    [JsonIgnore]
    public string CommandLine => $"{Command} {Arguments}".Trim();

    /// <summary>实际生效的部署方式：服务项里填了就用它，否则用框架默认。</summary>
    [JsonIgnore]
    public string DeployKind => Frameworks.ResolveDeployKind(this);

    /// <summary>该服务是否可部署：未显式关闭、且部署方式不是「不部署」。</summary>
    [JsonIgnore]
    public bool CanDeploy
        => (Deploy.Enabled ?? true) && !string.Equals(DeployKind, DeployKinds.None, StringComparison.OrdinalIgnoreCase);

    /// <summary>部署时使用的名称（容器名/远端目录名）：配置留空则用 Id。</summary>
    [JsonIgnore]
    public string DeployName => string.IsNullOrWhiteSpace(Deploy.Name) ? (Id ?? "") : Deploy.Name.Trim();

    /// <summary>容器内端口：配置留空则取服务项的第一个端口（没有则为 0）。</summary>
    [JsonIgnore]
    public int DeployPort => Deploy.Port ?? (Ports is { Length: > 0 } ? Ports[0] : 0);

    /// <summary>用<b>当前</b>工作区的根解析工作目录（单工作区场景，如部署）。</summary>
    public string ResolveWorkDir() => ResolveWorkDir(AppState.WorkspaceRoot);

    /// <summary>
    /// 工作目录的绝对路径：绝对路径原样使用，相对路径拼在传入的工作区根下。
    /// 多工作区同时运行时，每个会话传<b>自己工作区</b>的根（见 <see cref="ServiceSession"/>），
    /// 而不是全局的 <see cref="AppState.WorkspaceRoot"/>。
    /// </summary>
    public string ResolveWorkDir(string? root)
    {
        var dir = WorkingDirectory ?? "";
        if (Path.IsPathRooted(dir))
            return dir;
        var r = (root ?? "").Trim().TrimEnd('\\', '/');
        return r.Length == 0 ? dir : Path.Combine(r, dir);
    }

    /// <summary>工程名：用<b>当前</b>工作区的根解析（单工作区场景）。</summary>
    [JsonIgnore]
    public string ProjectName => ProjectNameFor(AppState.WorkspaceRoot);

    /// <summary>
    /// 工程名（带工作区根参数）：用于把部署入口里的 <c>{Project}</c>（如 <c>{Project}.dll</c>）替换成真实名称。
    /// 优先取目录里的第一个 *.csproj / *.fsproj 名，其次目录名。
    /// </summary>
    public string ProjectNameFor(string? root)
    {
        var dir = ResolveWorkDir(root);
        try
        {
            if (Directory.Exists(dir))
            {
                var proj = Directory.EnumerateFiles(dir, "*.csproj")
                    .Concat(Directory.EnumerateFiles(dir, "*.fsproj"))
                    .Select(Path.GetFileNameWithoutExtension)
                    .FirstOrDefault(n => !string.IsNullOrEmpty(n));
                if (!string.IsNullOrEmpty(proj))
                    return proj!;
            }
        }
        catch
        {
            // 目录不可读：退回目录名
        }
        var name = Path.GetFileName(dir.TrimEnd('\\', '/'));
        return string.IsNullOrWhiteSpace(name) ? (Id ?? "") : name;
    }

    // ---------- 当前清单（由 <see cref="Workspaces"/> 按当前工作区注入） ----------

    /// <summary>
    /// 当前工作区的服务清单：<c>~/.config/LaunchDeck/&lt;工作区名&gt;.json</c> 的 <c>Services</c> 数组
    /// （文件读写见 <see cref="Workspaces"/>）。
    /// 由 <see cref="Workspaces"/> 在启动、切换工作区、保存服务设置时通过 <see cref="SetAll"/> 注入。
    /// </summary>
    public static IReadOnlyList<ServiceDef> All { get; private set; } = Array.Empty<ServiceDef>();

    /// <summary>由 <see cref="Workspaces"/> 调用：把当前工作区的服务清单设为生效清单。</summary>
    internal static void SetAll(IEnumerable<ServiceDef> defs)
        => All = defs as IReadOnlyList<ServiceDef> ?? defs.ToList();

    /// <summary>把 JSON 数组节点解析为服务列表（不是数组/为空则返回空列表）。</summary>
    internal static List<ServiceDef> FromNode(JsonNode? node)
        => node is JsonArray array
            ? array.Deserialize<List<ServiceDef>>(AppConfig.ReadOptions) ?? new List<ServiceDef>()
            : new List<ServiceDef>();

    /// <summary>把服务列表序列化为 JSON 数组节点（写回 appsettings.json 用）。</summary>
    internal static JsonArray ToNode(IEnumerable<ServiceDef> defs)
        => JsonSerializer.SerializeToNode(defs, AppConfig.WriteOptions) as JsonArray ?? new JsonArray();
}
