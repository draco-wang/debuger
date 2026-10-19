using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace LaunchDeck;

/// <summary>
/// 一个工作区的运行时：该工作区自己的服务会话、日志视图，以及<b>捕获的根目录</b>。
///
/// 多工作区同时运行的关键：每个会话用自己工作区的根解析相对目录（<see cref="Root"/>），
/// 不再依赖全局的 <see cref="AppState.WorkspaceRoot"/>；切换工作区只是切换「显示哪个运行时」，
/// 其余运行时的进程与日志都原样保留、继续在后台运行。
/// </summary>
public sealed class WorkspaceRuntime
{
    /// <summary>该运行时对应的工作区定义（改名/改根目录后由主窗口更新为新对象）。</summary>
    public WorkspaceDef Def { get; set; }

    /// <summary>该工作区的根目录（相对服务目录都相对它解析；改根目录只影响之后启动的进程）。</summary>
    public string Root { get; set; }

    /// <summary>该工作区的服务视图模型（绑定左侧列表）。</summary>
    public ObservableSession[] Vms { get; }

    /// <summary>该工作区的服务会话（进程管理）。</summary>
    public ServiceSession[] Sessions { get; }

    /// <summary>已创建的服务详情视图（切走后仍保留实例与日志，再切回来即原样恢复）。</summary>
    public Dictionary<ObservableSession, SessionView> Views { get; } = new();

    public WorkspaceRuntime(WorkspaceDef def)
    {
        Def = def;
        Root = def.Root?.Trim() ?? "";

        var defs = def.Services ?? new List<ServiceDef>();
        // 会话构造时传入本运行时的根提供者：之后启动/重启都用本工作区的根解析目录，
        // 其它工作区在后台跑、AppState.WorkspaceRoot 变了也不受影响。lambda 延迟到启动时才取值。
        Vms = defs.Select(d => new ObservableSession(new ServiceSession(d, () => Root))).ToArray();
        Sessions = Vms.Select(v => v.Session).ToArray();
    }

    /// <summary>本工作区当前在跑的进程数（不含正在安装依赖的服务）。</summary>
    public int RunningCount => Sessions.Count(s => s.IsRunning);

    /// <summary>本工作区是否有进程在跑，或某个服务正在启动前安装依赖。</summary>
    public bool HasRunning => Sessions.Any(s => s.IsRunning || s.IsInstalling);
}

/// <summary>
/// 顶部「工作区」下拉里的一项：包一层工作区定义 + 「运行中」标记，
/// 让下拉里能直接看出哪些工作区还在后台跑（见 <see cref="MainWindow.RefreshRunningFlags"/>）。
/// </summary>
public sealed class WorkspaceChoice : INotifyPropertyChanged
{
    private int _running;

    public WorkspaceChoice(WorkspaceDef def) => Def = def;

    public event PropertyChangedEventHandler? PropertyChanged;

    public WorkspaceDef Def { get; }

    public string DisplayName => Def.DisplayName;
    public string Summary => Def.Summary;

    /// <summary>该工作区在跑的进程数（由主窗口按运行时刷新）。</summary>
    public int Running => _running;

    public bool HasRunning => _running > 0;

    /// <summary>下拉里的运行中标记文本，如 <c>● 2</c>；未运行则为空串。</summary>
    public string RunningText => _running > 0 ? $"● 运行中 {_running}" : "";

    /// <summary>刷新运行中标记（值没变则不通知，避免无谓重绘）。</summary>
    public void SetRunning(int value)
    {
        if (value == _running)
            return;
        _running = value;
        Raise(nameof(Running));
        Raise(nameof(HasRunning));
        Raise(nameof(RunningText));
    }

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
