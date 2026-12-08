using System.Collections;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Svg.Skia;
using WatchTorrent.Core.Localization;

namespace WatchTorrent.Desktop.Controls;

/// <summary>Select field from WatchTorrent 1.2.5: glass box, SemiBold label, chevron; opens <see cref="DropdownMenu"/>.</summary>
public sealed class Dropdown : Button, ILocalized
{
    public static readonly StyledProperty<IList?> ItemsSourceProperty =
        AvaloniaProperty.Register<Dropdown, IList?>(nameof(ItemsSource));

    public static readonly StyledProperty<object?> SelectedItemProperty =
        AvaloniaProperty.Register<Dropdown, object?>(nameof(SelectedItem), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<Dropdown, int>(nameof(SelectedIndex), -1, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string> DisplayMemberPathProperty =
        AvaloniaProperty.Register<Dropdown, string>(nameof(DisplayMemberPath), "Title");

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<Dropdown, string?>(nameof(Title));

    public static readonly StyledProperty<string?> TrailingIconProperty =
        AvaloniaProperty.Register<Dropdown, string?>(nameof(TrailingIcon));

    private readonly TextBlock _label = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
    };

    private readonly Avalonia.Svg.Skia.Svg _arrow = new(new Uri("avares://WatchTorrent/"))
    {
        Path = "avares://WatchTorrent/Assets/Images/ic_chevron_down.svg",
        Width = 20,
        Height = 20,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly Avalonia.Svg.Skia.Svg _trailing = new(new Uri("avares://WatchTorrent/"))
    {
        Width = 20,
        Height = 14,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };

    private INotifyPropertyChanged? _observedItem;
    private bool _syncing;
    private bool _open;

    protected override Type StyleKeyOverride => typeof(Button);

    public Dropdown()
    {
        Classes.Add("dropdown");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,20"), ColumnSpacing = 8 };
        grid.Children.Add(_label);
        Grid.SetColumn(_arrow, 1);
        grid.Children.Add(_arrow);
        Grid.SetColumn(_trailing, 1);
        grid.Children.Add(_trailing);
        Content = grid;
        AppText.Register(this);
    }

    public IList? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    public string DisplayMemberPath { get => GetValue(DisplayMemberPathProperty); set => SetValue(DisplayMemberPathProperty, value); }
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? TrailingIcon { get => GetValue(TrailingIconProperty); set => SetValue(TrailingIconProperty, value); }

    void ILocalized.LanguageChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty || change.Property == DisplayMemberPathProperty || change.Property == TitleProperty)
        {
            if (ItemsSource is { } items && SelectedIndex >= 0 && SelectedIndex < items.Count && SelectedItem == null)
            {
                SelectedItem = items[SelectedIndex];
            }
            else if (ItemsSource is { } list && SelectedItem != null && !_syncing)
            {
                _syncing = true;
                SelectedIndex = list.IndexOf(SelectedItem);
                _syncing = false;
            }
            Refresh();
        }
        else if (change.Property == SelectedItemProperty)
        {
            if (!_syncing)
            {
                _syncing = true;
                SelectedIndex = ItemsSource?.IndexOf(SelectedItem) ?? -1;
                _syncing = false;
            }
            Refresh();
        }
        else if (change.Property == SelectedIndexProperty)
        {
            if (!_syncing)
            {
                _syncing = true;
                var index = SelectedIndex;
                SelectedItem = ItemsSource is { } items && index >= 0 && index < items.Count ? items[index] : null;
                _syncing = false;
            }
            Refresh();
        }
        else if (change.Property == TrailingIconProperty)
        {
            var icon = TrailingIcon;
            var hasIcon = !string.IsNullOrWhiteSpace(icon);
            _trailing.Path = hasIcon ? IconPath(icon!) : null;
            _trailing.IsVisible = hasIcon;
            _arrow.IsVisible = !hasIcon;
        }
    }

    protected override async void OnClick()
    {
        base.OnClick();
        if (_open || ItemsSource is not { Count: > 0 } items) return;
        _open = true;
        try
        {
            var names = items.Cast<object?>().Select(TextOf).ToArray();
            var index = await DropdownMenu.ShowAsync(this, names, SelectedIndex);
            if (index >= 0 && index < items.Count) SelectedIndex = index;
        }
        finally
        {
            _open = false;
        }
    }

    internal static string IconPath(string icon)
    {
        if (icon.StartsWith("avares://", StringComparison.Ordinal)) return icon;
        var name = Path.GetFileNameWithoutExtension(icon);
        return $"avares://WatchTorrent/Assets/Images/{name}.svg";
    }

    private string TextOf(object? item)
    {
        if (item == null) return "";
        var property = item.GetType().GetProperty(DisplayMemberPath);
        return property?.GetValue(item)?.ToString() ?? item.ToString() ?? "";
    }

    private void Refresh()
    {
        if (_observedItem != null) _observedItem.PropertyChanged -= OnItemPropertyChanged;
        _observedItem = SelectedItem as INotifyPropertyChanged;
        if (_observedItem != null) _observedItem.PropertyChanged += OnItemPropertyChanged;
        _label.Text = SelectedItem != null ? TextOf(SelectedItem) : Title ?? "";
        ToolTip.SetTip(this, null);
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == DisplayMemberPath || string.IsNullOrEmpty(e.PropertyName))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        }
    }
}
