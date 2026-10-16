using System.IO;

namespace LaunchDeck;

/// <summary>全局可变状态（<b>当前</b>工作区的根目录、冒烟测试标记等）。</summary>
public static class AppState
{
    /// <summary>
    /// 当前工作区的根目录：服务项里的相对目录都相对它解析。
    /// 由 <see cref="Workspaces"/> 在启动与切换工作区时赋值。
    /// </summary>
    public static string WorkspaceRoot { get; set; } = FindWorkspaceRoot();

    public static bool IsSmokeTest { get; set; }

    /// <summary>
    /// 自动探测工作区根目录的兜底：从程序所在目录向上找含 .git 的目录；
    /// 正常情况下用配置文件里当前工作区的根目录（<c>~/.config/LaunchDeck/&lt;工作区名&gt;.json</c> 的 Root）。
    /// </summary>
    public static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            try
            {
                if (Directory.Exists(Path.Combine(dir.FullName, ".git")))
                    return dir.FullName;
            }
            catch
            {
                return "";
            }
        }
        return "";
    }
}
