using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LaunchDeck;

public enum SessionState
{
    Stopped,
    Starting,
    /// <summary>启动前正在安装依赖（Node 工程缺 node_modules 时）。</summary>
    Installing,
    Running,
    Stopping,
}

/// <summary>
/// 管理单个调试进程：启动（含 dotnet watch / npm）、结束整棵进程树、重启（结束并重新构建启动）、
/// 把 stdout/stderr 转发为行事件。所有事件可能从后台线程触发，UI 需自行 marshal。
/// 跨平台：
///   - Windows：前端命令经 cmd.exe 启动，结束用 taskkill /T /F；
///   - macOS / Linux：前端命令经 /bin/sh -c 启动，结束用 ps 快照遍历进程树后 kill TERM/KILL。
/// </summary>
public sealed class ServiceSession
{
    private static readonly Regex AnsiRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);

    private readonly SemaphoreSlim _opGate = new(1, 1);
    private readonly Func<string>? _rootProvider;
    private Process? _proc;

    /// <summary>启动前依赖安装进程（主进程尚未启动时用于「停止」中断安装）。</summary>
    private Process? _installProc;

    /// <summary>本次会话里是否已成功安装过依赖（避免反复启动时重复 npm install）。</summary>
    private bool _dependenciesEnsured;

    /// <summary>安装依赖期间点了「停止」：启动流程据此中止，不再接着拉起主进程。</summary>
    private bool _launchCancelled;
    private bool _killRequested;

    public ServiceDef Def { get; }

    /// <summary>
    /// 本会话所属工作区的根目录。多工作区同时运行时由 <see cref="WorkspaceRuntime"/> 注入
    /// （每次启动/重启都取最新值），相对工作目录据此解析，不读全局的 <see cref="AppState.WorkspaceRoot"/>。
    /// </summary>
    public string WorkspaceRoot => (_rootProvider?.Invoke() ?? AppState.WorkspaceRoot ?? "").Trim();
    public SessionState State { get; private set; } = SessionState.Stopped;
    public int? Pid => _proc is { HasExited: false } ? _proc.Id : null;
    public bool IsRunning => _proc is { HasExited: false };

    /// <summary>启动前正在安装依赖（此时还没有主进程，但会话仍处于忙碌状态）。</summary>
    public bool IsInstalling => _installProc is { HasExited: false };

    /// <summary>子进程 stdout/stderr 的一行（不含换行）。</summary>
    public event Action<string>? OutputLine;

    /// <summary>本工具自身产生的消息（不含时间戳，展示层会加）。</summary>
    public event Action<string>? SystemMessage;

    public event Action<SessionState>? StateChanged;

    /// <summary>启动/重启前触发：让界面清空该会话旧日志（UI 自行 marshal 到 UI 线程）。</summary>
    public event Action? LogsCleared;

    /// <summary>把一条消息打印到该会话面板（类内触发 SystemMessage）。</summary>
    public void LogToPanel(string message) => SystemMessage?.Invoke(message);

    /// <param name="def">服务定义。</param>
    /// <param name="rootProvider">
    /// 所属工作区的根目录提供者（多工作区同时运行时由运行时注入）；为空则回退到全局当前工作区根。
    /// </param>
    public ServiceSession(ServiceDef def, Func<string>? rootProvider = null)
    {
        Def = def;
        _rootProvider = rootProvider;
    }

    // ---------- 对外操作（fire & forget） ----------

    public void Start() => _ = RunOpAsync(launch: true, restart: false);

    public void Stop() => _ = RunOpAsync(launch: false, restart: false);

    /// <summary>结束进程并等待其完全退出（用于窗体关闭等需要同步收尾的场景）。</summary>
    public Task StopAndWaitAsync() => RunOpAsync(launch: false, restart: false);

    // ---------- 内部实现 ----------

    /// <summary>
    /// 启动 / 停止 / 重启的统一入口。
    /// 放进 <see cref="Task.Run(Func{Task})"/>：整个过程（同步的 lsof/ps/Process.Start
    /// 以及可能的 Thread.Sleep 重试）都在<b>线程池</b>上执行，绝不占用 UI 线程——
    /// 否则一旦外部命令卡住，界面会整个卡死、按钮点不动。
    /// </summary>
    private Task RunOpAsync(bool launch, bool restart) => Task.Run(async () =>
    {
        // 停止请求可能发生在「启动前装依赖」期间：此时启动流程还占着 _opGate，
        // 先直接中断安装进程，不等 gate（否则要等整轮 npm install 跑完才能停）。
        if (!launch && await TryInterruptInstallAsync())
            return;

        await _opGate.WaitAsync();
        try
        {
            var current = _proc;
            if (!launch)
            {
                if (current is null || current.HasExited)
                {
                    SystemMessage?.Invoke("当前未在运行");
                    return;
                }
                await KillAsync(current);
                // 停止完成后清空该会话日志面板（按钮"停止"按下后界面归空）
                LogsCleared?.Invoke();
                return;
            }

            if (current is { HasExited: false })
            {
                if (!restart)
                {
                    SystemMessage?.Invoke("进程已在运行，无需重复启动");
                    return;
                }
                SystemMessage?.Invoke("重启：先结束旧进程，再重新构建启动 …");
                await KillAsync(current);
            }

            await LaunchAsync();
        }
        finally
        {
            _opGate.Release();
        }
    });

    /// <summary>
    /// 启动前正在安装依赖时，停止按钮直接中断安装进程（不必等安装跑完）。
    /// 返回 true 表示确实中断了安装，调用方无需再走常规停止流程。
    /// </summary>
    private async Task<bool> TryInterruptInstallAsync()
    {
        var installing = _installProc;
        if (installing is null || installing.HasExited)
            return false;

        SystemMessage?.Invoke("正在安装依赖，结束安装进程 …");
        _launchCancelled = true;
        await KillAsync(installing);
        SetState(SessionState.Stopped);
        return true;
    }

    private async Task LaunchAsync()
    {
        // 启动/重启先清空该会话旧日志，再输出新的启动信息
        LogsCleared?.Invoke();
        _killRequested = false;
        _launchCancelled = false;
        SetState(SessionState.Starting);
        SystemMessage?.Invoke($"启动：{Def.Title}");
        SystemMessage?.Invoke($"命令：{Def.CommandLine}");

        var workDir = Def.ResolveWorkDir(WorkspaceRoot);
        SystemMessage?.Invoke($"目录：{workDir}");
        if (!Directory.Exists(workDir))
        {
            SystemMessage?.Invoke($"目录不存在：{workDir}");
            SetState(SessionState.Stopped);
            return;
        }

        // 每次启动都先清理：结束端口残留进程（上次异常退出的孤儿）、清前端 .vite 缓存
        await CleanupBeforeLaunchAsync(workDir);

        // 勾了「启动前装依赖」且是 Node 工程（有 package.json、缺 node_modules）时，先装依赖再启动；
        // 安装失败或被「停止」中断就停下，不带着不完整的依赖去启动（否则只会报 command not found 之类的错）。
        if (!await EnsureDependenciesAsync(workDir) || _launchCancelled)
        {
            SetState(SessionState.Stopped);
            return;
        }

        var checks = PreLaunchChecks(Def, workDir);
        foreach (var c in checks)
            SystemMessage?.Invoke(c);

        var psi = CreateBaseStartInfo(workDir);
        try
        {
            ApplyCommand(psi);
        }
        catch (Exception ex)
        {
            SystemMessage?.Invoke($"无法解析启动命令：{ex.Message}");
            SetState(SessionState.Stopped);
            return;
        }

        try
        {
            var p = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start 返回 null");
            _proc = p;
            _killRequested = false;

            p.OutputDataReceived += (_, e) => Emit(e.Data);
            p.ErrorDataReceived += (_, e) => Emit(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            SetState(SessionState.Running);
            SystemMessage?.Invoke($"进程已启动 PID={p.Id}");
            _ = TrackExitAsync(p);
        }
        catch (Exception ex)
        {
            SystemMessage?.Invoke($"启动失败：{ex.Message}");
            SetState(SessionState.Stopped);
        }
    }

    /// <summary>
    /// 根据配置里的 Command / Arguments 与当前操作系统决定可执行文件与参数：
    /// dotnet → 直接执行 dotnet（Windows 上优先用 Program Files 里的 dotnet.exe）；
    /// 其它命令（npm / node / pnpm …）→ Windows 用 cmd.exe /d /c，macOS/Linux 用 /bin/sh -c。
    /// </summary>
    private void ApplyCommand(ProcessStartInfo psi)
    {
        var command = (Def.Command ?? "").Trim();
        var args = Def.Arguments ?? "";

        if (Def.IsDotNet)
        {
            psi.FileName = ResolveDotNetExecutable();
            psi.Arguments = args;
            return;
        }

        if (command.Length == 0)
            throw new InvalidOperationException("未配置启动命令（Services[].Command）");

        // 非 dotnet 命令统一经平台 shell 执行，才能解析 npm.cmd 等包装脚本与 PATH
        ApplyShellCommand(psi, $"{command} {args}".Trim());
    }

    /// <summary>用平台 shell 执行一条脚本：Windows <c>cmd.exe /d /c</c>，macOS/Linux <c>/bin/sh -c</c>。</summary>
    private static void ApplyShellCommand(ProcessStartInfo psi, string script)
    {
        if (OperatingSystem.IsWindows())
        {
            psi.FileName = ResolveCmdExecutable();
            psi.Arguments = $"/d /c {script}";
        }
        else
        {
            psi.FileName = "/bin/sh";
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(script);
        }
    }

    /// <summary>
    /// 统一构造子进程启动信息：工作目录、输出重定向、Windows UTF-8 编码，
    /// 以及 NO_COLOR、登录 shell 的完整 PATH 与框架默认环境变量。
    /// </summary>
    private ProcessStartInfo CreateBaseStartInfo(string workDir)
    {
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (OperatingSystem.IsWindows())
        {
            // Unix 上设置 Standard*Encoding 不受支持，保持默认 UTF-8
            psi.StandardOutputEncoding = new UTF8Encoding(false);
            psi.StandardErrorEncoding = new UTF8Encoding(false);
        }

        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["FORCE_COLOR"] = "0";
        // 从 Finder 启动时继承的 PATH 很窄（只有 /usr/bin:/bin:/usr/sbin:/sbin），
        // 注入登录 shell 的完整 PATH，子进程才能找到 dotnet / npm / node / docker。
        psi.Environment["PATH"] = ShellEnvironment.Path;

        // 按框架档案注入开发环境变量（如 ASPNETCORE_ENVIRONMENT=Development）；
        // 系统环境或 launchSettings 已提供的变量保持原值。
        foreach (var kv in Def.Profile.Environment)
        {
            if (!psi.Environment.ContainsKey(kv.Key))
                psi.Environment[kv.Key] = kv.Value;
        }
        return psi;
    }

    /// <summary>
    /// 启动前按需安装依赖（Node 工程）：有 <c>package.json</c> 且 <c>node_modules</c> 不存在/为空时，
    /// 执行安装命令并把输出实时转发到本会话日志。返回 false 表示安装失败、应中止启动。
    /// 命令优先级：部署配置的「安装命令」→ 框架档案默认 → 按 lockfile/包管理器推导的 <c>pm install</c>。
    /// </summary>
    private async Task<bool> EnsureDependenciesAsync(string workDir)
    {
        // 本次会话里已经装成功过就不再重复执行（零依赖工程 npm install 也不一定生成 node_modules）
        if (_dependenciesEnsured || !Def.AutoInstall || !NeedsDependencyInstall(workDir))
            return true;

        var install = ResolveInstallCommand(workDir);
        if (install.Length == 0)
        {
            SystemMessage?.Invoke("提示：node_modules 不存在，且未配置安装命令（可在服务设置的「部署 → 安装命令」里填写）");
            return true;
        }

        SetState(SessionState.Installing);
        SystemMessage?.Invoke($"依赖需要安装/更新，先执行：{install}");

        var psi = CreateBaseStartInfo(workDir);
        ApplyShellCommand(psi, install);

        // 安装进程单独记录：Stop 时若主进程还没起，也能中断安装。
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _installProc = proc;
        try
        {
            proc.OutputDataReceived += (_, e) => Emit(e.Data);
            proc.ErrorDataReceived += (_, e) => Emit(e.Data);
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            SystemMessage?.Invoke($"依赖安装进程 PID={proc.Id}");
            await proc.WaitForExitAsync();
        }
        catch (Exception ex)
        {
            SystemMessage?.Invoke($"依赖安装执行失败：{ex.Message}");
            return false;
        }
        finally
        {
            _installProc = null;
        }

        if (proc.ExitCode != 0)
        {
            SystemMessage?.Invoke(_killRequested
                ? "依赖安装已中断，已中止启动"
                : $"依赖安装失败（退出码 {proc.ExitCode}），已中止启动");
            return false;
        }

        _dependenciesEnsured = true;
        SystemMessage?.Invoke("依赖安装完成。");
        return true;
    }

    /// <summary>依赖清单文件：其中任意一个比「安装标记」新，就认为依赖需要重装（如刚 git pull）。</summary>
    private static readonly string[] DependencyInputs =
    {
        "package.json", "package-lock.json", "npm-shrinkwrap.json",
        "pnpm-lock.yaml", "yarn.lock", "bun.lockb", "bun.lock",
    };

    /// <summary>各包管理器安装成功后写下的标记文件（修改时间 = 上次安装时间）。</summary>
    private static readonly string[] DependencyMarkers =
    {
        Path.Combine("node_modules", ".package-lock.json"),   // npm
        Path.Combine("node_modules", ".modules.yaml"),        // pnpm
        Path.Combine("node_modules", ".yarn-integrity"),      // yarn
    };

    /// <summary>
    /// 是否需要先装依赖：有 package.json，但 node_modules 不存在/为空；
    /// 或者 node_modules 里的安装标记比 package.json / lockfile 旧（依赖清单变过，例如刚拉完代码）。
    /// </summary>
    private static bool NeedsDependencyInstall(string workDir)
    {
        if (!File.Exists(Path.Combine(workDir, "package.json")))
            return false;

        var modules = Path.Combine(workDir, "node_modules");
        if (!Directory.Exists(modules))
            return true;

        try
        {
            if (!Directory.EnumerateFileSystemEntries(modules).Any())
                return true;

            // 找得到安装标记才做“是否过期”判断；找不到（如手动拷贝的 node_modules）不折腾。
            var marker = DependencyMarkers
                .Select(m => Path.Combine(workDir, m))
                .FirstOrDefault(File.Exists);
            if (marker is null)
                return false;

            var installedAt = File.GetLastWriteTimeUtc(marker);
            foreach (var input in DependencyInputs)
            {
                var path = Path.Combine(workDir, input);
                if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > installedAt)
                    return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 本地安装依赖的命令：部署配置的「安装命令」→ 框架档案默认 → 按包管理器推导。
    /// 包管理器优先看 lockfile（pnpm-lock.yaml / yarn.lock / bun.lockb / package-lock.json），
    /// 其次用框架档案的 PackageManager，前端工程兜底 npm。
    /// </summary>
    private string ResolveInstallCommand(string workDir)
    {
        var explicitCmd = (Def.Deploy?.InstallCommand ?? "").Trim();
        if (explicitCmd.Length > 0)
            return explicitCmd;

        var profile = Def.Profile;
        if (!string.IsNullOrWhiteSpace(profile.InstallCommand))
            return profile.InstallCommand.Trim();

        var pm = DetectPackageManager(workDir);
        if (pm.Length == 0)
            pm = (profile.PackageManager ?? "").Trim();
        if (pm.Length == 0 && profile.Frontend)
            pm = "npm";
        return pm.Length == 0 ? "" : $"{pm} install";
    }

    /// <summary>按工程里的 lockfile 推断包管理器；都找不到返回空。</summary>
    private static string DetectPackageManager(string workDir)
    {
        bool Has(string name) => File.Exists(Path.Combine(workDir, name));

        if (Has("pnpm-lock.yaml")) return "pnpm";
        if (Has("yarn.lock")) return "yarn";
        if (Has("bun.lockb") || Has("bun.lock")) return "bun";
        if (Has("package-lock.json") || Has("npm-shrinkwrap.json")) return "npm";
        return "";
    }

    private static string ResolveDotNetExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            var fx = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var full = Path.Combine(fx, "dotnet", "dotnet.exe");
            if (File.Exists(full))
                return full;
            return "dotnet.exe";
        }

        // 非 Windows：在合并后的 PATH 里找 dotnet 的绝对路径，避免 GUI 应用 PATH 过窄导致找不到。
        foreach (var dir in ShellEnvironment.Path.Split(System.IO.Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir))
                continue;
            var candidate = Path.Combine(dir, "dotnet");
            if (File.Exists(candidate))
                return candidate;
        }
        return "dotnet";
    }

    private static string ResolveCmdExecutable()
    {
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var full = Path.Combine(sys, "cmd.exe");
        return File.Exists(full) ? full : "cmd.exe";
    }

    /// <summary>
    /// 启动前的轻量检查（只提示、不阻塞）：按所选框架的特征文件判断目录是否选错、依赖是否还没装。
    /// 框架没有特征文件（自定义）时不做判断。
    /// </summary>
    private static IEnumerable<string> PreLaunchChecks(ServiceDef def, string workDir)
    {
        var profile = def.Profile;
        if (profile.Markers.Length > 0 && Frameworks.Detect(workDir) is null)
            yield return $"提示：目录中未找到该框架的特征文件（{string.Join(" / ", profile.Markers)}），请检查工作目录与工作区根目录设置";
        if (File.Exists(Path.Combine(workDir, "package.json"))
            && !Directory.Exists(Path.Combine(workDir, "node_modules")))
            yield return def.AutoInstall
                ? "提示：仍未找到 node_modules（若已执行安装命令，请检查其输出；零依赖工程可忽略）"
                : "提示：未找到 node_modules，请先在工程目录执行依赖安装（或勾选本服务的「启动前装依赖」）";
    }

    /// <summary>
    /// 每次启动前执行：① 结束 <see cref="ServiceDef.Ports"/> 上残留的监听进程
    /// （上次工具异常退出遗留的孤儿，端口被占会导致启动失败）；② 前端（cmd）删除
    /// node_modules/.vite 与 .vite-admin 预构建缓存——清了 deps 与历史 deps_temp_*，
    /// 避免 Vite 在调试中报 “504 Outdated Optimize Dep” / 动态 import 失败。
    /// 查不到/清不掉只提示不阻塞启动。
    /// </summary>
    private async Task CleanupBeforeLaunchAsync(string workDir)
    {
        var ports = Def.Ports ?? Array.Empty<int>();
        // 排除本会话正在管理的进程
        await KillPortListenersAsync(ports, excludePid: _proc?.Id,
            msg => SystemMessage?.Invoke(msg));

        // 前端工程的开发服务：先抹掉预构建缓存，否则易因旧 deps / deps_temp 序列
        // 导致页面加载命中过期依赖（504 Outdated Optimize Dep）。
        if (Def.Profile.Frontend)
            ClearViteCache(workDir);
    }

    /// <summary>
    /// 删除前端工作目录下 node_modules/.vite 与 .vite-admin（含各自 deps 与 deps_temp_*），
    /// 让 Vite 重新预构建。两类目录一个都不少：主站 dev 用 .vite，管理端 dev 用 .vite-admin
    /// （各工程 vite.admin.config.ts 设独立依缓存以避免与主站互相作废哈希）。
    /// 逐个删除，某个被占用清不掉只提示、不阻塞。
    /// </summary>
    private void ClearViteCache(string workDir)
    {
        foreach (var dir in new[] { ".vite", ".vite-admin" })
        {
            var viteDir = Path.Combine(workDir, "node_modules", dir);
            if (!Directory.Exists(viteDir))
                continue;
            SystemMessage?.Invoke($"清理前端预构建缓存 node_modules/{dir} …");
            // 旧 Vite 进程可能仍在写缓存：小幅重试，避免 Windows 上文件占用导致删除失败。
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Directory.Delete(viteDir, recursive: true);
                    SystemMessage?.Invoke($"已清理 node_modules/{dir}，Vite 将重新预构建依赖。");
                    break;
                }
                catch
                {
                    if (attempt == 4)
                    {
                        SystemMessage?.Invoke($"清理 node_modules/{dir} 未能完成（可能正被占用），继续启动。");
                        break;
                    }
                    Thread.Sleep(250);
                }
            }
        }
    }

    /// <summary>
    /// 结束监听指定端口集合的进程（可排除指定 PID；用于“全部停止/串行启动”的兜底清理，
    /// 把上次异常退出遗留的孤儿/外部实例一并清掉）。返回被清理的 PID 列表。
    /// </summary>
    public static async Task<List<int>> KillPortListenersAsync(
        IEnumerable<int> ports,
        int? excludePid = null,
        Action<string>? log = null)
    {
        var stale = new List<int>();
        foreach (var port in ports)
        {
            foreach (var pid in FindListeners(port))
            {
                if (pid == Environment.ProcessId) continue;      // 本工具
                if (excludePid is { } ex && pid == ex) continue; // 调用方指定保留
                stale.Add(pid);
            }
        }

        if (stale.Count > 0)
        {
            log?.Invoke($"清理端口残留进程 PID={string.Join(',', stale.Distinct())} …");
            if (OperatingSystem.IsWindows())
            {
                foreach (var pid in stale.Distinct())
                {
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe"),
                            Arguments = $"/PID {pid} /T /F",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        };
                        using var k = Process.Start(psi);
                        if (k is not null) await k.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
                    }
                    catch { /* 单个失败忽略 */ }
                }
            }
            else
            {
                var targets = stale.Distinct().ToList();
                await SignalAsync("TERM", targets);
                await Task.Delay(500);
                var alive = targets.Where(IsAlive).ToList();
                if (alive.Count > 0)
                {
                    await SignalAsync("KILL", alive);
                    await Task.Delay(300);
                }
            }
        }
        return stale.Distinct().ToList();
    }

    /// <summary>列表上的端口是否已被某进程监听（TCP LISTEN）。</summary>
    public static bool IsPortListening(int port) => FindListeners(port).Count > 0;

    /// <summary>
    /// 轮询等待端口开始被监听（供“串行启动”用：启一个→等它端口起→再启下一个）。
    /// 超时返回 false。内部保留 lsof/netstat 探测逻辑。
    /// </summary>
    public static async Task<bool> WaitForPortListeningAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (IsPortListening(port))
                return true;
            await Task.Delay(300);
        }
        return IsPortListening(port);
    }

    /// <summary>列出监听指定 TCP 端口的进程 PID；lsof/netstat 不可用或未占用返回空。</summary>
    private static List<int> FindListeners(int port)
    {
        var result = new List<int>();
        try
        {
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (OperatingSystem.IsWindows())
            {
                psi.FileName = "netstat";
                psi.ArgumentList.Add("-ano");
                using var p = Process.Start(psi);
                if (p is null) return result;
                var text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2000);
                var needle = $":{port} ";
                foreach (var line in text.Split('\n'))
                {
                    if (!line.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                        !line.Contains("LISTENING", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 5 && int.TryParse(parts[^1], out var pid))
                        result.Add(pid);
                }
            }
            else
            {
                psi.FileName = "lsof";
                psi.ArgumentList.Add("-t");
                psi.ArgumentList.Add($"-iTCP:{port}");
                psi.ArgumentList.Add("-sTCP:LISTEN");
                using var p = Process.Start(psi);
                if (p is null) return result;
                var text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2000);
                foreach (var line in text.Split('\n'))
                {
                    if (int.TryParse(line.Trim(), out var pid))
                        result.Add(pid);
                }
            }
        }
        catch
        {
            // 查询工具不可用/无权限：跳过清理
        }
        return result;
    }

    private async Task KillAsync(Process p)
    {
        _killRequested = true;
        SetState(SessionState.Stopping);
        SystemMessage?.Invoke($"结束进程树 PID={p.Id} …");

        if (OperatingSystem.IsWindows())
            await KillWindowsTreeAsync(p);
        else
            await KillUnixTreeAsync(p);

        if (!p.HasExited)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* 已退出或平台不支持 */ }
            try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); } catch { }
        }

        if (!p.HasExited)
            SystemMessage?.Invoke("警告：进程未能结束，可能残留（可再次点击停止）");
    }

    private async Task KillWindowsTreeAsync(Process p)
    {
        try
        {
            var kPsi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe"),
                Arguments = $"/PID {p.Id} /T /F",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var killer = Process.Start(kPsi);
            if (killer is not null)
            {
                try { await killer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
                catch { /* 超时继续尝试硬杀 */ }
            }
        }
        catch (Exception ex)
        {
            SystemMessage?.Invoke($"taskkill 调用失败：{ex.Message}");
        }
    }

    private async Task KillUnixTreeAsync(Process p)
    {
        try
        {
            var descendants = CollectDescendants(p.Id, ReadPpidSnapshot());
            var targets = new List<int>(descendants) { p.Id };
            SystemMessage?.Invoke($"向 {targets.Count} 个进程发送 SIGTERM …");
            await SignalAsync("TERM", targets);

            try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
            catch { /* 等待超时继续 */ }

            var alive = targets.Where(IsAlive).ToList();
            if (alive.Count > 0)
            {
                SystemMessage?.Invoke($"仍有 {alive.Count} 个进程存活，发送 SIGKILL …");
                await SignalAsync("KILL", alive);
                try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6)); }
                catch { /* 等待超时继续 */ }
            }
        }
        catch (Exception ex)
        {
            SystemMessage?.Invoke($"结束进程树失败：{ex.Message}");
        }
    }

    /// <summary>ps 快照一次，得到 pid → 直接子进程列表。</summary>
    private static Dictionary<int, List<int>> ReadPpidSnapshot()
    {
        var children = new Dictionary<int, List<int>>();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "ps",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("axo");
            psi.ArgumentList.Add("pid=,ppid=");
            using var p = Process.Start(psi);
            if (p is null)
                return children;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            foreach (var line in text.Split('\n'))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2
                    && int.TryParse(parts[0], out var pid)
                    && int.TryParse(parts[1], out var ppid)
                    && pid != ppid)
                {
                    if (!children.TryGetValue(ppid, out var list))
                        children[ppid] = list = new List<int>();
                    list.Add(pid);
                }
            }
        }
        catch
        {
            // ps 不可用时降级为只结束父进程
        }
        return children;
    }

    private static List<int> CollectDescendants(int root, Dictionary<int, List<int>> children)
    {
        var result = new List<int>();
        var stack = new Stack<int>();
        if (children.TryGetValue(root, out var direct))
            foreach (var c in direct)
                stack.Push(c);
        while (stack.Count > 0)
        {
            var pid = stack.Pop();
            result.Add(pid);
            if (children.TryGetValue(pid, out var kids))
                foreach (var c in kids)
                    stack.Push(c);
        }
        return result;
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/bin/kill",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-0");
            psi.ArgumentList.Add(pid.ToString());
            using var p = Process.Start(psi);
            if (p is null)
                return false;
            p.WaitForExit(2000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task SignalAsync(string signal, IEnumerable<int> pids)
    {
        var list = pids.ToList();
        if (list.Count == 0)
            return;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/bin/kill",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add($"-{signal}");
            foreach (var pid in list)
                psi.ArgumentList.Add(pid.ToString());
            using var k = Process.Start(psi);
            if (k is not null)
                await k.WaitForExitAsync();
        }
        catch
        {
            // 个别信号失败忽略，外层还会尝试硬杀
        }
    }

    private async Task TrackExitAsync(Process p)
    {
        try { await p.WaitForExitAsync(); }
        catch { /* 句柄异常忽略 */ }

        int code = -1;
        try { code = p.ExitCode; } catch { }

        if (ReferenceEquals(_proc, p))
        {
            _proc = null;
            if (_killRequested)
                SystemMessage?.Invoke($"进程已结束（PID={p.Id}）");
            else
                SystemMessage?.Invoke($"进程已退出 code={code}");
            SetState(SessionState.Stopped);
        }
        else
        {
            // 重启竞态下旧进程随后退出：仅提示，不改状态
            SystemMessage?.Invoke($"旧进程已退出（PID={p.Id}）");
        }
    }

    private void Emit(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return;
        OutputLine?.Invoke(CleanLine(line));
    }

    internal static string CleanLine(string s)
    {
        if (s.IndexOf('\x1b') >= 0)
            s = AnsiRegex.Replace(s, "");
        return s.TrimEnd('\r');
    }

    private void SetState(SessionState state)
    {
        if (State == state)
            return;
        State = state;
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        if (_installProc is { HasExited: false } installing)
        {
            try { installing.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
        }

        if (_proc is { HasExited: false } p)
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch
            {
                // macOS 上 .NET 的整树 Kill 可能不受支持：直接 SIGKILL 父进程兜底
                if (!OperatingSystem.IsWindows())
                {
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = "/bin/kill",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardError = true,
                        };
                        psi.ArgumentList.Add("-9");
                        psi.ArgumentList.Add(p.Id.ToString());
                        using var k = Process.Start(psi);
                        k?.WaitForExit(2000);
                    }
                    catch
                    {
                        // 已退出
                    }
                }
            }
        }
        _opGate.Dispose();
    }
}
