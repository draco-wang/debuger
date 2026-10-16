using System;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LaunchDeck;

/// <summary>单个进程的详情视图：订阅 ServiceSession 事件并持续追加日志。</summary>
public sealed partial class SessionView : UserControl
{
    private const int MaxLogChars = 800_000;
    private const int KeepLogChars = 450_000;

    private readonly ObservableSession _vm;
    private readonly ServiceSession _session;
    private readonly Func<bool> _autoScroll;
    private readonly DispatcherTimer _flushTimer;
    private readonly object _gate = new();
    private readonly List<(string Text, bool System)> _pending = new();
    private readonly StringBuilder _log = new(MaxLogChars);
    private bool _deploying;

    /// <summary>可选：主窗口注入的“先清端口再启动”处理器；为空则直接启动该进程（不额外抢占）。</summary>
    public Action? StartOverride { get; set; }

    public SessionView(ObservableSession vm, Func<bool> autoScroll)
    {
        _vm = vm;
        _session = vm.Session;
        _autoScroll = autoScroll;

        InitializeComponent();
        DataContext = vm;

        if (string.IsNullOrEmpty(_session.Def.Url))
            BtnOpen.IsVisible = false;

        // 仅可部署的服务显示“部署”按钮
        if (!_session.Def.CanDeploy)
            BtnDeploy.IsVisible = false;

        _session.OutputLine += OnOutput;
        _session.SystemMessage += OnSystem;
        _session.LogsCleared += OnLogsCleared;

        _flushTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        _flushTimer.Tick += (_, _) => FlushLog();
        _flushTimer.Start();
    }

    // ---------- 事件入口（后台线程） ----------

    private void OnOutput(string line) => Enqueue(line, system: false);
    private void OnSystem(string message) => Enqueue(message, system: true);

    /// <summary>
    /// 切换工作区时本视图会被丢弃：停掉刷写定时器并退订会话事件，
    /// 避免旧视图继续持有日志与订阅（会话本身由主窗口负责停止）。
    /// </summary>
    public void Detach()
    {
        _flushTimer.Stop();
        _session.OutputLine -= OnOutput;
        _session.SystemMessage -= OnSystem;
        _session.LogsCleared -= OnLogsCleared;
        lock (_gate)
            _pending.Clear();
    }

    // 启动/重启时清空旧日志（在 UI 线程执行，避免与 FlushLog 竞态）
    private void OnLogsCleared() => Dispatcher.UIThread.Post(() =>
    {
        lock (_gate)
        {
            _pending.Clear();
            _log.Clear();
        }
        LogBox.Text = string.Empty;
    });

    private void Enqueue(string text, bool system)
    {
        lock (_gate)
            _pending.Add((text, system));
    }

    // ---------- 日志刷写（UI 线程） ----------

    private void FlushLog()
    {
        List<(string Text, bool System)> batch;
        lock (_gate)
        {
            if (_pending.Count == 0)
                return;
            batch = new List<(string Text, bool System)>(_pending);
            _pending.Clear();
        }

        var sb = new StringBuilder(batch.Count * 96);
        string stamp = DateTime.Now.ToString("HH:mm:ss");
        foreach (var entry in batch)
        {
            if (entry.System)
                sb.Append('[').Append(stamp).Append("] ").Append(ServiceSession.CleanLine(entry.Text));
            else
                sb.Append(ServiceSession.CleanLine(entry.Text));
            sb.Append('\n');
        }

        _log.Append(sb);
        if (_log.Length > MaxLogChars)
            _log.Remove(0, _log.Length - KeepLogChars);

        var logText = _log.ToString();
        LogBox.Text = logText;
        LogBox.CaretIndex = logText.Length;
        if (_autoScroll())
            ScrollLogToEnd();
    }

    private void ScrollLogToEnd()
    {
        try
        {
            // 设置 CaretIndex 后让内部滚动跟随光标（若焦点不在文本框，
            // 部分平台需要显式滚到底部；Avalonia 11 起 TextBox 自带滚动）。
            LogBox.CaretIndex = LogBox.Text?.Length ?? 0;
        }
        catch
        {
            // 忽略滚动失败
        }
    }

    // ---------- 操作按钮 ----------

    private void OnStart(object? sender, RoutedEventArgs e)
    {
        if (StartOverride is not null)
            StartOverride();
        else
            _session.Start();
    }

    private void OnStop(object? sender, RoutedEventArgs e) => _session.Stop();

    /// <summary>部署本服务（按框架/部署配置生成脚本），输出写入本服务的日志面板。</summary>
    private async void OnDeploy(object? sender, RoutedEventArgs e)
    {
        var def = _session.Def;
        if (!def.CanDeploy || _deploying)
            return;
        _deploying = true;
        BtnDeploy.IsEnabled = false;
        Enqueue($"===== 部署 {DeployRunner.TitleOf(def)} 开始 =====", system: true);
        try
        {
            var code = await DeployRunner.RunAsync(def, _session.WorkspaceRoot, line => Enqueue(line, system: true));
            Enqueue($"===== 部署结束（退出码 {code}）=====", system: true);
        }
        finally
        {
            _deploying = false;
            BtnDeploy.IsEnabled = true;
        }
    }

    private void OnCopy(object? sender, RoutedEventArgs e) => CopySelectionOrAll();

    /// <summary>TextBox.Text 在 Avalonia 注解为可空，统一取安全值。</summary>
    private string LogText => LogBox.Text ?? "";

    private void OnClear(object? sender, RoutedEventArgs e)
    {
        _log.Clear();
        LogBox.Text = "";
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        var url = _session.Def.Url;
        if (string.IsNullOrEmpty(url))
            return;
        var top = TopLevel.GetTopLevel(this);
        try
        {
            if (top?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri(url));
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowAsync(top as Window, $"打开页面失败：{ex.Message}", "打开页面");
        }
    }

    // ---------- 右键菜单 ----------

    private void OnMenuCopySelection(object? sender, RoutedEventArgs e)
    {
        var text = LogText;
        if (LogBox.SelectionEnd > LogBox.SelectionStart)
            CopyText(text.Substring(LogBox.SelectionStart, LogBox.SelectionEnd - LogBox.SelectionStart));
        else
            CopySelectionOrAll();
    }

    private void OnMenuCopyAll(object? sender, RoutedEventArgs e) => CopyText(LogText);

    private void OnMenuClear(object? sender, RoutedEventArgs e) => OnClear(sender, e);

    private void OnMenuSelectAll(object? sender, RoutedEventArgs e)
    {
        LogBox.Focus();
        LogBox.SelectionStart = 0;
        LogBox.SelectionEnd = LogText.Length;
    }

    private void CopySelectionOrAll()
    {
        string text = LogBox.SelectionEnd > LogBox.SelectionStart
            ? LogText.Substring(LogBox.SelectionStart, LogBox.SelectionEnd - LogBox.SelectionStart)
            : LogText;
        if (text.Length == 0)
            return;
        CopyText(text);
    }

    private async void CopyText(string text)
    {
        var top = TopLevel.GetTopLevel(this);
        try
        {
            if (top?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowAsync(top as Window, $"复制失败：{ex.Message}", "复制日志");
        }
    }
}
