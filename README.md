# LaunchDeck —— 调试 / 部署工作台

**专门用来「调试 + 部署」的跨平台桌面软件**（macOS / Windows / Linux，Avalonia + .NET 10）：
把**任意技术栈**的项目登记成若干「服务」，在一个窗口里做多进程调试与部署。
工具本身不绑定任何具体项目——工作区（项目）、服务清单、框架类型、部署目标全部来自配置。

> 说明：本软件原名为「调试 / 部署助手（Helper）」，现更名 **LaunchDeck**；
> 旧配置目录 `~/.config/helper` 会在首次启动时自动迁移（原文件保留，见下文）。

## 主要能力

- **多工作区（多项目，可同时运行）**：一个工作区 = 一个项目（一块根目录 + 它自己的一套服务清单），可以配置两个或更多；
  顶部下拉切换只整份换掉左侧服务列表与右侧详情，**不结束**其它工作区在跑的进程——各工作区的调试进程可同时运行，
  下拉里用「● 运行中 N」标出哪些项目还在后台跑，切回来日志与进程原样恢复。
- **多进程调试**：每个服务单独启动 / 停止 / 重启，日志按服务分栏、实时滚动；启动前清理端口残留、清理前端预构建缓存，串行启动并等待端口就绪。
- **框架类型可选**：在「服务设置」里选框架（.NET / Vue / React / Node / Python / Go / Java / 静态站 / 自定义…），
  启动命令、参数、端口、地址、部署方式、基础镜像、构建命令等默认值自动带出；手改过的字段不会被再次切换框架时覆盖。
- **部署**：按框架生成部署脚本（容器类走远端 docker build/run，静态站走本地构建 + 产物上传），
  项目里没有 Dockerfile 时自动生成一份；也支持直接写自定义 bash 脚本。
- **配置导入 / 导出**：把一整套环境（全部工作区 + 各自的服务清单 + 部署配置 + 设置项）存成一个 JSON，换项目/换机器直接导入。

## 快速开始

```bash
# 开发运行
dotnet run

# 打包 macOS 独立应用（自包含，目标机无需装 .NET）→ 默认输出到桌面
./build.sh                # Apple 芯片
./build.sh osx-x64        # Intel

# 其它平台的安装包由 GitHub Actions 自动构建（见「打包与发布」）
```

首次运行会在**用户配置目录**下的 `launchdeck` 文件夹里建立配置：

```
~/.config/launchdeck/       # 或 $XDG_CONFIG_HOME/launchdeck
  appsettings.json          全局设置 + 当前选中的工作区（不放服务清单）
  主站.json                   一个工作区一个文件：名称 / 根目录 / 它自己的服务清单
  后台.json
```

配置写在用户目录里，与程序安装位置无关，`.app` 装到 `/Applications` 也能正常读写。
配置目录为空时，界面会引导用顶部**导入配置**或**管理工作区**起手。

旧布局会在首次启动时自动迁移（原文件保留不动）：更名前放在用户配置目录 `~/.config/helper` 下的配置，
上一版放在**运行目录** `config/` 下的配置，
以及更早放在用户配置目录（macOS `~/Library/Application Support/Helper/appsettings.json`、
Windows `%APPDATA%\Helper`、Linux `$XDG_CONFIG_HOME/Helper`）里的配置。
迁移完成后只读写 `~/.config/launchdeck`。

## 界面速览

- 顶部：**工作区**下拉（当前项目）、**管理工作区**（新增 / 重命名 / 改根目录 / 删除）、**导入配置**、**导出配置**、**服务设置**。
- 左侧：固定的「系统 / 工具日志」格 + 当前工作区的各服务；点选即切换右侧详情。
- 右侧：当前服务的日志与操作（启动 / 停止 / 重启 / 打开页面 / 部署 / 复制 / 清空）。
- 底部：运行计数、自动滚动、打开时自动启动、退出时结束子进程。

## 工作区（多项目）

一个工作区 = 一个项目：

