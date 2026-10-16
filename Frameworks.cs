using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LaunchDeck;

/// <summary>部署方式下拉项（键 + 显示名）。</summary>
public sealed class DeployKindOption
{
    /// <summary>写入配置的取值。</summary>
    public required string Key { get; init; }

    /// <summary>界面显示名。</summary>
    public required string Title { get; init; }

    public override string ToString() => Title;
}

/// <summary>部署方式标识（服务项的 Deploy.Kind 与框架档案的 DeployKind 共用同一套取值）。</summary>
public static class DeployKinds
{
    /// <summary>留空：按所选框架的默认部署方式。</summary>
    public const string ByFramework = "";

    /// <summary>不部署（界面上不出现「部署」按钮）。</summary>
    public const string None = "none";

    /// <summary>.NET：本地 publish → 上传 → 远端 docker build/run。</summary>
    public const string DotNetContainer = "dotnetContainer";

    /// <summary>Node：上传源码 → 远端 docker build/run。</summary>
    public const string NodeContainer = "nodeContainer";

    /// <summary>Python：上传源码 → 远端 docker build/run。</summary>
    public const string PythonContainer = "pythonContainer";

    /// <summary>Go：远端 docker 多阶段构建（go build）后运行。</summary>
    public const string GoContainer = "goContainer";

    /// <summary>Java：远端 docker 多阶段构建（maven）后运行。</summary>
    public const string JavaContainer = "javaContainer";

    /// <summary>前端静态站：本地构建 → 上传产物目录到远端（由 Caddy/Nginx 托管）。</summary>
    public const string StaticSite = "staticSite";

    /// <summary>自定义脚本：直接执行服务项里写的部署脚本片段。</summary>
    public const string CustomScript = "customScript";

    /// <summary>下拉可选的全部部署方式。</summary>
    public static readonly IReadOnlyList<DeployKindOption> All = new DeployKindOption[]
    {
        new() { Key = ByFramework, Title = "按框架默认" },
        new() { Key = None, Title = "不部署" },
        new() { Key = DotNetContainer, Title = ".NET 容器（publish + docker）" },
        new() { Key = NodeContainer, Title = "Node 容器（build + docker）" },
        new() { Key = PythonContainer, Title = "Python 容器（docker）" },
        new() { Key = GoContainer, Title = "Go 容器（多阶段构建）" },
        new() { Key = JavaContainer, Title = "Java 容器（maven 多阶段构建）" },
        new() { Key = StaticSite, Title = "静态站（构建产物上传）" },
        new() { Key = CustomScript, Title = "自定义脚本" },
    };

