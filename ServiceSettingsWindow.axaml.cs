using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LaunchDeck;

/// <summary>
/// 可编辑的一行服务项（绑定到设置窗口表单）。
/// 选定「框架类型」后自动带出该框架的命令、参数、端口、地址与部署默认值；
/// 之后手改过的字段不会被再次切换框架时覆盖（见 <see cref="ApplyFrameworkDefaults"/>）。
/// </summary>
public sealed class EditableServiceRow : INotifyPropertyChanged
{
    private string _id = "";
    private string _title = "";
    private string _notes = "";
    private string _url = "";
    private string _command = "";
    private string _arguments = "";
    private string _workingDirectory = "";
    private string _portsText = "";
    private bool _autoStart = true;
    private bool _autoInstall = true;

    private FrameworkProfile _framework = Frameworks.Get(Frameworks.CustomKey);
    private bool? _deployEnabled;
    private DeployKindOption _deployKind = DeployKinds.Get(DeployKinds.ByFramework);
    private string _deployName = "";
    private string _deployHost = "";
    private string _deployPortText = "";
    private string _deployEntry = "";
    private string _deployTarget = "";
    private string _deployBaseImage = "";
    private string _deployBuildCommand = "";
    private string _deployOutputDir = "";
    private string _deployInstallCommand = "";
    private string _deployExtraCaps = "";
    private string _deployEnv = "";
    private string _deployRemoteRoot = "";
    private string _deployScript = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    // ---------- 下拉数据源（所有行共用同一份静态列表） ----------

    public IReadOnlyList<FrameworkProfile> FrameworkChoices => Frameworks.All;
    public IReadOnlyList<DeployKindOption> DeployKindChoices => DeployKinds.All;

    // ---------- 基本字段 ----------

    public string Id { get => _id; set { _id = value; OnChanged(); } }
    public string Title { get => _title; set { _title = value; OnChanged(); } }
    public string Notes { get => _notes; set { _notes = value; OnChanged(); } }
    public string Url { get => _url; set { _url = value; OnChanged(); } }

    /// <summary>启动命令（dotnet / npm / go …）。</summary>
    public string Command { get => _command; set { _command = value; OnChanged(); } }

    /// <summary>启动参数（watch --no-hot-reload / run dev …）。</summary>
    public string Arguments { get => _arguments; set { _arguments = value; OnChanged(); } }

    /// <summary>工作目录：相对工作区根或绝对路径。</summary>
    public string WorkingDirectory { get => _workingDirectory; set { _workingDirectory = value; OnChanged(); } }

    public string PortsText { get => _portsText; set { _portsText = value; OnChanged(); } }
    public bool AutoStart { get => _autoStart; set { _autoStart = value; OnChanged(); } }

    /// <summary>启动前自动安装依赖（仅缺 node_modules 时触发）。</summary>
    public bool AutoInstall { get => _autoInstall; set { _autoInstall = value; OnChanged(); } }

    /// <summary>框架类型；赋新值时自动套用该框架的默认命令/端口/部署配置。</summary>
    public FrameworkProfile SelectedFramework
    {
        get => _framework;
        set
        {
            if (value is null || ReferenceEquals(_framework, value))
                return;
            ApplyFrameworkDefaults(value);
        }
    }

    // ---------- 部署字段 ----------

    /// <summary>是否可部署；三态（null = 按框架默认）。</summary>
    public bool? DeployEnabled { get => _deployEnabled; set { _deployEnabled = value; OnChanged(); } }

    /// <summary>部署方式；留「按框架默认」即跟随框架档案。</summary>
    public DeployKindOption SelectedDeployKind
    {
        get => _deployKind;
        set
        {
            if (value is null || ReferenceEquals(_deployKind, value))
                return;
            _deployKind = value;
            OnChanged();
        }
    }