- **根目录**：该工作区所有服务的相对工作目录都相对它解析（也可以直接写绝对路径）。
- **服务清单**：每个工作区各自一套，互不影响；「服务设置」只改当前工作区。
- **文件**：`~/.config/launchdeck/<工作区名>.json`，一个工作区一个文件；改名会同步改名文件，删除工作区会删掉对应文件。

切换工作区（顶部下拉）**立即生效**且**不打断其它工作区**：只把根目录与服务清单换成目标工作区的、并整份换掉左侧列表与右侧详情；
**其它工作区在跑的进程保持运行**（下拉里标「● 运行中 N」，切回来日志与进程原样恢复）。选择会记住（写回
`~/.config/launchdeck/appsettings.json` 的 `LaunchDeck:ActiveWorkspace`）。

同时运行多个工作区时，请让各自的端口不要冲突：启动前会按端口清理残留进程（孤儿/外部实例），端口相同时会互相影响。

初次使用：

1. 装好程序后打开，默认已有一个空的「默认工作区」。
2. 顶部「管理工作区」→ 改名称、**浏览…**选项目根目录 → 保存。
3. 再点「管理工作区 → 添加工作区」加第二个项目（比如另一个仓库），保存后下拉里就有两个。
4. 在下拉里选中某个工作区，用「服务设置」给它加服务（框架类型决定默认命令 / 端口 / 部署方式）。

也可以直接导入一份现成配置（见「配置导入 / 导出」）一次得到多个工作区。

## 框架类型

| Key | 显示名 | 默认命令 / 参数 | 默认端口 | 默认部署方式 |
| --- | --- | --- | --- | --- |
| `dotnet` | .NET / ASP.NET Core | `dotnet watch --no-hot-reload` | 5000 | .NET 容器 |
| `dotnet-console` | .NET 控制台 / Worker | `dotnet watch --no-hot-reload` | — | .NET 容器 |
| `java-spring` | Java / Spring Boot（Maven） | `mvn spring-boot:run` | 8080 | Java 容器 |
| `python-fastapi` | Python / FastAPI | `uvicorn app.main:app --reload …` | 8000 | Python 容器 |
| `python-django` | Python / Django | `python3 manage.py runserver …` | 8000 | Python 容器 |
| `node-api` | Node.js 后端（Express / NestJS） | `npm run start:dev` | 3000 | Node 容器 |
| `go` | Go | `go run .` | 8080 | Go 容器 |
| `rust` | Rust | `cargo run` | 8080 | 不部署 |
| `php` | PHP 内置服务器 | `php -S localhost:8000 -t public` | 8000 | 不部署 |
| `vue` | Vue 3（Vite） | `npm run dev` | 5173 | 静态站 |
| `react` | React（Vite） | `npm run dev` | 5173 | 静态站 |
| `angular` | Angular | `npm start` | 4200 | 静态站 |
| `next` | Next.js（SSR） | `npm run dev` | 3000 | Node 容器 |
| `nuxt` | Nuxt（SSR） | `npm run dev` | 3000 | Node 容器 |
| `svelte` | Svelte / SvelteKit | `npm run dev` | 5173 | 静态站 |
| `web` | 前端（通用 npm 工程） | `npm run dev` | 3000 | 静态站 |
| `static` | 静态站点（本地预览） | `python3 -m http.server 8000` | 8000 | 静态站 |
| `custom` | 自定义 / 其它 | 全部手填 | — | 不部署 |

新增技术栈只需在 `Frameworks.cs` 的 `Frameworks.All` 里加一条档案，界面下拉与部署流程自动支持。

## 配置文件结构

日常是「一个工作区一个文件」，都在 `~/.config/launchdeck` 下。

**全局设置：`~/.config/launchdeck/appsettings.json`**（不放服务清单）

```jsonc
{
  "LaunchDeck": {
    "Version": 3,
    "ActiveWorkspace": "主站",    // 当前选中的工作区（界面下拉的初值）
    "AutoScroll": true,
    "AutoStartOnOpen": false,
    "KillOnExit": true
  }
}
```

**一个工作区：`~/.config/launchdeck/主站.json`**（文件名 = 工作区名）

