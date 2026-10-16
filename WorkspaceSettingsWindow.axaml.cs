using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace LaunchDeck;

/// <summary>「工作区」对话框里可编辑的一行：名称 + 根目录。</summary>
public sealed class EditableWorkspaceRow : INotifyPropertyChanged
{
    private string _name;
    private string _root;

    public EditableWorkspaceRow(WorkspaceDef source)
    {
        Source = source;
        _name = source.Name ?? "";
        _root = source.Root ?? "";
    }

    /// <summary>
    /// 来源工作区。保存时据此<b>沿用原有的服务清单引用</b>：
    /// 这样主窗口能判断当前工作区是否被换掉，只改名称/根目录时不必重建进程列表。
    /// </summary>
    public WorkspaceDef Source { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get => _name; set { _name = value ?? ""; Raise(); Raise(nameof(FileHint)); } }
    public string Root { get => _root; set { _root = value ?? ""; Raise(); } }

    /// <summary>保存后会写入哪个文件（名称决定文件名）。</summary>
    public string FileHint => $"→ {AppConfig.ConfigFolderName}/{AppConfig.WorkspaceFileName(Name)}.json";

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// 工作区管理窗口：新增 / 重命名 / 改根目录 / 删除。
/// 保存时把整份工作区列表交给主窗口（<see cref="Workspaces.SetAll"/> 落盘并切换生效）。
/// </summary>
public partial class WorkspaceSettingsWindow : Window
{
    private readonly ObservableCollection<EditableWorkspaceRow> _rows = new();
    private readonly Action<List<WorkspaceDef>>? _saved;

    public WorkspaceSettingsWindow(Action<List<WorkspaceDef>>? saved)
    {
        _saved = saved;
        InitializeComponent();

        foreach (var w in Workspaces.All)
            _rows.Add(new EditableWorkspaceRow(w));
        WorkspaceRows.ItemsSource = _rows;
        HintText.Text = $"共 {_rows.Count} 个工作区 · 当前：{Workspaces.ActiveName}";
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        // 新行先给一个去重后的占位名与空清单；选好目录后可自行改名
        _rows.Add(new EditableWorkspaceRow(Workspaces.Create("", "")));
        HintText.Text = $"共 {_rows.Count} 个工作区 · 新工作区默认没有任何服务，可在「服务设置」里添加";
    }

    private void OnDeleteRow(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditableWorkspaceRow row })
            _rows.Remove(row);
        HintText.Text = $"共 {_rows.Count} 个工作区";
    }

    /// <summary>选择根目录；名称还是占位名时顺手按目录名命名。</summary>
    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: EditableWorkspaceRow row })
            return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择工作区根目录",
                AllowMultiple = false,
            });
            var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (string.IsNullOrEmpty(path))
                return;
            row.Root = path;
            if (string.IsNullOrWhiteSpace(row.Name) || row.Name.StartsWith("默认工作区", StringComparison.Ordinal))
                row.Name = WorkspaceDef.DefaultName(path);
        }
        catch (Exception ex)
        {
            HintText.Text = $"选择目录失败：{ex.Message}";
        }
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        var list = new List<WorkspaceDef>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in _rows)
        {
            var root = (row.Root ?? "").Trim();
            var name = (row.Name ?? "").Trim();
            if (name.Length == 0 && root.Length == 0)
                continue;                                  // 完全空白的一行：忽略
            if (name.Length == 0)
                name = WorkspaceDef.DefaultName(root);
            name = Workspaces.UniqueName(name, used);

            list.Add(new WorkspaceDef
            {
                Name = name,
                Root = root,
                // 服务清单沿用原引用（新增工作区则是一份空清单）
                Services = row.Source.Services ?? new List<ServiceDef>(),
            });
        }

        if (list.Count == 0)
        {
            HintText.Text = "至少要保留一个工作区";
            return;
        }

        _saved?.Invoke(list);
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