    public string DeployName { get => _deployName; set { _deployName = value; OnChanged(); } }
    public string DeployHost { get => _deployHost; set { _deployHost = value; OnChanged(); } }
    public string DeployPortText { get => _deployPortText; set { _deployPortText = value; OnChanged(); } }
    public string DeployEntry { get => _deployEntry; set { _deployEntry = value; OnChanged(); } }
    public string DeployTarget { get => _deployTarget; set { _deployTarget = value; OnChanged(); } }
    public string DeployBaseImage { get => _deployBaseImage; set { _deployBaseImage = value; OnChanged(); } }
    public string DeployBuildCommand { get => _deployBuildCommand; set { _deployBuildCommand = value; OnChanged(); } }
    public string DeployOutputDir { get => _deployOutputDir; set { _deployOutputDir = value; OnChanged(); } }
    public string DeployInstallCommand { get => _deployInstallCommand; set { _deployInstallCommand = value; OnChanged(); } }
    public string DeployExtraCaps { get => _deployExtraCaps; set { _deployExtraCaps = value; OnChanged(); } }
    public string DeployEnv { get => _deployEnv; set { _deployEnv = value; OnChanged(); } }
    public string DeployRemoteRoot { get => _deployRemoteRoot; set { _deployRemoteRoot = value; OnChanged(); } }
    public string DeployScript { get => _deployScript; set { _deployScript = value; OnChanged(); } }

    // ---------- 框架默认值 ----------

    private void ApplyFrameworkDefaults(FrameworkProfile next)
    {
        var prev = _framework;

        Command = Fill(Command, prev.Command, next.Command);
        Arguments = Fill(Arguments, prev.Arguments, next.Arguments);
        PortsText = Fill(PortsText, PortText(prev), PortText(next));
        Url = Fill(Url, UrlFor(prev), UrlFor(next));

        // 部署：只填「还空着」或「仍等于旧框架默认值」的字段
        DeployBaseImage = Fill(DeployBaseImage, prev.BaseImage, next.BaseImage);
        DeployEntry = Fill(DeployEntry, prev.Entry, next.Entry);
        DeployBuildCommand = Fill(DeployBuildCommand, prev.BuildCommand, next.BuildCommand);
        DeployOutputDir = Fill(DeployOutputDir, prev.OutputDir, next.OutputDir);
        DeployInstallCommand = Fill(DeployInstallCommand, prev.InstallCommand, next.InstallCommand);

        _framework = next;
        OnChanged(nameof(SelectedFramework));
    }

    /// <summary>字段为空、或仍等于旧框架的默认值时，才用新框架的默认值覆盖。</summary>
    private static string Fill(string current, string previousDefault, string nextDefault)
        => (current.Length == 0 || current == previousDefault) ? nextDefault : current;

    private static string PortText(FrameworkProfile profile)
        => profile.Port > 0 ? profile.Port.ToString() : "";

    private static string UrlFor(FrameworkProfile profile)
        => profile.Port > 0 ? $"http://localhost:{profile.Port}" : "";

    // ---------- 与配置对象互转 ----------

    public static EditableServiceRow From(ServiceDef d)
    {
        var row = new EditableServiceRow
        {
            _id = d.Id,
            _title = d.Title,
            _notes = d.Notes,
            _url = d.Url ?? "",
            _command = d.Command,
            _arguments = d.Arguments,
            _workingDirectory = d.WorkingDirectory,
            _portsText = string.Join(",", d.Ports ?? Array.Empty<int>()),
            _autoStart = d.AutoStart,
            _autoInstall = d.AutoInstall,
            _framework = Frameworks.Get(d.Framework),
            _deployEnabled = d.Deploy.Enabled,
            _deployKind = DeployKinds.Get(d.Deploy.Kind),
            _deployName = d.Deploy.Name,
            _deployHost = d.Deploy.Host,
            _deployPortText = d.Deploy.Port?.ToString() ?? "",
            _deployEntry = d.Deploy.Entry,
            _deployTarget = d.Deploy.Target,
            _deployBaseImage = d.Deploy.BaseImage,
            _deployBuildCommand = d.Deploy.BuildCommand,
            _deployOutputDir = d.Deploy.OutputDir,
            _deployInstallCommand = d.Deploy.InstallCommand,
            _deployExtraCaps = d.Deploy.ExtraCaps,
            _deployEnv = d.Deploy.Env,
            _deployRemoteRoot = d.Deploy.RemoteRoot,
            _deployScript = d.Deploy.Script,
        };
        return row;
    }