```jsonc
{
  "Version": 3,
  "Name": "主站",                           // 界面显示名，同时决定文件名
  "Root": "/path/to/site",                  // 本工作区根目录
  "Services": [
    {
      "Id": "api",                          // 标识；容器名/远端目录名的默认值
      "Title": "主站后端",
      "Notes": "备注（界面显示）",
      "Framework": "dotnet",                // 框架类型 → Frameworks.cs 的档案 Key
      "WorkingDirectory": "src/Api",        // 相对本工作区根，或绝对路径
      "Command": "dotnet",                  // 留空则用框架默认
      "Arguments": "watch --no-hot-reload",
      "Url": "http://localhost:5000",       // 「打开页面」按钮的地址
      "AutoStart": true,
      "Ports": [ 5000 ],                    // 启动前清理、串行启动等待就绪
      "Deploy": {
        "Kind": "dotnetContainer",          // 留空 = 按框架默认
        "Name": "api",                      // 留空 = 用 Id
        "Host": "root@1.2.3.4",             // 环境变量 DEPLOY_HOST 优先
        "Port": 5000,                       // 容器内端口，留空 = 首个端口
        "Target": "/root/caddy/site",       // 静态站的远端目录
        "Entry": "{Project}.dll",           // 容器入口（dll / js / jar），支持 {Project} 占位
        "BuildCommand": "npm run build",
        "OutputDir": "dist",
        "InstallCommand": "npm install",
        "BaseImage": "mcr.microsoft.com/dotnet/aspnet:10.0",
        "ExtraCaps": "--cap-add NET_ADMIN --security-opt seccomp=unconfined",
        "Env": "TZ=Asia/Shanghai KEY=VALUE",
        "RemoteRoot": "/root/deploy",
        "Script": "…"                       // Kind=自定义脚本 时执行的 bash 片段
      }
    }
  ]
}
```

`Deploy` 里**只要写需要偏离框架默认的字段**，其余留空即可。
把某个工作区文件拷给别人 / 换机，用「导入配置」选它即可（按名称新增或替换那一个工作区）。

旧版本的配置是单个 `Helper:WorkspaceRoot` + `Helper:Services`（存在用户配置目录）：
新版本首次启动会读一次，迁移成 `~/.config/launchdeck/<根目录名>.json` 一个工作区，服务清单与部署配置原样保留；
旧文件不动（可自行删除）。

## 配置导入 / 导出

- **导出配置**：把全部工作区与设置项打包成<b>单文件</b>（`{ "LaunchDeck": { …, "Workspaces": [ … ] } }`），便于备份 / 换机 / 分享。
- **导入配置**：
  - 文件里带 `Workspaces`（整份导出）→ **整份替换**当前全部工作区与设置项；
  - 文件是<b>单个工作区</b>（本工具的 `~/.config/launchdeck/<名>.json`，或旧版 `WorkspaceRoot` + `Services`）→ 按名称**新增或替换那一个**，其它工作区不动。
- 导入后**立即生效**（有进程在跑会先确认能否结束），`LaunchDeck` 节以外的内容不动。
- 兼容更名前 `Helper` 节写出的旧导出文件。

## 部署

部署依赖本地 `bash` / `ssh` / `tar`（Windows 请用 WSL），远端为已装 `docker` 的 Linux 主机。

| 部署方式 | 流程 |
| --- | --- |
| `dotnetContainer` | 本地 `dotnet publish -r linux-x64` → 上传产物 → 远端 `docker build` 重建容器 |
| `nodeContainer` / `pythonContainer` | 上传源码（排除 node_modules 等）→ 远端 docker build/run |
| `goContainer` / `javaContainer` | 上传源码 → 远端多阶段构建（go build / maven）→ 运行 |
| `staticSite` | 本地安装依赖 + 构建 → 上传产物目录到远端目录（由 Caddy/Nginx 托管） |
| `customScript` | 直接执行配置里写的 bash 片段（工作目录 = 工作区根） |