    /// <summary>按键取下拉项；未知键回退「按框架默认」。</summary>
    public static DeployKindOption Get(string? key)
        => All.FirstOrDefault(o => string.Equals(o.Key, key ?? "", StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// <summary>取显示名；未知取值原样返回。</summary>
    public static string TitleOf(string? key)
    {
        var option = All.FirstOrDefault(o => string.Equals(o.Key, key ?? "", StringComparison.OrdinalIgnoreCase));
        return option?.Title ?? (key ?? "");
    }
}

/// <summary>
/// 框架档案：一种应用技术栈在「调试」与「部署」两方面的默认约定。
/// ---------- 唯一来源：<see cref="Frameworks.All"/> ----------
/// 服务项只需选定框架（Services[].Framework），命令、参数、端口、部署方式等默认值都从这里取；
/// 服务项里显式填写的值优先于档案默认值（见 <see cref="ServiceDef"/> 上的 Resolve* 方法）。
/// 新增一种技术栈只需在本文件加一条档案，界面下拉与部署流程自动支持。
/// </summary>
public sealed class FrameworkProfile
{
    /// <summary>框架标识（写入 appsettings.json 的 Services[].Framework）。</summary>
    public required string Key { get; init; }

    /// <summary>界面显示名。</summary>
    public required string Title { get; init; }

    /// <summary>下拉列表分组：后端 / 前端 / 其它。</summary>
    public string Group { get; init; } = "其它";

    /// <summary>默认启动命令（dotnet / npm / go …）。</summary>
    public string Command { get; init; } = "";

    /// <summary>默认启动参数（watch --no-hot-reload / run dev …）。</summary>
    public string Arguments { get; init; } = "";

    /// <summary>默认调试端口（0 = 无默认，需自行填写）。</summary>
    public int Port { get; init; }

    /// <summary>是否后端进程（决定是否注入开发环境变量）。</summary>
    public bool Backend { get; init; }

    /// <summary>是否前端工程（启动前清理 Vite 预构建缓存）。</summary>
    public bool Frontend { get; init; }

    /// <summary>启动前注入的进程环境变量（如 ASPNETCORE_ENVIRONMENT=Development）。</summary>
    public Dictionary<string, string> Environment { get; init; } = new();

    /// <summary>默认部署方式（<see cref="DeployKinds"/> 之一）。</summary>
    public string DeployKind { get; init; } = DeployKinds.None;

    /// <summary>部署时本地构建命令（前端 npm run build；后端多为空）。</summary>
    public string BuildCommand { get; init; } = "";

    /// <summary>构建产物目录（相对项目目录），如 dist。</summary>
    public string OutputDir { get; init; } = "";

    /// <summary>容器入口占位（{Project} 会被替换为工程名），部署配置留空时使用。</summary>
    public string Entry { get; init; } = "";

    /// <summary>运行时基础镜像（容器类部署的默认值）。</summary>
    public string BaseImage { get; init; } = "";

    /// <summary>包管理器（npm / pnpm / yarn / bun），生成安装与构建命令用。</summary>
    public string PackageManager { get; init; } = "";

    /// <summary>依赖安装命令（留空则按 <see cref="PackageManager"/> 推导）。</summary>
    public string InstallCommand { get; init; } = "";

    /// <summary>工程特征文件（按目录探测框架用，支持 * 通配）。</summary>
    public string[] Markers { get; init; } = Array.Empty<string>();
}

/// <summary>框架档案目录：内置全部受支持的技术栈，并提供按目录探测能力。</summary>
public static class Frameworks
{
    /// <summary>「自定义」框架的标识：不套用任何默认值。</summary>
    public const string CustomKey = "custom";

    /// <summary>内置框架档案（下拉列表顺序即此顺序）。</summary>
    public static readonly IReadOnlyList<FrameworkProfile> All = new FrameworkProfile[]
    {
        // ---------------- 后端 ----------------
        new()
        {
            Key = "dotnet",
            Title = ".NET / ASP.NET Core",
            Group = "后端",
            Command = "dotnet",
            Arguments = "watch --no-hot-reload",
            Port = 5000,
            Backend = true,
            Environment = { ["ASPNETCORE_ENVIRONMENT"] = "Development" },
            DeployKind = DeployKinds.DotNetContainer,
            Entry = "{Project}.dll",
            BaseImage = "mcr.microsoft.com/dotnet/aspnet:10.0",
            Markers = new[] { "*.csproj", "*.fsproj", "*.sln" },
        },
        new()
        {
            Key = "dotnet-console",
            Title = ".NET 控制台 / Worker（无 HTTP）",
            Group = "后端",
            Command = "dotnet",
            Arguments = "watch --no-hot-reload",
            Backend = true,
            Environment = { ["DOTNET_ENVIRONMENT"] = "Development" },
            DeployKind = DeployKinds.DotNetContainer,
            Entry = "{Project}.dll",
            BaseImage = "mcr.microsoft.com/dotnet/runtime:10.0",
            Markers = new[] { "*.csproj" },
        },
        new()
        {
            Key = "java-spring",
            Title = "Java / Spring Boot（Maven）",
            Group = "后端",
            Command = "mvn",
            Arguments = "spring-boot:run",
            Port = 8080,
            Backend = true,
            Environment = { ["SPRING_PROFILES_ACTIVE"] = "dev" },
            DeployKind = DeployKinds.JavaContainer,
            BuildCommand = "mvn -q package -DskipTests",
            OutputDir = "target",
            BaseImage = "eclipse-temurin:21-jre",
            Markers = new[] { "pom.xml" },
        },
        new()
        {
            Key = "python-fastapi",
            Title = "Python / FastAPI（uvicorn）",
            Group = "后端",
            Command = "uvicorn",
            Arguments = "app.main:app --reload --host 0.0.0.0 --port 8000",
            Port = 8000,
            Backend = true,
            Environment = { ["PYTHONUNBUFFERED"] = "1" },
            DeployKind = DeployKinds.PythonContainer,
            Entry = "app.main:app",
            InstallCommand = "pip install -r requirements.txt",
            BaseImage = "python:3.12-slim",
            Markers = new[] { "requirements.txt", "pyproject.toml", "Pipfile" },
        },
        new()
        {
            Key = "python-django",
            Title = "Python / Django",
            Group = "后端",
            Command = "python3",
            Arguments = "manage.py runserver 0.0.0.0:8000",
            Port = 8000,
            Backend = true,
            Environment = { ["PYTHONUNBUFFERED"] = "1", ["DJANGO_DEBUG"] = "1" },
            DeployKind = DeployKinds.PythonContainer,
            Entry = "config.wsgi:application",
            InstallCommand = "pip install -r requirements.txt",
            BaseImage = "python:3.12-slim",
            Markers = new[] { "manage.py" },
        },
        new()
        {
            Key = "node-api",
            Title = "Node.js 后端（Express / NestJS）",
            Group = "后端",
            Command = "npm",
            Arguments = "run start:dev",
            Port = 3000,
            Backend = true,
            Environment = { ["NODE_ENV"] = "development" },
            DeployKind = DeployKinds.NodeContainer,
            BuildCommand = "npm run build",
            Entry = "dist/main.js",
            PackageManager = "npm",
            BaseImage = "node:22-alpine",
            Markers = new[] { "package.json" },
        },
        new()
        {
            Key = "go",
            Title = "Go",
            Group = "后端",
            Command = "go",
            Arguments = "run .",
            Port = 8080,
            Backend = true,
            DeployKind = DeployKinds.GoContainer,
            BaseImage = "golang:1.23",
            Markers = new[] { "go.mod" },
        },
        new()
        {
            Key = "rust",
            Title = "Rust（cargo）",
            Group = "后端",
            Command = "cargo",
            Arguments = "run",
            Port = 8080,
            Backend = true,
            DeployKind = DeployKinds.None,
            Markers = new[] { "Cargo.toml" },
        },
        new()
        {
            Key = "php",
            Title = "PHP 内置服务器",
            Group = "后端",
            Command = "php",
            Arguments = "-S localhost:8000 -t public",
            Port = 8000,
            Backend = true,
            DeployKind = DeployKinds.None,
            Markers = new[] { "composer.json", "index.php" },
        },

        // ---------------- 前端 ----------------
        new()
        {
            Key = "vue",
            Title = "Vue 3（Vite）",
            Group = "前端",
            Command = "npm",
            Arguments = "run dev",
            Port = 5173,
            Frontend = true,
            DeployKind = DeployKinds.StaticSite,
            BuildCommand = "npm run build",
            OutputDir = "dist",
            PackageManager = "npm",
            // 用 App.vue 这类强特征识别：vite.config.ts 在 Vue / React 项目里都可能出现，
            // 放在这里会把 React+Vite 误判成 Vue。
            Markers = new[] { "src/App.vue", "vue.config.js" },
        },
        new()
        {
            Key = "react",
            Title = "React（Vite）",
            Group = "前端",
            Command = "npm",
            Arguments = "run dev",
            Port = 5173,
            Frontend = true,
            DeployKind = DeployKinds.StaticSite,
            BuildCommand = "npm run build",
            OutputDir = "dist",
            PackageManager = "npm",
            Markers = new[] { "src/App.tsx", "src/App.jsx" },
        },
        new()
        {
            Key = "angular",
            Title = "Angular",
            Group = "前端",
            Command = "npm",
            Arguments = "start",
            Port = 4200,
            Frontend = true,
            DeployKind = DeployKinds.StaticSite,
            BuildCommand = "npm run build",
            OutputDir = "dist",
            PackageManager = "npm",
            Markers = new[] { "angular.json" },
        },
        new()
        {
            Key = "next",
            Title = "Next.js（SSR）",
            Group = "前端",
            Command = "npm",
            Arguments = "run dev",
            Port = 3000,
            Frontend = true,
            DeployKind = DeployKinds.NodeContainer,
            BuildCommand = "npm run build",
            Entry = ".next/standalone/server.js",
            PackageManager = "npm",
            BaseImage = "node:22-alpine",
            Markers = new[] { "next.config.js", "next.config.mjs", "next.config.ts" },
        },
        new()
        {
            Key = "nuxt",
            Title = "Nuxt（SSR）",
            Group = "前端",
            Command = "npm",
            Arguments = "run dev",
            Port = 3000,
            Frontend = true,
            DeployKind = DeployKinds.NodeContainer,
            BuildCommand = "npm run build",
            Entry = ".output/server/index.mjs",
            PackageManager = "npm",
            BaseImage = "node:22-alpine",
            Markers = new[] { "nuxt.config.ts", "nuxt.config.js" },
        },
        new()
        {
            Key = "svelte",
            Title = "Svelte / SvelteKit",
            Group = "前端",
            Command = "npm",
            Arguments = "run dev",
            Port = 5173,
            Frontend = true,
            DeployKind = DeployKinds.StaticSite,
            BuildCommand = "npm run build",
            OutputDir = "build",
            PackageManager = "npm",
            Markers = new[] { "svelte.config.js" },
        },
        new()
        {
            Key = "web",
            Title = "前端（通用 npm 工程）",
            Group = "前端",
            Command = "npm",
            Arguments = "run dev",
            Port = 3000,
            Frontend = true,
            DeployKind = DeployKinds.StaticSite,
            BuildCommand = "npm run build",
            OutputDir = "dist",
            PackageManager = "npm",
            Markers = new[] { "package.json" },
        },

        // ---------------- 其它 ----------------
        new()
        {
            Key = "static",
            Title = "静态站点（本地 HTTP 预览）",
            Group = "其它",
            Command = "python3",
            Arguments = "-m http.server 8000",
            Port = 8000,
            DeployKind = DeployKinds.StaticSite,
            OutputDir = "dist",
            Markers = new[] { "index.html" },
        },
        new()
        {
            Key = CustomKey,
            Title = "自定义 / 其它（全部手填）",
            Group = "其它",
            DeployKind = DeployKinds.None,
        },
    };

    /// <summary>按标识取档案；未知标识返回自定义档案（不套默认值）。</summary>
    public static FrameworkProfile Get(string? key)
        => All.FirstOrDefault(f => string.Equals(f.Key, key ?? "", StringComparison.OrdinalIgnoreCase))
           ?? All.First(f => f.Key == CustomKey);

    /// <summary>把框架与部署方式解析成实际生效的部署方式（空值按框架默认）。</summary>
    public static string ResolveDeployKind(ServiceDef def)
    {
        var configured = def.Deploy?.Kind ?? "";
        if (configured.Length > 0)
            return configured;
        return Get(def.Framework).DeployKind;
    }

    /// <summary>
    /// 按工作目录里的特征文件猜框架（找不到返回 null，由调用方决定是否保留原选择）。
    /// 先匹配更具体的档案（前端框架在通用档案之前），避免 package.json 把 Vue 项目判成通用前端。
    /// </summary>
    public static FrameworkProfile? Detect(string workDir)
    {
        if (string.IsNullOrWhiteSpace(workDir) || !Directory.Exists(workDir))
            return null;

        foreach (var profile in All.Where(f => f.Markers.Length > 0))
        {
            foreach (var marker in profile.Markers)
            {
                try
                {
                    if (marker.IndexOf('*') >= 0)
                    {
                        if (Directory.EnumerateFiles(workDir, marker).Any())
                            return profile;
                    }
                    else if (File.Exists(Path.Combine(workDir, marker))
                             || Directory.Exists(Path.Combine(workDir, marker)))
                    {
                        return profile;
                    }
                }
                catch
                {
                    // 目录不可读：跳过该档案
                }
            }
        }
        return null;
    }
}
