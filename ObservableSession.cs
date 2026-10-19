using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Threading;

namespace LaunchDeck;

/// <summary>
/// 服务进程的 UI 视图模型：把 ServiceSession 的后台事件翻译为可绑定的显示属性。
/// </summary>
public sealed class ObservableSession : INotifyPropertyChanged
{
    private static readonly IBrush BrushRunning = NewBrush(0x4C, 0xC3, 0x8A);
    private static readonly IBrush BrushBusy = NewBrush(0xF2, 0xA9, 0x3B);
    private static readonly IBrush BrushStopped = NewBrush(0x5E, 0x65, 0x72);
    private static readonly IBrush BrushRow = NewBrush(0x1B, 0x1E, 0x24);
    private static readonly IBrush BrushRowSelected = NewBrush(0x2C, 0x35, 0x50);

    private SessionState _state = SessionState.Stopped;
    private int? _pid;
    private bool _selected;

    public ObservableSession(ServiceSession session)
    {
        Session = session;
        Def = session.Def;
        session.StateChanged += OnStateChanged;
        Sync();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ServiceSession Session { get; }
    public ServiceDef Def { get; }

    public string Title => Def.Title;
    public string Notes => Def.Notes;
    public string CommandLine => Def.CommandLine;

    public string StatusText { get; private set; } = "已停止";
    public IBrush DotBrush { get; private set; } = BrushStopped;
    public IBrush StatusBrush => DotBrush;

    public bool CanStart => _state == SessionState.Stopped;
    public bool CanInterrupt => _state is SessionState.Running or SessionState.Installing;

    /// <summary>侧栏行背景：选中态高亮。</summary>
    public IBrush RowBrush => _selected ? BrushRowSelected : BrushRow;

    public void SetSelected(bool value)
    {
        if (_selected == value)
            return;
        _selected = value;
        Raise(nameof(RowBrush));
    }

    private void OnStateChanged(SessionState state)
        => RunOnUi(Sync);

    private void Sync()
    {
        _state = Session.State;
        _pid = Session.Pid;

        StatusText = _state switch
        {
            SessionState.Running => _pid is int pid ? $"运行中 · PID {pid}" : "运行中",
            SessionState.Starting => "启动中 …",
            SessionState.Installing => "安装依赖 …",
            SessionState.Stopping => "停止中 …",
            _ => "已停止",
        };
        DotBrush = _state switch
        {
            SessionState.Running => BrushRunning,
            SessionState.Starting or SessionState.Installing or SessionState.Stopping => BrushBusy,
            _ => BrushStopped,
        };

        Raise(nameof(StatusText));
        Raise(nameof(SideText));
        Raise(nameof(DotBrush));
        Raise(nameof(StatusBrush));
        Raise(nameof(CanStart));
        Raise(nameof(CanInterrupt));
    }

    /// <summary>侧栏副标题 = 状态文本。</summary>
    public string SideText => StatusText;

    private void RunOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static IBrush NewBrush(byte r, byte g, byte b)
        => new SolidColorBrush(Color.FromRgb(r, g, b));
}
