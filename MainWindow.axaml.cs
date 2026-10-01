using System.ComponentModel;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Helper;

/// <summary>主窗口：左侧服务列表（含顶部固定“系统/工具日志”格 + 当前工作区的服务，页面内切换）+ 右侧详情 + 全局操作。</summary>
public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private ObservableSession[] _vms = Array.Empty<ObservableSession>();
    private ServiceSession[] _sessions = Array.Empty<ServiceSession>();
    private readonly Dictionary<ObservableSession, SessionView> _views = new();
    private SystemLogView? _systemView;
    private SessionView? _currentView;      // 当前显示的单个服务页
    private ObservableSession? _selected;   // 当前高亮的单个服务
    private bool _systemActive;             // 当前是否显示“系统 / 工具日志”页
    private bool _switchingWorkspace;       // 下拉被程序性改写时忽略选择变化
    private bool _closing;                  // 已进入“结束进程再退出”流程，避免重复触发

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

        RefreshWorkspacePicker();
        BuildServices();

        Opened += OnOpened;
        Closing += OnClosing;
    }

    // ---------- 初始化 / 工作区切换后的重建 ----------

    /// <summary>把顶部下拉重新绑到 <see cref="Workspaces.All"/> 并选中当前工作区。</summary>
    private void RefreshWorkspacePicker()
    {
        _switchingWorkspace = true;
        WorkspacePicker.ItemsSource = Workspaces.All;
        WorkspacePicker.SelectedItem = Workspaces.Active;
        _switchingWorkspace = false;
        UpdateWorkspaceHeader();
    }

    private void UpdateWorkspaceHeader()
        => ServiceListHeader.Text = $"服务进程 · {Workspaces.ActiveName}";

    /// <summary>
    /// 按<b>当前工作区</b>的服务清单重建左侧列表与右侧详情页。
    /// 调用前必须已结束旧进程（旧会话会被丢弃）。
    /// </summary>
    private void BuildServices()
    {
        DetachServices();

        var defs = Workspaces.Active?.Services ?? new List<ServiceDef>();
        _vms = defs.Select(d => new ObservableSession(new ServiceSession(d))).ToArray();
        _sessions = _vms.Select(v => v.Session).ToArray();
        foreach (var vm in _vms)
            vm.PropertyChanged += OnVmPropertyChanged;

        ServiceList.ItemsSource = _vms;

        foreach (var vm in _vms)
        {
            var view = new SessionView(vm, () => CbAutoScroll.IsChecked == true)
            {
                IsVisible = false,
                StartOverride = () => _ = ReclaimAndStartAsync(vm),
            };
            _views[vm] = view;
            DetailHost.Children.Add(view);
        }

        UpdateWorkspaceHeader();
        UpdateSummary();

        // 默认选中首个服务（若无服务则退回系统页）
        if (_vms.Length > 0)
            Select(_vms[0]);
        else
            SelectSystem();
    }

    /// <summary>丢弃旧工作区的服务视图与会话（必须在这些进程已停止后调用）。</summary>
    private void DetachServices()
    {
        foreach (var vm in _vms)
            vm.PropertyChanged -= OnVmPropertyChanged;

        for (int i = DetailHost.Children.Count - 1; i >= 0; i--)
        {
            if (DetailHost.Children[i] is SessionView view)
            {
                view.Detach();
                DetailHost.Children.RemoveAt(i);
            }
        }

        foreach (var session in _sessions)
            session.Dispose();

        _views.Clear();
        _currentView = null;
        _selected = null;
        _systemActive = false;
        if (_systemView is not null)
            _systemView.IsVisible = false;
        ServiceList.ItemsSource = null;
    }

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

        if (!_views.TryGetValue(vm, out var next))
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

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => UpdateSummary();

    private void UpdateSummary()
    {
        if (!IsLoaded)
            return;
        int running = _sessions.Count(s => s.IsRunning);
        SummaryText.Text = $"运行 {running} / {_sessions.Length} 个进程";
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
        => await ResetAndStartAsync(_vms.Where(v => v.Def.AutoStart).ToArray());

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

        if (_vms.Length > 0)
        {
            LogGlobal($"当前工作区「{Workspaces.ActiveName}」（根目录 {Workspaces.Active?.RootDisplay}）：已从 {file} 读取 {_vms.Length} 个调试服务。");
            if (Workspaces.All.Count > 1)
                LogGlobal($"配置目录下共有 {Workspaces.All.Count} 个工作区：{string.Join('、', Workspaces.All.Select(w => w.FileName))}，可在顶部「工作区」下拉里切换。");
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
        if (vm.Session.IsRunning)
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
    /// 启动一组服务前的对外约定：先把场景里在跑的服务全部停掉、再把本清单所有端口上的
    /// 占用进程（含孤儿/外部实例）杀干净，最后才逐个启动，避免端口残留导致“只启动打不开”。
    /// </summary>
    private async Task ResetAndStartAsync(IReadOnlyCollection<ObservableSession> targets)
    {
        var running = _sessions.Where(s => s.IsRunning).ToList();
        if (running.Count > 0)
            await Task.WhenAll(running.Select(s => s.StopAndWaitAsync()));
        await CleanupAllPortsAsync("启动准备");
        await StartServicesSequentiallyAsync(targets);
    }

    /// <summary>打开“服务设置”窗口：编辑<b>当前工作区</b>的服务清单（保存写回 Helper:Workspaces[i].Services）。</summary>
    private void OnSettings(object? sender, RoutedEventArgs e)
    {
        var win = new ServiceSettingsWindow(_savedPath =>
        {
            // 保存后：没有进程在跑就地生效，否则提示停止后重启
            Dispatcher.UIThread.Post(() => _ = ReloadActiveServicesAsync());
        });
        win.ShowDialog(this);
    }

    /// <summary>「服务设置」保存后：无进程在跑则立即重建生效，否则提示需停止后重启。</summary>
    private async Task ReloadActiveServicesAsync()
    {
        if (_sessions.Any(s => s.IsRunning))
        {
            await MessageDialog.ShowAsync(this,
                "服务配置已保存。当前仍有进程在运行，请停止全部进程后重启本程序（或切换一次工作区）使新配置生效。",
                "服务设置");
            return;
        }

        BuildServices();
        LogGlobal($"工作区「{Workspaces.ActiveName}」的服务配置已保存并生效（{_sessions.Length} 个服务）。");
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

    /// <summary>结束所有服务端口上的监听进程（本工具管理中的会话若仍在跑也会被结束）。</summary>
    private async Task CleanupAllPortsAsync(string action)
    {
        var ports = ServiceDef.All.SelectMany(d => d.Ports ?? Array.Empty<int>()).Distinct().ToArray();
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
    /// 切换工作区：先确认并结束当前工作区在跑的进程，再整份换掉左侧服务列表与右侧详情。
    /// 选择被用户取消时把下拉拨回当前工作区。
    /// </summary>
    private async void OnWorkspaceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_switchingWorkspace || WorkspacePicker.SelectedItem is not WorkspaceDef target)
            return;
        if (ReferenceEquals(target, Workspaces.Active))
            return;

        var running = _sessions.Count(s => s.IsRunning);
        if (running > 0)
        {
            var ok = await MessageDialog.ConfirmAsync(this,
                $"切换到工作区「{target.DisplayName}」需要先结束当前工作区的 {running} 个进程。\n\n继续吗？",
                "切换工作区");
            if (!ok)
            {
                RefreshWorkspacePicker();
                return;
            }
        }

        await StopAllAsync();
        Workspaces.Activate(target);          // 更新根目录 / 服务清单并落盘
        BuildServices();
        ReportWorkspaceSwitch(target);
    }

    /// <summary>结束当前工作区所有在跑的进程。</summary>
    private async Task StopAllAsync()
    {
        var running = _sessions.Where(s => s.IsRunning).ToList();
        if (running.Count == 0)
            return;
        LogGlobal($"正在结束 {running.Count} 个进程…");
        try
        {
            await Task.WhenAll(running.Select(s => s.StopAndWaitAsync()));
        }
        catch
        {
            // 忽略个别结束失败
        }
    }

    private void ReportWorkspaceSwitch(WorkspaceDef target)
        => LogGlobal($"已切换到工作区「{target.DisplayName}」（根目录 {target.RootDisplay}，{_sessions.Length} 个服务，配置 {target.FileDisplay}）。");

    /// <summary>打开「工作区」窗口：新增 / 重命名 / 改根目录 / 删除（可以有多个项目）。</summary>
    private void OnManageWorkspaces(object? sender, RoutedEventArgs e)
    {
        var win = new WorkspaceSettingsWindow(list =>
            Dispatcher.UIThread.Post(() => _ = ApplyWorkspaceEditsAsync(list)));
        win.ShowDialog(this);
    }

    /// <summary>
    /// 「工作区」窗口保存后：落盘并刷新下拉。当前工作区只是改了名称/根目录就地更新；
    /// 若当前工作区被删除或替换，则确认后停进程并重建服务列表。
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

        if (!sameWorkspace)
        {
            var running = _sessions.Count(s => s.IsRunning);
            if (running > 0)
            {
                var ok = await MessageDialog.ConfirmAsync(this,
                    $"当前工作区「{previous?.DisplayName}」已被删除或替换，切换到「{next.DisplayName}」需要先结束它的 {running} 个进程。\n\n继续吗？",
                    "工作区");
                if (!ok)
                    return;      // 不落盘：用户可以重新打开窗口调整
            }
            await StopAllAsync();
        }

        Workspaces.SetAll(edited, next);
        RefreshWorkspacePicker();

        if (sameWorkspace)
        {
            LogGlobal($"工作区已更新：「{next.DisplayName}」（根目录 {next.RootDisplay}，配置 {next.FileDisplay}）。改名会同步改名配置文件；根目录改动只影响之后启动的进程。");
            return;
        }

        BuildServices();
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
                SuggestedFileName = "helper-config.json",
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

    /// <summary>导入后重载：有进程在跑时先确认能否结束，然后从配置目录重读工作区并重建界面。</summary>
    private async Task ReloadAfterImportAsync(ConfigIO.ImportSummary summary)
    {
        var headline = summary.WholeSet
            ? $"已导入 {summary.Workspaces} 个工作区 / {summary.Services} 个服务（整份替换）"
            : $"已导入工作区「{summary.Names}」（{summary.Services} 个服务，同名者被替换）";

        var running = _sessions.Count(s => s.IsRunning);
        if (running > 0)
        {
            var ok = await MessageDialog.ConfirmAsync(this,
                $"{headline}。\n\n需要先结束正在运行的 {running} 个进程才能立即生效。继续吗？",
                "导入配置");
            if (!ok)
            {
                await MessageDialog.ShowAsync(this,
                    $"配置已写入 {AppConfig.ConfigDir}：\n\n请停止全部进程后重启本程序（或切换一次工作区）使其生效。",
                    "导入配置");
                return;
            }
        }

        await StopAllAsync();
        Workspaces.Load();
        RefreshWorkspacePicker();
        BuildServices();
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

        var running = _sessions.Where(s => s.IsRunning).ToList();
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
            $"仍有 {running.Count} 个子进程在运行。\n\n确定退出并让它们继续在后台运行吗？",
            "退出");
        if (!yes)
            e.Cancel = true;
    }
}
