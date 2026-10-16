using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace LaunchDeck;

/// <summary>
/// 部署执行器：把服务项的「框架 + 部署配置」翻译成一段 bash 脚本并执行。
///
/// 不再内置任何具体项目（老版本里写死的项目目标表已移除）：
/// 部署方式由框架档案（<see cref="Frameworks"/>）给出默认值，服务项只覆盖需要偏离的部分。
/// 支持的方式见 <see cref="DeployKinds"/>：
///   容器类（dotnet / node / python / go / java）—— 本地按需构建 → 上传 → 远端 docker build/run；
///   静态站（staticSite）—— 本地构建 → 上传产物目录到远端目录；
///   自定义脚本（customScript）—— 直接执行服务项里写的脚本片段。
/// 依赖 bash / ssh / tar；远端主机取服务配置里的「主机」，留空则读环境变量 <c>DEPLOY_HOST</c>。
/// </summary>
internal static class DeployRunner
{
    /// <summary>部署时展示的标题（服务名）。</summary>
    public static string TitleOf(ServiceDef def) => string.IsNullOrWhiteSpace(def.Title) ? def.Id : def.Title;

    /// <summary>执行该服务的部署，逐行回调输出；返回退出码（失败为 -1）。</summary>
    /// <param name="def">服务定义。</param>
    /// <param name="root">该服务所属工作区的根目录（多工作区同时运行时不读全局当前工作区）。</param>
    /// <param name="onLine">逐行输出回调。</param>
    public static async Task<int> RunAsync(ServiceDef def, string root, Action<string> onLine)
    {
        var kind = def.DeployKind;

        if (string.Equals(kind, DeployKinds.None, StringComparison.OrdinalIgnoreCase))
        {
            onLine($"「{TitleOf(def)}」没有可用的部署方式：请在服务设置里选择部署方式，或换一个有默认可部署方式的框架。");
            return -1;
        }
        if (OperatingSystem.IsWindows())
        {
            onLine("部署基于 bash / ssh，Windows 下请改用 WSL 或直接在服务器执行。");
            return -1;
        }

        root = root?.Trim() ?? "";
        if (root.Length == 0 || !Directory.Exists(root))
        {
            onLine("未设置工作区根目录，无法部署：请先在主窗口填写「工作区根目录」。");
            return -1;
        }

        var projectDir = def.ResolveWorkDir(root);
        if (!Directory.Exists(projectDir))
        {
            onLine($"项目目录不存在，无法部署：{projectDir}");
            return -1;
        }

        var host = def.Deploy.Host?.Trim() ?? "";
        if (host.Length == 0 && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEPLOY_HOST")))
        {
            onLine("未配置部署主机：请在「服务设置 → 部署 → 主机」填写（如 root@1.2.3.4），或设置环境变量 DEPLOY_HOST。");
            return -1;
        }

        if (string.Equals(kind, DeployKinds.StaticSite, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(def.Deploy.Target))
        {
            onLine("静态站部署需要填写「远端目录」（如 /root/caddy/mysite）。");
            return -1;
        }
        if (string.Equals(kind, DeployKinds.CustomScript, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(def.Deploy.Script))
        {
            onLine("部署方式为自定义脚本，但脚本内容为空：请在「服务设置 → 部署 → 自定义脚本」里填写。");
            return -1;
        }

        var script = BuildScript(def, kind, root, projectDir, host);
        var scriptPath = Path.Combine(Path.GetTempPath(), $"launchdeck-deploy-{SafeFileName(def.DeployName)}.sh");

        try
        {
            File.WriteAllText(scriptPath, script);
            var psi = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(scriptPath);
            // 部署脚本会用到 ssh / docker / tar / dotnet / npm，注入完整 PATH。
            psi.Environment["PATH"] = ShellEnvironment.Path;

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Exception ex)
        {
            onLine($"部署失败：{ex.Message}");
            return -1;
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* 忽略清理失败 */ }
        }
    }

    // ---------- 脚本拼装 ----------

    private static string BuildScript(ServiceDef def, string kind, string root, string projectDir, string host)
    {
        var sb = new StringBuilder();

        // ---------- 变量区（全部从 C# 端注入，脚本里只读） ----------
        sb.AppendLine("set -euo pipefail");
        sb.AppendLine();
        // 主机：环境变量 DEPLOY_HOST 优先，其次用服务配置里填的（配置也留空则直接报错）
        sb.Append(host.Length > 0
            ? $"REMOTE_HOST=\"${{DEPLOY_HOST:-{host}}}\"\n"
            : "REMOTE_HOST=\"${DEPLOY_HOST:?未配置部署主机：请在服务设置→部署→主机填写，或设置 DEPLOY_HOST 环境变量}\"\n");
        sb.AppendLine($"ROOT_DIR={Quote(root)}");
        sb.AppendLine($"PROJECT_DIR={Quote(projectDir)}");
        sb.AppendLine($"APP_NAME={Quote(def.DeployName)}");
        sb.AppendLine($"APP_PORT={def.DeployPort}");
        sb.AppendLine($"REMOTE_ROOT={Quote(DefaultIfEmpty(def.Deploy.RemoteRoot, "/root/deploy"))}");
        sb.AppendLine($"BASE_IMAGE={Quote(BaseImageOf(def).Replace("{Project}", def.ProjectNameFor(root)))}");
        sb.AppendLine($"ENTRY={Quote(EntryOf(def, root))}");
        sb.AppendLine($"BUILD_CMD={Quote(BuildCommandOf(def))}");
        sb.AppendLine($"INSTALL_CMD={Quote(InstallCommandOf(def))}");
        sb.AppendLine($"OUTPUT_DIR={Quote(DefaultIfEmpty(OutputDirOf(def), "dist"))}");
        sb.AppendLine($"TARGET={Quote(def.Deploy.Target?.Trim() ?? "")}");
        sb.AppendLine($"EXTRA_CAPS={Quote(def.Deploy.ExtraCaps?.Trim() ?? "")}");
        sb.AppendLine($"EXTRA_ENV={Quote(def.Deploy.Env?.Trim() ?? "")}");
        sb.AppendLine("DEST=\"$REMOTE_ROOT/$APP_NAME\"");
        sb.AppendLine("LOG_DIR=\"/root/$APP_NAME\"");
        sb.AppendLine("RUNTIME_IMAGE=\"$BASE_IMAGE\"");
        sb.AppendLine();
        sb.AppendLine(CommonFunctions);
        sb.AppendLine();

        // ---------- 逐条环境变量拼成 -e 参数 ----------
        sb.AppendLine("""
ENV_ARGS=""
for kv in $EXTRA_ENV; do ENV_ARGS="$ENV_ARGS -e $kv"; done
PORT_ARGS=""
""");

        sb.AppendLine(BodyFor(def, kind));

        if (UsesContainer(kind))
        {
            sb.AppendLine(PutDockerfileFunction(def, kind, root));
            sb.AppendLine(ContainerTail);
        }

        sb.AppendLine($"log '完成：{TitleOf(def).Replace("'", "")}'");
        return sb.ToString();
    }

    /// <summary>各部署方式的主体流程。</summary>
    private static string BodyFor(ServiceDef def, string kind)
    {
        if (string.Equals(kind, DeployKinds.CustomScript, StringComparison.OrdinalIgnoreCase))
            return def.Deploy.Script;

        if (string.Equals(kind, DeployKinds.StaticSite, StringComparison.OrdinalIgnoreCase))
        {
            return """
log "构建 $APP_NAME …"
cd "$PROJECT_DIR"
rm -rf "$OUTPUT_DIR"
if [ -n "$INSTALL_CMD" ]; then log "安装依赖：$INSTALL_CMD"; eval "$INSTALL_CMD"; fi
if [ -n "$BUILD_CMD" ]; then log "构建：$BUILD_CMD"; eval "$BUILD_CMD"; fi
SRC="$PROJECT_DIR/$OUTPUT_DIR"
[ -d "$SRC" ] || die "构建产物不存在：$SRC"
[ -n "$TARGET" ] || die "未配置远端目录（部署 → 远端目录）"
upload_dir "$SRC" "$TARGET"
log "已发布：$APP_NAME -> $TARGET"
""";
        }

        if (string.Equals(kind, DeployKinds.DotNetContainer, StringComparison.OrdinalIgnoreCase))
        {
            return """
resolve_dotnet_sdk
OUT="/tmp/deploy/$APP_NAME"
log "构建 $APP_NAME …"
rm -rf "$OUT" && mkdir -p "$OUT"
PUBLISH_LOG="/tmp/deploy-publish-$APP_NAME.log"
if ! (cd "$PROJECT_DIR" && rm -rf bin obj && dotnet publish -c Release -r linux-x64 --no-self-contained -o "$OUT" >"$PUBLISH_LOG" 2>&1); then
  log "dotnet publish 失败（$APP_NAME），错误输出末尾："
  tail -40 "$PUBLISH_LOG" || true
  rm -f "$PUBLISH_LOG"
  exit 1
fi
rm -f "$PUBLISH_LOG"
[ -f "$OUT/$ENTRY" ] || die "构建产物缺少 $ENTRY（可修改部署配置里的「入口」）"
PORT_ARGS="-e ASPNETCORE_HTTP_PORTS=$APP_PORT -e PORT=$APP_PORT"
prepare_dest
upload_dir "$OUT" "$DEST"
""";
        }

        // 其余容器类：上传源码，远端多阶段构建
        return """
prepare_dest
upload_tree "$PROJECT_DIR" "$DEST"
""";
    }

    /// <summary>容器类部署的收尾：确定基础镜像 → 准备 Dockerfile → 远端 build & run。</summary>
    private const string ContainerTail = """
RUNTIME_IMAGE="$(resolve_image "$BASE_IMAGE")" || die "基础镜像拉取失败：$BASE_IMAGE（可修改部署配置里的「基础镜像」或检查远端网络）"
if [ -f "$PROJECT_DIR/Dockerfile" ]; then
  log "使用项目自带的 Dockerfile"
  upload_file "$PROJECT_DIR/Dockerfile" "$DEST/Dockerfile"
else
  put_dockerfile "$DEST"
fi
run_container
""";

    /// <summary>脚本公共函数区（远端探测、镜像拉取、上传、容器运行）。</summary>
    private const string CommonFunctions = """
log()  { printf '[deploy] %s\n' "$*"; }
die()  { printf '[deploy] %s\n' "$*" >&2; exit 1; }
remote() { ssh -o BatchMode=yes "$REMOTE_HOST" "$@"; }

# 项目为 net10.0 时必须用 .NET 10 SDK publish；PATH 里不是 10 时自动切到 ~/.dotnet
resolve_dotnet_sdk() {
  if ! dotnet --list-sdks >/dev/null 2>&1 || ! dotnet --list-sdks 2>/dev/null | grep -qE '^ *10\.'; then
    if [ -x "$HOME/.dotnet/dotnet" ] && "$HOME/.dotnet/dotnet" --list-sdks 2>/dev/null | grep -qE '^ *10\.'; then
      export PATH="$HOME/.dotnet:$PATH"
      export DOTNET_ROOT="$HOME/.dotnet"
      log "当前 dotnet 不支持 net10.0，已切换使用 $HOME/.dotnet 的 .NET 10 SDK：$(dotnet --list-sdks | head -1)"
    fi
  fi
}

pull_base_image() {
  local name="$1" attempts=0
  while [ "$attempts" -lt 3 ]; do
    if remote "docker pull '$name' >/dev/null 2>&1"; then return 0; fi
    attempts=$((attempts + 1))
    sleep 2
  done
  return 1
}

resolve_image() {
  local official="$1"
  if pull_base_image "$official"; then printf '%s' "$official"; return 0; fi
  local mirror="${official/mcr.microsoft.com/docker.m.daocloud.io/mcr.microsoft.com}"
  [ "$mirror" = "$official" ] && return 1
  printf '[deploy] 官方源拉取失败，改用镜像源：%s\n' "$mirror" >&2
  if pull_base_image "$mirror"; then printf '%s' "$mirror"; return 0; fi
  return 1
}

prepare_dest() {
  remote "rm -rf '$DEST' && mkdir -p '$DEST'"
}

upload_dir() {
  log "上传 $1 -> $2"
  tar -C "$1" --no-xattrs --no-mac-metadata -cf - . | remote "mkdir -p '$2' && tar -C '$2' -xf -"
}

# 上传源码（排除依赖与构建产物：镜像里会重新安装/构建）
upload_tree() {
  log "上传源码 $1 -> $2"
  tar -C "$1" --no-xattrs --no-mac-metadata \
    --exclude=./node_modules --exclude=./.git --exclude=./bin --exclude=./obj \
    --exclude=./dist --exclude=./build --exclude=./.next --exclude=./.output \
    --exclude=./target --exclude=./__pycache__ --exclude=./.venv --exclude=./venv \
    --exclude=./.DS_Store -cf - . | remote "mkdir -p '$2' && tar -C '$2' -xf -"
}

upload_file() {
  log "上传 $1 -> $2"
  cat "$1" | remote "cat > '$2'"
}

run_container() {
  log "远端构建镜像并重启容器 $APP_NAME …"
  remote "set -e; docker build -q --build-arg RUNTIME_IMAGE='$RUNTIME_IMAGE' -f '$DEST/Dockerfile' -t '$APP_NAME' '$DEST' >/dev/null; docker rm -f '$APP_NAME' >/dev/null 2>&1 || true; docker run -d --name '$APP_NAME' --network host --restart always $EXTRA_CAPS -e TZ=Asia/Shanghai $PORT_ARGS $ENV_ARGS -v '$LOG_DIR:/logs' '$APP_NAME' >/dev/null"
  log "完成：$APP_NAME（端口 $APP_PORT）"
}
""";

    /// <summary>按框架生成的 put_dockerfile 函数（heredoc 原文整段传到远端）。</summary>
    private static string PutDockerfileFunction(ServiceDef def, string kind, string root)
    {
        var sb = new StringBuilder();
        sb.AppendLine("put_dockerfile() {");
        sb.AppendLine("  log \"生成 Dockerfile -> $1/Dockerfile\"");
        sb.AppendLine("  remote \"cat > '$1/Dockerfile'\" <<'__HELPER_DOCKERFILE__'");
        sb.Append(GeneratedDockerfile(def, kind, root));
        sb.AppendLine("__HELPER_DOCKERFILE__");
        sb.AppendLine("}");
        return sb.ToString();
    }

    // ---------- 生成 Dockerfile ----------

    /// <summary>项目里没有 Dockerfile 时，按框架生成一份可直接构建的 Dockerfile。</summary>
    private static string GeneratedDockerfile(ServiceDef def, string kind, string root)
    {
        var image = BaseImageOf(def);
        var entry = EntryOf(def, root);
        var port = def.DeployPort;
        var build = BuildCommandOf(def);
        var install = InstallCommandOf(def);
        var sb = new StringBuilder();

        // 基础镜像写成 ARG：部署脚本用 --build-arg RUNTIME_IMAGE=… 传入（可能是镜像源回退后的地址）
        sb.AppendLine($"ARG RUNTIME_IMAGE={image}");

        switch (kind)
        {
            case DeployKinds.DotNetContainer:
                sb.AppendLine("FROM ${RUNTIME_IMAGE}");
                sb.AppendLine("WORKDIR /app");
                sb.AppendLine("COPY . /app");
                sb.AppendLine($"ENV ASPNETCORE_HTTP_PORTS={FallbackPort(port, 8080)}");
                sb.AppendLine($"ENV ASPNETCORE_URLS=http://+:{FallbackPort(port, 8080)}");
                AppendExpose(sb, port);
                sb.AppendLine($"ENTRYPOINT [\"dotnet\", \"{entry}\"]");
                break;

            case DeployKinds.NodeContainer:
                sb.AppendLine("FROM ${RUNTIME_IMAGE}");
                sb.AppendLine("WORKDIR /app");
                sb.AppendLine("COPY . /app");
                if (install.Length > 0)
                    sb.AppendLine($"RUN {install}");
                if (build.Length > 0)
                    sb.AppendLine($"RUN {build}");
                if (port > 0)
                    sb.AppendLine($"ENV PORT={port}");
                AppendExpose(sb, port);
                sb.AppendLine(entry.Length > 0 ? $"CMD [\"node\", \"{entry}\"]" : "CMD [\"npm\", \"start\"]");
                break;

            case DeployKinds.PythonContainer:
                sb.AppendLine("FROM ${RUNTIME_IMAGE}");
                sb.AppendLine("WORKDIR /app");
                sb.AppendLine("COPY . /app");
                if (install.Length > 0)
                    sb.AppendLine($"RUN {install}");
                AppendExpose(sb, port);
                sb.AppendLine(PythonCommand(entry, port));
                break;

            case DeployKinds.GoContainer:
                sb.AppendLine("FROM ${RUNTIME_IMAGE} AS build");
                sb.AppendLine("WORKDIR /src");
                sb.AppendLine("COPY . /src");
                sb.AppendLine("RUN CGO_ENABLED=0 go build -o /out/app .");
                sb.AppendLine("FROM alpine:3.20");
                sb.AppendLine("RUN apk add --no-cache ca-certificates");
                sb.AppendLine("WORKDIR /app");
                sb.AppendLine("COPY --from=build /out/app /app/app");
                AppendExpose(sb, port);
                sb.AppendLine("CMD [\"/app/app\"]");
                break;

            case DeployKinds.JavaContainer:
                sb.AppendLine("FROM maven:3.9-eclipse-temurin-21 AS build");
                sb.AppendLine("WORKDIR /src");
                sb.AppendLine("COPY . /src");
                sb.AppendLine("RUN mvn -q package -DskipTests");
                sb.AppendLine("FROM ${RUNTIME_IMAGE}");
                sb.AppendLine("WORKDIR /app");
                sb.AppendLine("COPY --from=build /src/target/*.jar /app/app.jar");
                AppendExpose(sb, port);
                sb.AppendLine("CMD [\"java\", \"-jar\", \"/app/app.jar\"]");
                break;

            default:
                sb.AppendLine("FROM ${RUNTIME_IMAGE}");
                sb.AppendLine("WORKDIR /app");
                sb.AppendLine("COPY . /app");
                AppendExpose(sb, port);
                sb.AppendLine("CMD [\"sh\", \"-c\", \"exec ./start.sh\"]");
                break;
        }

        return sb.ToString();
    }

    private static void AppendExpose(StringBuilder sb, int port)
    {
        if (port > 0)
            sb.AppendLine($"EXPOSE {port}");
    }

    private static int FallbackPort(int port, int fallback) => port > 0 ? port : fallback;

    private static string PythonCommand(string entry, int port)
    {
        if (entry.Contains(':'))
            return $"CMD [\"uvicorn\", \"{entry}\", \"--host\", \"0.0.0.0\", \"--port\", \"{FallbackPort(port, 8000)}\"]";
        return entry.Length > 0 ? $"CMD [\"python\", \"{entry}\"]" : "CMD [\"python\", \"-m\", \"app\"]";
    }

    // ---------- 取值解析：服务项显式值 → 框架默认值 ----------

    private static string BaseImageOf(ServiceDef def)
        => DefaultIfEmpty(def.Deploy.BaseImage, DefaultIfEmpty(def.Profile.BaseImage, "alpine:3.20"));

    private static string EntryOf(ServiceDef def, string root)
    {
        var entry = DefaultIfEmpty(def.Deploy.Entry, def.Profile.Entry);
        return entry.Replace("{Project}", def.ProjectNameFor(root));
    }

    private static string BuildCommandOf(ServiceDef def)
        => DefaultIfEmpty(def.Deploy.BuildCommand, def.Profile.BuildCommand);

    private static string OutputDirOf(ServiceDef def)
        => DefaultIfEmpty(def.Deploy.OutputDir, def.Profile.OutputDir);

    private static string InstallCommandOf(ServiceDef def)
    {
        var explicitCmd = def.Deploy.InstallCommand?.Trim() ?? "";
        if (explicitCmd.Length > 0)
            return explicitCmd;
        var profile = def.Profile;
        if (!string.IsNullOrWhiteSpace(profile.InstallCommand))
            return profile.InstallCommand.Trim();
        var pm = profile.PackageManager?.Trim() ?? "";
        if (pm.Length == 0 && profile.Frontend)
            pm = "npm";
        return pm.Length == 0 ? "" : $"{pm} install";
    }

    private static bool UsesContainer(string kind)
        => kind is DeployKinds.DotNetContainer or DeployKinds.NodeContainer
            or DeployKinds.PythonContainer or DeployKinds.GoContainer or DeployKinds.JavaContainer;

    private static string DefaultIfEmpty(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string SafeFileName(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '-');
        var result = sb.ToString().Trim('-');
        return result.Length == 0 ? "service" : result;
    }

    /// <summary>把一段文本安全地放进 shell 单引号里。</summary>
    private static string Quote(string? value)
        => "'" + (value ?? "").Replace("'", "'\\''") + "'";
}
