using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace WatchTorrent.Desktop.Views;

internal static class DialogWindow
{
    public static async Task ShowAlertAsync(Window owner, string title, string message, string cancel)
    {
        var window = CreateBaseWindow(title, 440);
        var okButton = new Button { Content = cancel, Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right };
        okButton.Click += (_, _) => window.Close();

        window.Content = new Border
        {
            Padding = new Thickness(22),
            Child = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#D0D3D0")) },
                    okButton
                }
            }
        };

        await window.ShowDialog(owner);
    }

    public static async Task<string?> ShowActionSheetAsync(Window owner, string title, string cancel, string? destruction, params string[] buttons)
    {
        string? result = cancel;
        var window = CreateBaseWindow(title, 440);

        var buttonStack = new StackPanel { Spacing = 8 };
        foreach (var option in buttons)
        {
            if (string.IsNullOrEmpty(option)) continue;
            var btn = new Button { Content = option, Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            btn.Click += (_, _) => { result = option; window.Close(); };
            buttonStack.Children.Add(btn);
        }

        if (!string.IsNullOrEmpty(destruction))
        {
            var destBtn = new Button
            {
                Content = destruction,
                Background = new SolidColorBrush(Color.Parse("#3B1B1B")),
                Foreground = new SolidColorBrush(Color.Parse("#FF8D82")),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 10),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            destBtn.Click += (_, _) => { result = destruction; window.Close(); };
            buttonStack.Children.Add(destBtn);
        }

        var cancelBtn = new Button { Content = cancel, Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancelBtn.Click += (_, _) => { result = cancel; window.Close(); };
        buttonStack.Children.Add(cancelBtn);

        window.Content = new Border
        {
            Padding = new Thickness(22),
            Child = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    buttonStack
                }
            }
        };

        await window.ShowDialog(owner);
        return result;
    }

    public static async Task<string?> ShowPromptAsync(Window owner, string title, string message, string accept, string cancel, string watermark = "")
    {
        string? result = null;
        var window = CreateBaseWindow(title, 500);
        var input = new TextBox { Watermark = watermark };

        var cancelBtn = new Button { Content = cancel, Classes = { "ghost" } };
        cancelBtn.Click += (_, _) => window.Close();

        var acceptBtn = new Button { Content = accept, Classes = { "primary" } };
        acceptBtn.Click += (_, _) => { result = input.Text; window.Close(); };

        window.Content = new Border
        {
            Padding = new Thickness(22),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#A7AAA8")) },
                    input,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Children = { cancelBtn, acceptBtn }
                    }
                }
            }
        };

        await window.ShowDialog(owner);
        return result;
    }

    public static async Task<int> ShowSelectOptionAsync(Window owner, string title, IReadOnlyList<string> options, int selectedIndex)
    {
        int result = -1;
        var window = CreateBaseWindow(title, 380);
        var stack = new StackPanel { Spacing = 6 };

        for (int i = 0; i < options.Count; i++)
        {
            int idx = i;
            bool isSelected = i == selectedIndex;
            var btn = new Button
            {
                Content = isSelected ? $"✓  {options[i]}" : options[i],
                Classes = { isSelected ? "primary" : "ghost" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            btn.Click += (_, _) => { result = idx; window.Close(); };
            stack.Children.Add(btn);
        }

        window.Content = new Border
        {
            Padding = new Thickness(18),
            Child = new ScrollViewer
            {
                MaxHeight = 420,
                Content = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold },
                        stack
                    }
                }
            }
        };

        await window.ShowDialog(owner);
        return result;
    }

    private static Window CreateBaseWindow(string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        CanResize = false,
        Background = new SolidColorBrush(Color.Parse("#1B1D1F"))
    };
}
