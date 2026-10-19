using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace LaunchDeck;

/// <summary>
/// 主窗口：左侧服务列表（含顶部固定“系统/工具日志”格 + 当前工作区的服务，页面内切换）+ 右侧详情 + 全局操作。
///
/// <b>多工作区同时运行</b>：每个工作区各有一份 <see cref="WorkspaceRuntime"/>（进程、日志、根目录各自独立）。
/// 顶部下拉切换工作区只切换「显示哪一个运行时」，<b>不结束</b>其它工作区在跑的进程；在跑的其它工作区
/// 会在下拉里显示「● 运行中 N」标记，日志与进程都保留，切回来即原样恢复。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings;

    /// <summary>全部工作区运行时，按工作区定义索引（改名/改根目录后由 <see cref="RemapRuntimes"/> 重绑）。</summary>
    private readonly Dictionary<WorkspaceDef, WorkspaceRuntime> _runtimes = new();

    /// <summary>下拉的数据源（工作区定义 + 运行中标记）；用可观察集合，改名/增删后控件自动刷新。</summary>
    private readonly ObservableCollection<WorkspaceChoice> _choices = new();

    /// <summary>当前挂在 DetailHost 里的服务视图（其它工作区的视图实例保留，但不挂载）。</summary>
    private readonly List<SessionView> _mounted = new();

    private SystemLogView? _systemView;
    private WorkspaceRuntime? _current;     // 当前显示的工作区运行时
    private SessionView? _currentView;      // 当前显示的单个服务页
    private ObservableSession? _selected;   // 当前高亮的单个服务
    private bool _systemActive;             // 当前是否显示“系统 / 工具日志”页
    private bool _switchingWorkspace;       // 下拉被程序性改写时忽略选择变化
    private bool _closing;                  // 已进入“结束进程再退出”流程，避免重复触发

    private ObservableSession[] ActiveVms => _current?.Vms ?? Array.Empty<ObservableSession>();
    private ServiceSession[] ActiveSessions => _current?.Sessions ?? Array.Empty<ServiceSession>();

    public MainWindow(AppSettings settings)
    {
        _settings = settings;

        InitializeComponent();

        // 状态栏与复选框初值
        CbAutoScroll.IsChecked = _settings.AutoScroll;
        CbAutoStart.IsChecked = _settings.AutoStartOnOpen;
        CbKillOnExit.IsChecked = _settings.KillOnExit;

        // “系统 / 工具日志”页常驻 DetailHost（跨工作区保留全局消息），默认隐藏，随左侧顶部格点选切换。
        _systemView = new SystemLogView { IsVisible = false };
        DetailHost.Children.Add(_systemView);

        WorkspacePicker.ItemsSource = _choices;
        RefreshWorkspacePicker();
        AttachWorkspace(EnsureRuntime(Workspaces.Active!));

        Opened += OnOpened;
        Closing += OnClosing;
    }

    // ---------- 工作区运行时（每个工作区一份，互不影响） ----------

    /// <summary>取（或首次创建）某个工作区的运行时。首次创建即为它的服务建立会话与视图模型。</summary>
    private WorkspaceRuntime EnsureRuntime(WorkspaceDef def)
    {
        if (_runtimes.TryGetValue(def, out var existing))
            return existing;

        var runtime = new WorkspaceRuntime(def);
        _runtimes[def] = runtime;
        foreach (var vm in runtime.Vms)
            vm.PropertyChanged += OnVmPropertyChanged;
        return runtime;
    }

    /// <summary>取（或按需创建）某个服务视图；切走的工作区视图实例保留，日志继续累积。</summary>
    private SessionView GetOrCreateView(WorkspaceRuntime runtime, ObservableSession vm)
    {
        if (runtime.Views.TryGetValue(vm, out var existing))
            return existing;

        var view = new SessionView(vm, () => CbAutoScroll.IsChecked == true)
        {
            IsVisible = false,
            StartOverride = () => _ = ReclaimAndStartAsync(vm),
        };
        runtime.Views[vm] = view;
        return view;
    }

    /// <summary>把「当前工作区」切到给定运行时：卸载上一个运行时的视图（保留实例与日志）、挂载本运行时的视图。</summary>
    private void AttachWorkspace(WorkspaceRuntime runtime)
    {
        _current = runtime;

        // 卸载旧工作区视图：只从可视树移除，不 Dispose、不 Detach，进程与日志原样保留
        foreach (var view in _mounted)
            DetailHost.Children.Remove(view);
        _mounted.Clear();

        _selected?.SetSelected(false);
        _selected = null;
        _currentView = null;
        _systemActive = false;
        if (_systemView is not null)
            _systemView.IsVisible = false;

        foreach (var vm in runtime.Vms)
        {
            var view = GetOrCreateView(runtime, vm);
            view.IsVisible = false;
            DetailHost.Children.Add(view);
            _mounted.Add(view);
        }

        ServiceList.ItemsSource = runtime.Vms;
        UpdateWorkspaceHeader();
        UpdateSummary();

        // 默认选中首个服务（若无服务则退回系统页）
        if (runtime.Vms.Length > 0)
            Select(runtime.Vms[0]);
        else
            SelectSystem();
    }

    /// <summary>丢弃一个工作区运行时（仅在该工作区的进程已停止后调用）：退订、销毁视图与会话。</summary>
    private void DiscardRuntime(WorkspaceRuntime runtime)
    {
        foreach (var vm in runtime.Vms)
            vm.PropertyChanged -= OnVmPropertyChanged;

        foreach (var view in runtime.Views.Values)
        {
            DetailHost.Children.Remove(view);
            _mounted.Remove(view);
            view.Detach();
        }
        runtime.Views.Clear();

        foreach (var session in runtime.Sessions)
            session.Dispose();

        _runtimes.Remove(runtime.Def);
    }

    /// <summary>结束某个工作区所有在跑的进程（用于删除工作区、整份导入前的收尾）。</summary>
    private async Task StopRuntimeAsync(WorkspaceRuntime runtime)
    {
        var running = runtime.Sessions.Where(s => s.IsRunning || s.IsInstalling).ToList();
        if (running.Count == 0)
            return;
        try
        {
            await Task.WhenAll(running.Select(s => s.StopAndWaitAsync()));
        }
        catch
        {
            // 忽略个别结束失败
        }
    }

    /// <summary>
    /// 工作区集合被整份替换（对话框保存）后，把已有运行时重绑到新的工作区对象上：
    /// 靠<b>服务清单引用</b>判断是不是同一个工作区（对话框保存时沿用原引用），
    /// 这样改名/改根目录不会丢掉正在后台跑的运行时。
    /// </summary>
    private void RemapRuntimes(IReadOnlyList<WorkspaceDef> list)
    {
        var map = new Dictionary<WorkspaceDef, WorkspaceRuntime>();
        foreach (var runtime in _runtimes.Values)
        {
            var match = list.FirstOrDefault(w => ReferenceEquals(w.Services, runtime.Def.Services));
            if (match is null)
                continue;                       // 被删除的工作区：由调用方先停进程再丢弃
            runtime.Def = match;
            runtime.Root = match.Root?.Trim() ?? "";   // 改根目录只影响之后启动的进程
            map[match] = runtime;
        }

        _runtimes.Clear();
        foreach (var kv in map)
            _runtimes[kv.Key] = kv.Value;

        _current = Workspaces.Active is not null && _runtimes.TryGetValue(Workspaces.Active, out var current)
            ? current
            : null;
    }

    // ---------- 顶部下拉 / 标题 ----------

    /// <summary>把顶部下拉重新绑到工作区集合（含运行中标记）并选中当前工作区。</summary>
    private void RefreshWorkspacePicker()
    {
        _switchingWorkspace = true;
        _choices.Clear();
        foreach (var w in Workspaces.All)
            _choices.Add(new WorkspaceChoice(w));

        WorkspacePicker.SelectedItem = _choices.FirstOrDefault(c => ReferenceEquals(c.Def, Workspaces.Active));
        _switchingWorkspace = false;
        UpdateWorkspaceHeader();
        RefreshRunningFlags();
    }

    private void UpdateWorkspaceHeader()
        => ServiceListHeader.Text = $"服务进程 · {Workspaces.ActiveName}";

    /// <summary>刷新下拉里的「● 运行中 N」标记（含后台仍在跑的工作区）。</summary>
    private void RefreshRunningFlags()
    {
        foreach (var choice in _choices)
        {
            var running = _runtimes.TryGetValue(choice.Def, out var runtime) ? runtime.RunningCount : 0;
            choice.SetRunning(running);
        }
    }

    // ---------- 选中 / 系统页 ----------

    /// <summary>选中单个服务：取消系统页激活，高亮该服务行并显示其日志页。</summary>
    private void Select(ObservableSession vm)
    {
        if (_systemActive)
            SelectSystem(activate: false);
        _systemActive = false;

        if (ReferenceEquals(_selected, vm))
            return;
        _selected?.SetSelected(false);
        _selected = vm;
        vm.SetSelected(true);

        if (_current is null || !_current.Views.TryGetValue(vm, out var next))
            return;
        if (_currentView is not null && !ReferenceEquals(_currentView, next))
            _currentView.IsVisible = false;
        next.IsVisible = true;
        if (_systemView is not null)
            _systemView.IsVisible = false;
        _currentView = next;
    }

    /// <summary>切换/初始化“系统 / 工具日志”页。</summary>
    private void SelectSystem()
        => SelectSystem(activate: true);

    private void SelectSystem(bool activate)
    {
        if (_selected is not null)
        {
            _selected.SetSelected(false);
            _selected = null;
        }
        _systemActive = activate;
        if (_systemView is not null)
            _systemView.IsVisible = activate;
        if (_currentView is not null)
            _currentView.IsVisible = false;
        _currentView = null;
    }

    private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ObservableSession vm })
            Select(vm);
    }

    private void OnSystemRowPointerPressed(object? sender, PointerPressedEventArgs e)
        => SelectSystem();

    /// <summary>任一工作区任一服务的状态变化都刷新汇总与下拉运行中标记（后台工作区也一样）。</summary>
    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => UpdateSummary();

    private void UpdateSummary()
    {
        if (!IsLoaded)
            return;
        int running = ActiveSessions.Count(s => s.IsRunning);
        int total = ActiveSessions.Length;
        int background = _runtimes.Values
            .Where(r => !ReferenceEquals(r, _current))
            .Sum(r => r.RunningCount);

        SummaryText.Text = background > 0
            ? $"运行 {running} / {total} 个进程 · 其它工作区后台运行 {background}"
            : $"运行 {running} / {total} 个进程";

        RefreshRunningFlags();
    }

    // ---------- 打开后自动启动 / 冒烟测试 ----------

    private void OnOpened(object? sender, EventArgs e)
    {
        UpdateSummary();
        ReportConfigState();

        // 从 Finder / 终端再次启动时，主动把窗口带到前台，避免“窗口在但不响应点击”的错觉。
        // 仅调用 Activate() 在部分情况下会被系统拒绝，这里再短暂置顶一次强制到前。
        Activate();
        DispatcherTimer.RunOnce(() =>
        {
            Topmost = true;
            Topmost = false;
            Activate();
        }, TimeSpan.FromMilliseconds(150));

        if (AppState.IsSmokeTest)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Close();
            };
            timer.Start();
            return;
        }

        if (_settings.AutoStartOnOpen)
            _ = AutoStartAsync();
    }

    private async Task AutoStartAsync()
        => await ResetAndStartAsync(ActiveVms.Where(v => v.Def.AutoStart).ToArray());

    /// <summary>
    /// 启动时把“配置目录、当前工作区、读到几个服务”写进「系统 / 工具日志」页：
    /// 配置文件缺失或清单为空时直接给出路径与修法，避免界面空着却不知原因。
    /// </summary>
    private void ReportConfigState()
    {
        var file = AppConfig.WorkspacePath(AppConfig.WorkspaceFileName(Workspaces.Active?.Name));
        foreach (var warning in Workspaces.LoadWarnings)
            LogGlobal(warning);

        if (!AppConfig.IsConfigDirWritable())
            LogGlobal($"警告：配置目录不可写（{AppConfig.ConfigDir}）——改动将无法保存。请检查该目录的权限。");

        if (ActiveVms.Length > 0)
        {
            LogGlobal($"当前工作区「{Workspaces.ActiveName}」（根目录 {Workspaces.Active?.RootDisplay}）：已从 {file} 读取 {ActiveVms.Length} 个调试服务。");
            if (Workspaces.All.Count > 1)
                LogGlobal($"配置目录下共有 {Workspaces.All.Count} 个工作区：{string.Join('、', Workspaces.All.Select(w => w.FileName))}，可在顶部「工作区」下拉里切换（各工作区进程可同时运行）。");
            return;
        }

        LogGlobal($"当前工作区「{Workspaces.ActiveName}」（根目录 {Workspaces.Active?.RootDisplay}）中没有任何服务项。");
        LogGlobal($"配置目录：{AppConfig.ConfigDir}（一个工作区一个文件，全局设置在同目录的 {AppConfig.GlobalFileName}）");
        LogGlobal("三种起手方式：① 顶部「导入配置」载入一份现成的配置文件；② 顶部「服务设置」逐项新增（先选框架类型，命令/端口/部署方式会自动带出）；③ 直接编辑该工作区的 json 后重启本程序。");
        LogGlobal("多项目用法：顶部「管理工作区」里加第二个项目（比如另一个仓库），保存后各自维护一个工作区文件，下拉里切换即可。");
    }

    // ---------- 启动 / 系统页消息 ----------

    /// <summary>
    /// 单个服务“启动”：只清掉该服务自己占用端口上的进程（如孤儿/外部实例），
    /// <b>不动其它正在跑的服务</b>，再从干净状态启动这一个。
    /// </summary>
    internal async Task ReclaimAndStartAsync(ObservableSession vm)
    {
        if (vm.Session.IsRunning || vm.Session.IsInstalling)
            return;
        await CleanupServicePortsAsync(vm, "启动准备");
        await StartServicesSequentiallyAsync(new[] { vm });
    }

    /// <summary>清理单个服务所定义端口（<see cref="ServiceDef.Ports"/>）上的占用进程，不影响其它服务。</summary>
    private async Task CleanupServicePortsAsync(ObservableSession vm, string action)
    {
        var ports = (vm.Def.Ports ?? Array.Empty<int>()).Where(p => p > 0).Distinct().ToArray();
        if (ports.Length == 0)
            return;
        LogGlobal($"{action} · {vm.Def.Title}：清理其端口占用（{string.Join(',', ports)}）…");
        // 只清该服务自己的端口；正在占用的若恰是本会话也不误杀（此时 vm 未运行、本会话并非占用者）
        var killed = await ServiceSession.KillPortListenersAsync(
            ports, excludePid: null, log: LogGlobal);
        if (killed.Count > 0)
            LogGlobal($"{action} · {vm.Def.Title}：已结束占用进程 {string.Join(',', killed)}");
        else
            LogGlobal($"{action} · {vm.Def.Title}：端口已无残留监听");
    }

    /// <summary>
    /// 启动一组服务前的对外约定：先把<b>当前工作区</b>在跑的服务全部停掉、再把本清单所有端口上的
    /// 占用进程（含孤儿/外部实例）杀干净，最后才逐个启动，避免端口残留导致“只启动打不开”。
    /// 只影响当前工作区，不动其它工作区的进程。
    /// </summary>
    private async Task ResetAndStartAsync(IReadOnlyCollection<ObservableSession> targets)
    {
        var running = ActiveSessions.Where(s => s.IsRunning || s.IsInstalling).ToList();
        if (running.Count > 0)
            await Task.WhenAll(running.Select(s => s.StopAndWaitAsync()));
        await CleanupAllPortsAsync("启动准备");
        await StartServicesSequentiallyAsync(targets);
    }

    /// <summary>打开“服务设置”窗口：编辑<b>当前工作区</b>的服务清单（保存写回 LaunchDeck:Workspaces[i].Services）。</summary>
    private void OnSettings(object? sender, RoutedEventArgs e)
    {
        var win = new ServiceSettingsWindow(_savedPath =>
        {
            // 保存后：没有进程在跑就地生效，否则提示停止后重启
            Dispatcher.UIThread.Post(() => _ = ReloadActiveServicesAsync());
        });
        win.ShowDialog(this);
    }

    /// <summary>「服务设置」保存后：当前工作区无进程在跑则立即重建生效，否则提示需停止后重启。</summary>
    private async Task ReloadActiveServicesAsync()
    {
        var runtime = _current;
        if (runtime is not null && runtime.HasRunning)
        {
            await MessageDialog.ShowAsync(this,
                "服务配置已保存。当前工作区仍有进程在运行，请停止本工作区的进程后再保存一次（或重启本程序）使新配置生效。",
                "服务设置");
            return;
        }

        // 服务清单已换（Workspaces.ReplaceActiveServices 换了一份新引用）：丢弃并重建当前工作区运行时
        if (runtime is not null)
            DiscardRuntime(runtime);
        AttachWorkspace(EnsureRuntime(Workspaces.Active!));
        LogGlobal($"工作区「{Workspaces.ActiveName}」的服务配置已保存并生效（{ActiveVms.Length} 个服务）。");
    }

    /// <summary>串行启动一组服务：每台先清自己的端口残留→启动→轮询等端口就绪→下一个。避免堆积失败与端口抢占缠斗。</summary>
    private async Task StartServicesSequentiallyAsync(IEnumerable<ObservableSession> toStart)
    {
        foreach (var vm in toStart)
        {
            vm.Session.Start();                                     // fire & forget（内部再从端口角度兜底清）
            // 等该服务首个端口就绪（最多 ~35s），就绪即继续下一个；无端口定义则不等待
            var ports = vm.Def.Ports ?? Array.Empty<int>();
            foreach (var port in ports)
            {
                if (await ServiceSession.WaitForPortListeningAsync(port, TimeSpan.FromSeconds(35)))
                {
                    LogGlobal($"  · {vm.Def.Title}：端口 {port} 已就绪");
                    break;
                }
                LogGlobal($"  · {vm.Def.Title}：端口 {port} 等待超时，继续后续");
            }
        }
    }

    /// <summary>结束当前工作区所有服务端口上的监听进程（本工具在这几个端口上的会话若仍在跑也会被结束）。</summary>
    private async Task CleanupAllPortsAsync(string action)
    {
        var ports = (Workspaces.Active?.Services ?? ServiceDef.All)
            .SelectMany(d => d.Ports ?? Array.Empty<int>()).Distinct().ToArray();
        if (ports.Length == 0)
            return;
        LogGlobal($"{action}：清理端口占用（{string.Join(',', ports)}）…");
        // 全局清理：不考虑排除当前管理进程，把端口彻底清干净
        var killed = await ServiceSession.KillPortListenersAsync(ports, excludePid: null, log: LogGlobal);
        if (killed.Count > 0)
            LogGlobal($"{action}：已结束端口进程 {string.Join(',', killed)}");
        else
            LogGlobal($"{action}：端口已无残留监听");
    }

    /// <summary>把工具自身产生的全局消息写到“系统 / 工具日志”页（不混进任何单个服务日志）。</summary>
    private void LogGlobal(string message)
        => _systemView?.Append(message);

    // ---------- 复选框 ----------

    private void OnAutoScrollClick(object? sender, RoutedEventArgs e)
        => _settings.AutoScroll = CbAutoScroll.IsChecked == true;

    private void OnAutoStartClick(object? sender, RoutedEventArgs e)
        => _settings.AutoStartOnOpen = CbAutoStart.IsChecked == true;

    private void OnKillOnExitClick(object? sender, RoutedEventArgs e)
        => _settings.KillOnExit = CbKillOnExit.IsChecked == true;

    // ---------- 工作区（顶部下拉 + 管理工作区） ----------

    /// <summary>
    /// 切换工作区：只把左侧服务列表与右侧详情换成目标工作区的，
    /// <b>不结束</b>上一个工作区在跑的进程（它们在后台继续运行，下拉里会标出「● 运行中 N」）。
    /// </summary>
    private void OnWorkspaceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_switchingWorkspace || WorkspacePicker.SelectedItem is not WorkspaceChoice choice)
            return;
        var target = choice.Def;
        if (ReferenceEquals(target, Workspaces.Active))
            return;

        Workspaces.Activate(target);            // 更新当前工作区并落盘；不触碰任何进程
        AttachWorkspace(EnsureRuntime(target));
        ReportWorkspaceSwitch(target);
        ReportBackgroundRunning();
        UpdateSummary();
    }

    /// <summary>把后台仍在运行的其它工作区写进系统日志，避免“以为切走就停了”。</summary>
    private void ReportBackgroundRunning()
    {
        var others = _runtimes.Values
            .Where(r => !ReferenceEquals(r, _current) && r.HasRunning)
            .Select(r => $"{r.Def.DisplayName}（{r.RunningCount}）")
            .ToArray();
        if (others.Length > 0)
            LogGlobal($"其它工作区仍在后台运行：{string.Join('、', others)}。切换工作区不会结束它们的进程。");
    }

    private void ReportWorkspaceSwitch(WorkspaceDef target)
        => LogGlobal($"已切换到工作区「{target.DisplayName}」（根目录 {target.RootDisplay}，{ActiveVms.Length} 个服务，配置 {target.FileDisplay}）。");

    /// <summary>打开「工作区」窗口：新增 / 重命名 / 改根目录 / 删除（可以有多个项目）。</summary>
    private void OnManageWorkspaces(object? sender, RoutedEventArgs e)
    {
        var win = new WorkspaceSettingsWindow(list =>
            Dispatcher.UIThread.Post(() => _ = ApplyWorkspaceEditsAsync(list)));
        win.ShowDialog(this);
    }

    /// <summary>
    /// 「工作区」窗口保存后：落盘并刷新下拉。
    /// 被删除的工作区若在跑会先确认再停；仍在列表里的工作区（含改名/改根目录）其运行时原样保留、进程不停。
    /// </summary>
    private async Task ApplyWorkspaceEditsAsync(List<WorkspaceDef> edited)
    {
        if (edited.Count == 0)
            return;

        var previous = Workspaces.Active;
        // 服务清单引用相同 = 还是同一个工作区（对话框只改名称/根目录）
        var next = edited.FirstOrDefault(w => previous is not null && ReferenceEquals(w.Services, previous.Services))
                   ?? edited[0];
        var sameWorkspace = previous is not null && ReferenceEquals(next.Services, previous.Services);

        // 被删除的工作区：其运行时不再出现在新列表里，先停进程再丢弃（其它工作区不受影响）
        var discarded = _runtimes.Values
            .Where(rt => !edited.Any(w => ReferenceEquals(w.Services, rt.Def.Services)))
            .ToList();
        var discardedRunning = discarded.Sum(rt => rt.RunningCount);
        if (discardedRunning > 0)
        {
            var names = string.Join('、', discarded.Where(r => r.HasRunning).Select(r => r.Def.DisplayName));
            var ok = await MessageDialog.ConfirmAsync(this,
                $"工作区「{names}」已被删除，需要先结束它们正在运行的 {discardedRunning} 个进程。\n\n继续吗？",
                "工作区");
            if (!ok)
                return;      // 不落盘：用户可以重新打开窗口调整
        }
        foreach (var runtime in discarded)
        {
            await StopRuntimeAsync(runtime);
            DiscardRuntime(runtime);
        }

        Workspaces.SetAll(edited, next);
        RemapRuntimes(edited);
        RefreshWorkspacePicker();

        if (sameWorkspace)
        {
            // 当前工作区只是改了名称/根目录：运行时原样保留，进程不停
            if (_current is not null && ReferenceEquals(_current.Def, next))
            {
                _current.Root = next.Root?.Trim() ?? "";
                UpdateWorkspaceHeader();
                UpdateSummary();
            }
            LogGlobal($"工作区已更新：「{next.DisplayName}」（根目录 {next.RootDisplay}，配置 {next.FileDisplay}）。改名会同步改名配置文件；根目录改动只影响之后启动的进程。");
            return;
        }

        AttachWorkspace(EnsureRuntime(next));
        ReportWorkspaceSwitch(next);
    }

    // ---------- 配置导入 / 导出 ----------

    private static FilePickerFileType JsonConfigType => new("JSON 配置")
    {
        Patterns = new[] { "*.json" },
    };

    /// <summary>把当前配置（全部工作区 + 各自的服务清单 + 部署配置 + 设置项）导出成一份文件，便于换机/换项目复用。</summary>
    private async void OnExportConfig(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null)
            return;
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出配置",
                SuggestedFileName = "LaunchDeck-config.json",
                DefaultExtension = "json",
                FileTypeChoices = new[] { JsonConfigType },
            });
            var path = file?.TryGetLocalPath();
            if (string.IsNullOrEmpty(path))
                return;

            ConfigIO.Export(path, _settings);
            var services = Workspaces.All.Sum(w => w.Services?.Count ?? 0);
            await MessageDialog.ShowAsync(this,
                $"已导出 {Workspaces.All.Count} 个工作区（共 {services} 个服务）到：\n{path}\n\n"
                + "该文件可用于备份、换机或分享；导入时整份替换当前全部工作区。",
                "导出配置");
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowAsync(this, $"导出失败：{ex.Message}", "导出配置");
        }
    }

    /// <summary>从文件导入配置：整份替换工作区集合与设置项，导入后立即重载生效。</summary>
    private async void OnImportConfig(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null)
            return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入配置",
                AllowMultiple = false,
                FileTypeFilter = new[] { JsonConfigType },
            });
            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrEmpty(path))
                return;

            var summary = ConfigIO.Import(path);
            await ReloadAfterImportAsync(summary);
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowAsync(this, $"导入失败：{ex.Message}", "导入配置");
        }
    }

    /// <summary>导入后重载：有进程在跑时先确认能否全部结束，然后从配置目录重读工作区并重建界面。</summary>
    private async Task ReloadAfterImportAsync(ConfigIO.ImportSummary summary)
    {
        var headline = summary.WholeSet
            ? $"已导入 {summary.Workspaces} 个工作区 / {summary.Services} 个服务（整份替换）"
            : $"已导入工作区「{summary.Names}」（{summary.Services} 个服务，同名者被替换）";

        var running = _runtimes.Values.Sum(r => r.RunningCount);
        if (running > 0)
        {
            var ok = await MessageDialog.ConfirmAsync(this,
                $"{headline}。\n\n需要先结束全部工作区正在运行的 {running} 个进程才能立即生效。继续吗？",
                "导入配置");
            if (!ok)
            {
                await MessageDialog.ShowAsync(this,
                    $"配置已写入 {AppConfig.ConfigDir}：\n\n请停止全部进程后重启本程序使其生效。",
                    "导入配置");
                return;
            }
        }

        // 整份替换：结束并丢弃所有工作区运行时（资源与工作区对象都会重建）
        foreach (var runtime in _runtimes.Values.ToList())
        {
            await StopRuntimeAsync(runtime);
            DiscardRuntime(runtime);
        }

        Workspaces.Load();
        RefreshWorkspacePicker();
        AttachWorkspace(EnsureRuntime(Workspaces.Active!));
        LogGlobal($"{headline}；当前工作区「{Workspaces.ActiveName}」（根目录 {Workspaces.Active?.RootDisplay}，配置 {Workspaces.ActiveFileDisplay}）。");
        await MessageDialog.ShowAsync(this,
            $"{headline}，已立即生效。\n\n当前工作区：{Workspaces.ActiveName}\n配置文件：{Workspaces.ActiveFileDisplay}", "导入配置");
    }

    // ---------- 关闭 ----------

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        _settings.Save();
        Workspaces.Save();      // 当前工作区 + 全部工作区清单落盘

        if (_closing)
            return;

        // 退出前统计<b>所有工作区</b>在跑的进程（后台工作区也在内）
        var running = _runtimes.Values
            .SelectMany(r => r.Sessions)
            .Where(s => s.IsRunning || s.IsInstalling)
            .ToList();
        if (running.Count == 0)
            return;

        if (_settings.KillOnExit)
        {
            _closing = true;
            e.Cancel = true;
            IsEnabled = false;
            try
            {
                // 加超时兜底：即使某个子进程结束很慢，也不会永远停在这个禁用状态。
                await Task.WhenAll(running.Select(s => s.StopAndWaitAsync()))
                          .WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch
            {
                // 忽略超时或个别结束失败
            }
            Close();
            return;
        }

        var yes = await MessageDialog.ConfirmAsync(
            this,
            $"仍有 {running.Count} 个子进程在运行（含后台工作区）。\n\n确定退出并让它们继续在后台运行吗？",
            "退出");
        if (!yes)
            e.Cancel = true;
    }
}
