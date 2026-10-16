using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LaunchDeck;

/// <summary>
/// 配置的导入 / 导出。日常配置是「一个工作区一个文件」（<c>~/.config/launchdeck/*.json</c>），
/// 导入 / 导出则用<b>单文件</b>形式把整套环境（全部工作区 + 各自的服务清单 + 部署配置 + 设置项）
/// 打包，便于换机、备份或分享：
/// <code>
/// { "LaunchDeck": {
///     "Version": 3, "ActiveWorkspace": "主站",
///     "AutoScroll": true, "AutoStartOnOpen": false, "KillOnExit": true,
///     "Workspaces": [ { "Name": "主站", "Root": "…", "Services": [ … ] }, … ] } }
/// </code>
/// 导入规则：文件里带 <c>Workspaces</c>（整份导出）→ 整份替换；
/// 不带（单个工作区文件，或旧版 <c>WorkspaceRoot</c> + <c>Services</c>）→ 按名称新增或替换那一个，其它工作区不动。
/// </summary>
internal static class ConfigIO
{
    /// <summary>配置结构版本号（写入每个配置文件的 Version，便于以后按版本迁移）。</summary>
    public const int CurrentVersion = 3;

    /// <summary>配置节里参与导入/导出的设置键（工作区单独处理，见 <see cref="Workspaces"/>）。</summary>
    private static readonly string[] SettingsKeys =
    {
        "AutoScroll", "AutoStartOnOpen", "KillOnExit",
    };

    /// <summary>导入结果：工作区数量、服务项总数、是否整份替换、涉及的工作区名。</summary>
    public readonly record struct ImportSummary(int Workspaces, int Services, bool WholeSet, string Names);

    /// <summary>
    /// 导出当前配置到指定文件：先把设置与工作区写回配置目录，再打包成单文件，
    /// 因此导出的内容与「此刻程序里生效的配置」完全一致。
    /// </summary>
    public static void Export(string path, AppSettings settings)
    {
        settings.Save();
        Workspaces.Save();

        var doc = new JsonObject();
        var section = AppConfig.GetSection(doc);
        section["Version"] = CurrentVersion;
        section["ActiveWorkspace"] = Workspaces.ActiveName;

        var global = AppConfig.GetSection(AppConfig.ReadRootOrEmpty(), create: false);
        foreach (var key in SettingsKeys)
        {
            if (global[key] is JsonNode node)
                section[key] = node.DeepClone();
        }

        section["Workspaces"] = JsonSerializer.SerializeToNode(Workspaces.All, AppConfig.WriteOptions) as JsonArray
                                ?? new JsonArray();

        AppConfig.SaveTo(path, doc);
    }

    /// <summary>
    /// 从文件导入配置并立即写回配置目录。
    /// 带 <c>Workspaces</c> 的文件整份替换；单个工作区文件按名称新增/替换，其它工作区保持不变。
    /// </summary>
    public static ImportSummary Import(string path)
    {
        var text = File.ReadAllText(path);
        var doc = JsonNode.Parse(text, documentOptions: AppConfig.DocOptions) as JsonObject
                  ?? throw new InvalidDataException("配置文件顶层不是 JSON 对象");

        // 兼容几种写法：{ "LaunchDeck": { … } } / { "Workspace": { … } } / 文件本身就是内容
        // （更名前叫 Helper，旧文件里的 "Helper" 节也认，见 AppConfig.FindSection）
        var incoming = doc["Workspace"] as JsonObject
                       ?? AppConfig.FindSection(doc)
                       ?? doc;

        var imported = ReadWorkspaces(incoming);
        if (imported.Count == 0)
            throw new InvalidDataException("配置文件里没有工作区：既没有 LaunchDeck:Workspaces，也没有 Name/Root + Services");

        var wholeSet = incoming["Workspaces"] is JsonArray { Count: > 0 };

        if (wholeSet)
        {
            // 整份替换：设置项也一并覆盖
            var root = AppConfig.ReadRootOrEmpty();
            var section = AppConfig.GetSection(root);
            foreach (var key in SettingsKeys)
            {
                if (incoming[key] is JsonNode node)
                    section[key] = node.DeepClone();
            }
            AppConfig.Save(root);

            Workspaces.SetAll(imported, imported[0]);
        }
        else
        {
            // 单个工作区：按名称替换同名项，否则追加；其它工作区原样保留
            var list = Workspaces.All.ToList();
            WorkspaceDef? target = null;
            foreach (var w in imported)
            {
                var index = list.FindIndex(x => string.Equals(x.DisplayName, w.DisplayName, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                    list[index] = w;
                else
                    list.Add(w);
                target = w;
            }
            Workspaces.SetAll(list, target);
        }

        var names = string.Join('、', imported.Select(w => w.DisplayName));
        var services = imported.Sum(w => w.Services?.Count ?? 0);
        return new ImportSummary(imported.Count, services, wholeSet, names);
    }

    /// <summary>
    /// 从导入内容里读工作区：优先 <c>Workspaces</c> 数组（整份导出/旧版导出）；
    /// 否则把 <c>Name/Root + Services</c>（或旧版 <c>WorkspaceRoot</c> + <c>Services</c>）当成一个工作区。
    /// </summary>
    internal static List<WorkspaceDef> ReadWorkspaces(JsonObject incoming)
    {
        if (incoming["Workspaces"] is JsonArray array && array.Count > 0)
        {
            var parsed = array.Deserialize<List<WorkspaceDef>>(AppConfig.ReadOptions) ?? new List<WorkspaceDef>();
            var list = parsed.Where(w => w is not null).ToList();
            foreach (var w in list)
                w.Services ??= new List<ServiceDef>();
            if (list.Count > 0)
                return list;
        }

        var services = ServiceDef.FromNode(incoming["Services"]);
        var root = ReadString(incoming, "Root")
                   ?? ReadString(incoming, "WorkspaceRoot")
                   ?? ReadString(incoming, "RepoRoot")
                   ?? "";
        var name = ReadString(incoming, "Name") ?? "";
        if (services.Count == 0 && string.IsNullOrWhiteSpace(root))
            return new List<WorkspaceDef>();

        return new List<WorkspaceDef>
        {
            new()
            {
                Name = string.IsNullOrWhiteSpace(name) ? WorkspaceDef.DefaultName(root) : name,
                Root = root,
                Services = services,
            },
        };
    }

    /// <summary>读字符串键（类型不对/不存在时返回 null，不抛异常）。</summary>
    private static string? ReadString(JsonObject obj, string key)
    {
        try
        {
            return obj[key] is JsonValue value ? value.GetValue<string>() : null;
        }
        catch
        {
            return null;
        }
    }
}
