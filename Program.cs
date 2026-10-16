using Avalonia;

namespace LaunchDeck;

internal static class Program
{
    // 初始化代码。不要使用任何 Avalonia、第三方库或
    // 依赖于 SynchronizationContext 的代码，因为此时尚未初始化。
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // Avalonia 配置，请不要在这里写业务代码。
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