- 远端目录：`<RemoteRoot>/<Name>`（默认 `/root/deploy/<Name>`），容器日志目录 `/root/<Name>` 挂到容器 `/logs`。
- 环境变量：`DEPLOY_HOST`（覆盖配置里的主机）、`DEPLOY_BASE_IMAGE` 语义由配置的 `BaseImage` 取代。
- 项目里存在 `Dockerfile` 就用自带的；否则按框架生成一份（基础镜像通过 `--build-arg RUNTIME_IMAGE=…` 传入，拉取失败会自动回退镜像源）。

## 打包与发布

**本机打包 macOS 应用**（见上文 `./build.sh`）：发布为 self-contained，`.app` 内置 .NET 运行时，目标机无需安装 .NET。
组装逻辑在 `packaging/macos/make-app.sh`（`build.sh` 与 CI 共用），图标取 `assets/AppIcon.icns`，最后做 ad-hoc 签名。

**GitHub Actions 自动发布三平台安装包**（`.github/workflows/release.yml`），两种触发方式：

**方式一：自动累加版本号（推荐）** —— 在 Actions 页面手动触发 `Release` 工作流，选择累加方式（`patch` 默认 / `minor` / `major`）。
CI 会取最新的 `v*` 标签作为基准自动算出新版本号，构建后自动打标签并创建 Release（还没有任何标签时以 `LaunchDeck.csproj` 的 `<Version>` 为基准）：

```
v3.1.0  --patch-->  v3.1.1
        --minor-->  v3.2.0
        --major-->  v4.0.0
```

**方式二：手动指定标签** —— 自己打 `v*` 标签并推送，CI 用该标签的版本号构建并创建 Release：

```bash
git tag v3.1.0
git push origin v3.1.0
```

> 版本号以 git tag 为准：CI 会用 `-p:Version=` 覆盖 `LaunchDeck.csproj` 里的 `<Version>`，并把版本号写进 macOS `Info.plist`（`CFBundleShortVersionString` / `CFBundleVersion`）。`.csproj` 中的值只作为「还没有标签时」的起始基准，平时无需手动改。

产出（附在对应 Release 下）：

| 平台 | 产物 | 形态 |
| --- | --- | --- |
| Windows x64 | `LaunchDeck-win-x64.zip` | 解压后双击 `LaunchDeck.exe` |
| macOS（Apple 芯片 / Intel） | `LaunchDeck-osx-arm64.zip` / `LaunchDeck-osx-x64.zip` | 解压得到 `LaunchDeck.app`，拖进「应用程序」 |
| Linux x64 | `LaunchDeck-linux-x64.tar.gz` | 解压后运行 `./LaunchDeck` |

全部产物均为 self-contained（含 .NET 运行时），目标机无需另装 .NET。

## 目录结构

```
Frameworks.cs               框架档案目录（技术栈 → 调试/部署默认值）
Workspaces.cs               工作区（= 项目）：WorkspaceDef + 工作区集合读写/迁移/当前选择
WorkspaceRuntime.cs         一个工作区的运行时（会话/视图/根目录）+ 下拉项（含「运行中」标记）
ServiceDefs.cs              ServiceDef（服务项）与 DeployConfig（部署配置）
ServiceSession.cs           单个进程的启动/结束/日志转发、端口清理
DeployRunner.cs             按框架/部署方式生成并执行部署脚本
ServiceSettingsWindow.*     服务设置（改当前工作区的服务：框架下拉 + 部署配置）
WorkspaceSettingsWindow.*   工作区管理（新增 / 重命名 / 改根目录 / 删除）
MainWindow.*                主窗口（工作区下拉与即时切换、导入导出、服务列表与详情）
ConfigIO.cs / AppConfig.cs  配置读写、导入导出、用户配置目录（~/.config/launchdeck）的路径与首次准备
ObservableSession.cs        进程状态 → 界面绑定
SessionView.* / SystemLogView.*  日志面板
LaunchDeck.csproj           主工程（AssemblyName = LaunchDeck，输出 exe / .app / 可执行文件）
build.sh                    本机打包 macOS 应用
packaging/macos/            macOS .app 组装脚本与 Info.plist 模板
.github/workflows/release.yml  三平台（Windows / macOS / Linux）自动发布流程
assets/AppIcon.svg          应用图标源文件（终端 >_ + 起飞火箭）
```
