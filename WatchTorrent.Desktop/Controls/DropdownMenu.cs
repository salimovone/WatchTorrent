using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace WatchTorrent.Desktop.Controls;

/// <summary>
/// Small anchored menu (WatchTorrent 1.2.5 DropdownMenu): glass panel, 48px rows, "✓" on the current row.
/// It opens under the anchor, right-aligned, and flips above when there is no room.
/// </summary>
public static class DropdownMenu
{
    private const double MinMenuWidth = 260;
    private const double MaxMenuHeight = 340;

    private static Flyout? _open;

    public static bool IsOpen => _open != null;

    public static bool Dismiss()
    {
        if (_open == null) return false;
        _open.Hide();
        return true;
    }

    public static Task<int> ShowAsync(Control anchor, IReadOnlyList<string> options, int selected = -1)
    {
        Dismiss();
        if (options.Count == 0) return Task.FromResult(-1);

        var completion = new TaskCompletionSource<int>();
        var result = -1;
        var rows = new StackPanel { Spacing = 2, Margin = new Thickness(6) };
        Flyout? flyout = null;

        for (var i = 0; i < options.Count; i++)
        {
            var index = i;
            var current = i == selected;
            var row = new Button
            {
                Content = new TextBlock
                {
                    Text = current ? $"✓  {options[i]}" : options[i],
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
            row.Classes.Add("menu-item");
            if (current) row.Classes.Add("selected");
            row.Click += (_, _) =>
            {
                result = index;
                flyout?.Hide();
            };
            rows.Children.Add(row);
        }

        var scroll = new ScrollViewer
        {
            Content = rows,
            MaxHeight = MaxMenuHeight - 2,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var width = Math.Max(anchor.Bounds.Width, MinMenuWidth);
        var panel = new Border
        {
            Width = width,
            Background = new SolidColorBrush(Color.Parse("#F216191D")),
            BorderBrush = new SolidColorBrush(Color.Parse("#28FFFFFF")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = scroll,
            BoxShadow = BoxShadows.Parse("0 6 16 0 #40000000"),
            Margin = new Thickness(0, 0, 0, 0),
        };
        panel.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                flyout?.Hide();
                e.Handled = true;
            }
        };

        flyout = new Flyout
        {
            Content = panel,
            Placement = PlacementMode.BottomEdgeAlignedRight,
            ShowMode = FlyoutShowMode.Standard,
            VerticalOffset = 6,
        };
        flyout.FlyoutPresenterClasses.Add("dropdown-menu");
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_open, flyout)) _open = null;
            completion.TrySetResult(result);
            anchor.Focus();
        };
        flyout.Opened += (_, _) =>
        {
            var focus = rows.Children[Math.Clamp(selected, 0, options.Count - 1)];
            focus.Focus(NavigationMethod.Directional);
            focus.BringIntoView();
        };

        _open = flyout;
        flyout.ShowAt(anchor);
        return completion.Task;
    }
}