    /// <summary>按当前表单内容生成服务项（ports 由调用方校验后传入）。</summary>
    public ServiceDef ToDef(string id, int[] ports) => new()
    {
        Id = id,
        Title = Title.Trim(),
        Notes = Notes ?? "",
        Framework = _framework.Key,
        Command = Command.Trim(),
        Arguments = Arguments ?? "",
        WorkingDirectory = WorkingDirectory ?? "",
        Url = (Url ?? "").Trim(),
        AutoStart = AutoStart,
        AutoInstall = AutoInstall,
        Ports = ports,
        Deploy = new DeployConfig
        {
            Enabled = DeployEnabled,
            Kind = _deployKind.Key,
            Name = DeployName?.Trim() ?? "",
            Host = DeployHost?.Trim() ?? "",
            Port = int.TryParse((DeployPortText ?? "").Trim(), out var dp) && dp > 0 ? dp : null,
            Entry = DeployEntry?.Trim() ?? "",
            Target = DeployTarget?.Trim() ?? "",
            BaseImage = DeployBaseImage?.Trim() ?? "",
            BuildCommand = DeployBuildCommand?.Trim() ?? "",
            OutputDir = DeployOutputDir?.Trim() ?? "",
            InstallCommand = DeployInstallCommand?.Trim() ?? "",
            ExtraCaps = DeployExtraCaps?.Trim() ?? "",
            Env = DeployEnv?.Trim() ?? "",
            RemoteRoot = DeployRemoteRoot?.Trim() ?? "",
            Script = DeployScript ?? "",
        },
    };

    private void OnChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>服务设置窗口：字段编辑 → 保存写回 appsettings.json 里<b>当前工作区</b>的 LaunchDeck:Workspaces[i].Services。</summary>
public partial class ServiceSettingsWindow : Window
{
    private readonly System.Collections.ObjectModel.ObservableCollection<EditableServiceRow> _rows = new();
    private readonly Action<string>? _applySaved;

    public ServiceSettingsWindow(Action<string>? applySaved)
    {
        _applySaved = applySaved;
        InitializeComponent();
        foreach (var d in ServiceDef.All)
            _rows.Add(EditableServiceRow.From(d));
        ServiceRows.ItemsSource = _rows;
        HintText.Text = $"工作区「{Workspaces.ActiveName}」· {_rows.Count} 项 → 文件 {Workspaces.ActiveFileDisplay}";
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        // 先按「自定义」建成空行，再选中第一个框架触发默认值填充
        // （命令/参数/端口/地址/部署字段随之带出，换成所需框架即可替换）
        var row = EditableServiceRow.From(new ServiceDef
        {
            Id = "",
            Title = "new-service",
            Framework = Frameworks.CustomKey,
            Ports = Array.Empty<int>(),
        });
        row.SelectedFramework = Frameworks.All[0];
        _rows.Add(row);
    }

    private void OnDeleteRow(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditableServiceRow row })
            _rows.Remove(row);
    }

    /// <summary>解析端口输入：空白视为未填；非法返回错误信息。</summary>
    private static string? ValidatePorts(string s, out int[] ports)
    {
        ports = Array.Empty<int>();
        if (string.IsNullOrWhiteSpace(s))
            return null;
        var parts = s.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<int>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part.Trim(), out var value) || value <= 0 || value > 65535)
                return $"端口非法：{s}";
            list.Add(value);
        }
        ports = list.ToArray();
        return null;
    }

    /// <summary>从名称生成稳定的 Id（仅用于标识，中文等非 ASCII 字符会被丢弃；为空则回退序号）。</summary>
    private static string Slug(string title, int fallbackIndex)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in title.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
                sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-')
                sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        return slug.Length > 0 ? slug : $"service-{fallbackIndex}";
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        int idx = 0;
        var defs = new List<ServiceDef>();
        foreach (var r in _rows)
        {
            idx++;
            if (string.IsNullOrWhiteSpace(r.Title))
                r.Title = $"service-{idx}";
            if (string.IsNullOrWhiteSpace(r.Command))
            {
                HintText.Text = $"「{r.Title}」未填写启动命令：请先选择框架类型，或手工填写命令（如 dotnet / npm / go）";
                return;
            }
            var errPort = ValidatePorts(r.PortsText, out var ports);
            if (errPort != null)
            {
                HintText.Text = errPort;
                return;
            }
            var id = string.IsNullOrWhiteSpace(r.Id) ? Slug(r.Title, idx) : r.Id.Trim();
            defs.Add(r.ToDef(id, ports));
        }

        try
        {
            // 只替换当前工作区的服务清单，其它工作区、设置项与 LaunchDeck 节以外的内容保持不变
            Workspaces.ReplaceActiveServices(defs);

            HintText.Text = $"已保存 {defs.Count} 项到工作区「{Workspaces.ActiveName}」（{Workspaces.ActiveFileDisplay}）";
            _applySaved?.Invoke(AppConfig.Path);
        }
        catch (Exception ex)
        {
            HintText.Text = $"保存失败：{ex.Message}";
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
