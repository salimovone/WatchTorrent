using System.ComponentModel;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using WatchTorrent.Core.Localization;

namespace WatchTorrent.Desktop.Localization;

public sealed class TranslateExtension(string key) : MarkupExtension
{
    public string Key { get; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(LocalizedText.Value))
        {
            Source = new LocalizedText(Key),
            Mode = BindingMode.OneWay
        };

    private sealed class LocalizedText : INotifyPropertyChanged, ILocalized
    {
        private readonly string _key;

        public LocalizedText(string key)
        {
            _key = key;
            AppText.Register(this);
        }

        public string Value => AppText.Instance[_key];

        public event PropertyChangedEventHandler? PropertyChanged;

        void ILocalized.LanguageChanged() =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
    }
}
