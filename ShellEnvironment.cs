using System.Diagnostics;

namespace LaunchDeck;

/// <summary>
/// 给子进程准备一份「够用」的环境变量。
///
/// macOS / Linux 上从 Finder（或 Dock）启动的 GUI 应用继承的是 launchd 的最小环境，
/// <c>PATH</c> 往往只有 <c>/usr/bin:/bin:/usr/sbin:/sbin</c>——里面没有 dotnet / npm / node /
/// docker 等（它们通常在 <c>~/.dotnet10</c>、<c>/usr/local/share/dotnet</c>、<c>/opt/homebrew/bin</c> 等）。
/// 于是 <c>Process.Start("dotnet")</c> 会报 "No such file or directory"。
///
/// 这里把<b>登录 shell 的 PATH</b>、当前进程继承的 PATH 与若干常见目录合并，作为子进程的 PATH。
/// 结果只计算一次并缓存（启动一个服务时调用一次，开销可忽略）。
/// </summary>
internal static class ShellEnvironment
{
    private static readonly Lazy<string> LazyPath = new(BuildPath);

    /// <summary>子进程应使用的 PATH。</summary>
    public static string Path => LazyPath.Value;

    private static string BuildPath()
    {
        var sep = System.IO.Path.PathSeparator;
        var parts = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            dir = dir.Trim();
            if (seen.Add(dir))
                parts.Add(dir);
        }

        // 1) 登录 shell 的 PATH：最能反映用户实际安装位置（dotnet / nvm / homebrew …）
        foreach (var dir in FromLoginShell(sep))
            Add(dir);

        // 2) 当前进程继承的 PATH
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(sep))
            Add(dir);

        // 3) 常见安装目录兜底（登录 shell 取不到时也能找到）
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            Add(System.IO.Path.Combine(home, ".dotnet"));
            Add(System.IO.Path.Combine(home, ".dotnet", "tools"));
        }
        else
        {
            Add("/usr/local/bin");
            Add("/opt/homebrew/bin");
            Add("/usr/local/share/dotnet");
            Add(System.IO.Path.Combine(home, ".dotnet"));
            Add(System.IO.Path.Combine(home, ".dotnet10"));
            Add(System.IO.Path.Combine(home, ".dotnet", "tools"));
        }

        return string.Join(sep, parts);
    }

    /// <summary>问一次登录 shell 的 PATH（<c>$SHELL -lic 'printf …'</c>）；失败返回空。</summary>
    private static IEnumerable<string> FromLoginShell(char sep)
    {
        if (OperatingSystem.IsWindows())
            yield break;

        var shell = Environment.GetEnvironmentVariable("SHELL");
        if (string.IsNullOrWhiteSpace(shell) || !File.Exists(shell))
            shell = "/bin/zsh";

        string text;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = shell,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-lic");
            // 前后加换行：即使 .zshrc 打了别的东西，也能取到最后一行干净的 PATH。
            psi.ArgumentList.Add("printf '\\n%s\\n' \"$PATH\"");

            using var p = Process.Start(psi);
            if (p is null)
                yield break;

            var stdout = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();      // 丢弃启动噪声，避免管道写满
            if (!p.WaitForExit(4000))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* 忽略 */ }
                yield break;
            }
            text = stdout.GetAwaiter().GetResult();
        }
        catch
        {
            yield break;
        }

        var line = text.Split('\n')
            .Select(l => l.Trim())
            .LastOrDefault(l => l.Length > 0);
        if (string.IsNullOrEmpty(line))
            yield break;

        foreach (var dir in line.Split(sep, StringSplitOptions.RemoveEmptyEntries))
            yield return dir;
    }
}
