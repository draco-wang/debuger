using System;
using System.Collections.Generic;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;

namespace LaunchDeck;

/// <summary>
/// “系统 / 工具日志”页：集中显示调试工具自身产生的全局消息
/// （清理端口、全部停止/启动等跨服务操作），不混进单个服务的日志面板。
/// </summary>
public sealed partial class SystemLogView : UserControl
{
    private const int MaxLogChars = 800_000;
    private const int KeepLogChars = 450_000;

    private readonly DispatcherTimer _timer;
    private readonly object _gate = new();
    private readonly List<string> _pending = new();
    private readonly StringBuilder _log = new(MaxLogChars);

    public SystemLogView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += (_, _) => Flush();
        _timer.Start();
    }

    /// <summary>追加一条工具全局日志。可任意线程调用。</summary>
    public void Append(string message)
    {
        if (string.IsNullOrEmpty(message))
            return;
        lock (_gate)
            _pending.Add(message);
        if (Dispatcher.UIThread.CheckAccess())
            Flush();
    }

    /// <summary>清空系统日志。可任意线程调用。</summary>
    public void ClearAll()
    {
        lock (_gate)
        {
            _pending.Clear();
            _log.Clear();
        }
        if (Dispatcher.UIThread.CheckAccess())
            Flush();
        else
            Dispatcher.UIThread.Post(Flush);
    }

    private void Flush()
    {
        List<string> batch;
        lock (_gate)
        {
            if (_pending.Count == 0)
                return;
            batch = new List<string>(_pending);
            _pending.Clear();
        }

        var sb = new StringBuilder(batch.Count * 96);
        string stamp = DateTime.Now.ToString("HH:mm:ss");
        foreach (var line in batch)
        {
            sb.Append('[').Append(stamp).Append("] ");
            sb.Append(ServiceSession.CleanLine(line));
            sb.Append('\n');
        }

        _log.Append(sb);
        if (_log.Length > MaxLogChars)
            _log.Remove(0, _log.Length - KeepLogChars);

        var text = _log.ToString();
        LogBox.Text = text;
        LogBox.CaretIndex = text.Length;
    }

    private void OnClear(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ClearAll();
}
