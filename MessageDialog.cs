using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LaunchDeck;

/// <summary>
/// Avalonia 没有内置 MessageBox，这里用一个小窗口实现确定 / 是否两种对话框。
/// </summary>
public static class MessageDialog
{
    public static Task<bool> ConfirmAsync(Window? owner, string text, string title,
        string yesText = "是", string noText = "否")
        => ShowCoreAsync(owner, text, title, new[] { (Label: yesText, Result: true), (Label: noText, Result: false) });

    public static Task ShowAsync(Window? owner, string text, string title = "提示", string okText = "确定")
        => ShowCoreAsync(owner, text, title, new[] { (Label: okText, Result: true) });

    private static Task<bool> ShowCoreAsync(Window? owner, string text, string title,
        (string Label, bool Result)[] buttons)
    {
        var tcs = new TaskCompletionSource<bool>();

        var window = new Window
        {
            Title = title,
            Width = 460,
            CanResize = false,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        var textBlock = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#E8EAED")),
            FontSize = 13,
            LineHeight = 20,
        };

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        foreach (var (label, result) in buttons)
        {
            var button = new Button
            {
                Content = label,
                MinWidth = 78,
                Height = 30,
                Padding = new Thickness(12, 0),
            };
            button.Click += (_, _) =>
            {
                tcs.TrySetResult(result);
                window.Close();
            };
            buttonRow.Children.Add(button);
        }

        var panel = new StackPanel
        {
            Margin = new Thickness(20, 16, 20, 14),
            Spacing = 14,
        };
        panel.Children.Add(textBlock);
        panel.Children.Add(buttonRow);
        window.Content = panel;

        window.Closed += (_, _) => tcs.TrySetResult(false);

        if (owner is { IsVisible: true })
            window.ShowDialog(owner);
        else
            window.Show();
        return tcs.Task;
    }
}
