using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using WatchTorrent.Core.Localization;
using WatchTorrent.Services;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

public partial class VoiceCallView : UserControl, ILocalized
{
    private VoiceCall? _call;

    public VoiceCallView()
    {
        InitializeComponent();
        AppText.Register(this);
    }

    internal void Bind(VoiceCall service)
    {
        if (_call != null) _call.Changed -= Render;
        _call = service;
        _call.Changed += Render;
        Render();
    }

    void ILocalized.LanguageChanged()
    {
        if (_call != null) Render();
    }

    private void Render()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Render);
            return;
        }
        if (_call == null) return;
        ConnectionState.Text = _call.Connected ? L.Get("Ulangan") : _call.Active ? L.Get("Ulanmoqda") : L.Get("Ulanmagan");
        Indicator.Fill = new SolidColorBrush(_call.Connected ? Color.Parse("#B6FF2E") : _call.Active ? Colors.Orange : Colors.Gray);
        StatusLabel.Text = _call.Status;
        Offer.IsVisible = Pick.IsVisible = !_call.Active && !_call.Pending;
        Accept.IsVisible = _call.Pending;
        Hangup.IsVisible = _call.Active || _call.Pending;
        Hangup.Content = _call.Connected ? L.Get("Suhbatni tugatish") : L.Get("Bekor qilish");
        Mic.IsVisible = _call.Connected;
        Mic.Content = _call.Microphone ? L.Get("Mikrofon · Yoqilgan") : L.Get("Mikrofon · O‘chiq");
    }

    private async void CreateOffer(object? sender, RoutedEventArgs e)
    {
        if (_call != null) await _call.StartAsync(false);
    }

    private async void AcceptOffer(object? sender, RoutedEventArgs e)
    {
        if (_call != null) await _call.StartAsync(true);
    }

    private void EndCall(object? sender, RoutedEventArgs e) => _call?.End();

    private async void ToggleMic(object? sender, RoutedEventArgs e)
    {
        if (_call == null) return;
        Mic.IsEnabled = false;
        try { await _call.ToggleMicrophoneAsync(); }
        finally { Mic.IsEnabled = true; }
    }

    private async void OpenLink(object? sender, RoutedEventArgs e)
    {
        if (_call == null || TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            var link = await DialogWindow.ShowPromptAsync(
                owner,
                L.Get("Taklif havolasi"),
                L.Get("Suhbatdoshingiz yuborgan havolani joylang."),
                L.Get("Ochish"),
                L.Get("Bekor qilish"),
                "https://…");
            if (!string.IsNullOrWhiteSpace(link)) await _call.ImportLinkAsync(link);
        }
        catch (Exception ex)
        {
            await DialogWindow.ShowAlertAsync(owner, L.Get("Ulanish"), ex.Message, L.Get("Yopish"));
        }
    }
}
