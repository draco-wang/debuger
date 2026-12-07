# debuger

原生 macOS 多项目进程调试工作台。一个应用实例内可以配置多个项目，每个项目包含多条独立进程，所有项目的进程可同时运行。

debuger 不依赖外部 `*.debuger` 项目文件。应用启动后直接读取内部配置：

```text
~/Library/Application Support/debuger/config.json
```

## 功能

- 单实例、单主窗口管理全部项目与进程。
- 首次启动会把旧版 LaunchDeck 配置一次性迁移到 debuger 内部配置。
- 项目新增、删除、根目录设置，以及项目下的进程编辑。
- 每个进程独立启动、停止、重启并保留实时日志。
- 配置自动保存，支持 JSON 导入和导出。
- 支持相对工作目录、框架默认开发环境变量、端口残留清理和 Node 依赖安装。
- 退出时按设置结束子进程。

## 配置结构

```json
{
  "Format": "debuger",
  "Version": 6,
  "Settings": {
    "AutoScroll": true,
    "AutoStartOnOpen": false,
    "KillOnExit": true
  },
  "Projects": [
    {
      "Id": "example",
      "Name": "example",
      "Root": "/path/to/example",
      "Services": [
        {
          "Id": "example-api",
          "Title": "example api",
          "Framework": "dotnet",
          "WorkingDirectory": "/path/to/example/example.Api",
          "Command": "dotnet",
          "Arguments": "run",
          "Url": "http://localhost:8080",
          "AutoStart": true,
          "AutoInstall": true,
          "Ports": [8080, 8082]
        }
      ]
    }
  ]
}
```

相对项目根目录会按项目 `Root` 解析；相对进程工作目录会按所属项目根目录解析。

## 构建

```bash
# 编译到 dist/debuger.app
./build.sh

# 安装到 /Applications（安装前先退出当前同名 app）
./build.sh /Applications
```

## 诊断

```text
~/Library/Logs/debuger/launch.log
```
