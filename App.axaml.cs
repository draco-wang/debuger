using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace LaunchDeck;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

            AppState.IsSmokeTest = Environment.GetCommandLineArgs()
                .Contains("--smoke", StringComparer.OrdinalIgnoreCase);

            // 首次运行：准备用户配置目录下的 LaunchDeck 文件夹
            // （有旧布局配置就由 Workspaces.Load 迁移过来，否则用程序目录里的模板种一份）
            AppConfig.EnsureConfigDir();

            var settings = AppSettings.Load();

            // 读取配置目录下全部工作区并激活上次选中的那个：
            // 之后 AppState.WorkspaceRoot 与 ServiceDef.All 即为当前工作区的值。
            Workspaces.Load();

            desktop.MainWindow = new MainWindow(settings);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
