using L = WatchTorrent.Core.Localization.AppText;
using System.Collections.ObjectModel;
using System.Diagnostics;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using WatchTorrent.Core;
using WatchTorrent.Platform;
using WatchTorrent.Services;

namespace WatchTorrent.ViewModels
{
    /// <summary>
    /// Film o'ynatish: torrentni tayyorlaydi (metadata, fayl tanlash), faylni diskdan yoki yuklanish davomida
    /// stream qilib VLC'ga beradi, to'xtagan joyni eslab qoladi va audio/subtitr/format sozlamalarini boshqaradi.
    /// </summary>
    public class PlayerViewModel : ObservableObject
    {
        private static readonly float[] Speeds = { 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f };

        // Format tugmasi shu tartibda aylantiradi; tanlov keyingi filmlar uchun ham eslab qolinadi.
        private static readonly string[] AspectModes = { L.Get("Asl o'lcham"), L.Get("Ekranni to'ldirish"), L.Get("Cho'zish"), "16:9", "4:3" };

        private const string AspectModeKey = "player.aspect_mode";
        private const string VolumeKey = "player.volume";

        // "Bosib turish" paytidagi tezlik (YouTube'dagi kabi).
        private const float HoldRate = 2f;

        // Saqlangan audio/subtitr tanlovi film ochilgandan keyin shuncha vaqt ichida qo'llanadi (tashqi subtitrlar kech qo'shiladi).
        private static readonly TimeSpan TrackRestoreWindow = TimeSpan.FromSeconds(60);

        // Subtitrlar torrentdan o'zimiz qo'shamiz (Subs/ papkasidagilari ham) — VLC'ning avtomatik qidiruvi takrorlaydi.
        private static readonly string[] BaseOptions = CreateBaseOptions();

        private static string[] CreateBaseOptions()
        {
            List<string> options =
            [
                "--no-sub-autodetect-file",
                "--audio-time-stretch",
                // Short overlapping grains avoid the default 50 ms tempo-filter
                // warm-up when leaving the unity-rate bypass path.
                "--scaletempo-stride=10",
                "--scaletempo-search=5",
                "--scaletempo-overlap=0.5"
            ];
            if (OperatingSystem.IsAndroid() && !OperatingSystem.IsAndroidVersionAtLeast(31)) options.Add("--aout=opensles");
            return options.ToArray();
        }

        // HDR videoni SDR'ga moslash (tone mapping): kadrlar VLC'ga xotira orqali keladi va OpenGL ES chiqishi ularni
        // libplacebo bilan SDR'ga o'giradi. Odatiy yo'lda (MediaCodec → SurfaceTexture) VLC rang ma'lumotini
        // qo'llamaydi va HDR video xira/kulrang chiqadi. Exynos MediaCodec bu rejimda ochilmaydi — VLC dasturiy
        // dekoderga o'tadi (1080p'da yaxshi, 4K'da og'ir bo'lishi mumkin).
        private static readonly string[] ToneMappingOptions = { "--vout=gles2,none", "--no-mediacodec-dr" };

        // HDR'ni HDR'da ko'rsatish: MediaCodec kadrlarni to'g'ridan-to'g'ri ekran sirtiga beradi (BT.2020 PQ) va HDR'ni
        // displey ko'rsatadi. Bu chiqish sahifadan video o'lchami tinglovchisi va subtitr sirtini talab qiladi
        // (DirectVideoOutput); Samsung'da qo'shimcha ravishda SamsungHdrMode yoqiladi.
        private static readonly string[] HdrOptions = { "--vout=android-opaque,none" };

        // Sarlavhasi hali yuklanmagan (stream) faylda HDR'ni aniqlash shuncha vaqt davomida qayta uriniladi.
        private static readonly TimeSpan HdrProbeWindow = TimeSpan.FromSeconds(60);

        // Android: LibVLC'ni har safar yaratib-yo'q qilish beqaror, shuning uchun har chiqish yo'li uchun bitta nusxa
        // qayta ishlatiladi (VideoOutput).
        private static LibVLC? _sharedLibVLC;
        private static LibVLC? _sharedToneMappingLibVLC;
        private static LibVLC? _sharedHdrLibVLC;
        private static LibVLC? _sharedSuperResolutionLibVLC;

        private readonly DownloadService _downloads;
        private readonly CancellationTokenSource _cancellation = new();
        private string? _magnet;
        private int? _invitedFileIndex;
        internal WatchSession? Session { get; set; }

        internal void SetSharedPause(bool pause)
        {
            if (_hasStartedPlaying && Player is { } player
                && player.State != (pause ? VLCState.Paused : VLCState.Playing))
                player.SetPause(pause);
        }
        internal void SetSharedTime(long time)
        {
            if (Player is { IsSeekable: true, Length: > 0 } player)
            {
                RequestSeek(player, Math.Clamp(time, 0, player.Length));
            }
        }
        internal void ApplyShared(long position, bool play)
        {
            if (!_hasStartedPlaying || Player == null) return;
            if (Math.Abs(Player.Time - position) > 120) SetSharedTime(position);
            SetSharedPause(!play);
        }

        // Rate-only changes must not seek or pause: both flush the decoder and its clock.
        internal void SetSharedRate(float rate) => SetPlaybackRate(rate);

        private bool SetPlaybackRate(float rate)
        {
            if (Player is not { } player || _isClosed) return false;
            if (_rateDispatcher == null || _rateDispatcherPlayer != player)
            {
                _rateDispatcher?.Dispose();
                _rateDispatcher = new PlaybackRateDispatcher(value => Player == player && !_isClosed && player.SetRate(value) == 0);
                _rateDispatcherPlayer = player;
            }
            _rateTransition ??= new PlaybackRateTransition(
                value => Player == player && !_isClosed && _rateDispatcher.Enqueue(value),
                player.Rate is > 0 and var current && float.IsFinite(current) ? current : 1f);
            var changed = _rateTransition.Set(rate);
            OnPropertyChanged(nameof(CurrentPlaybackRate));
            OnPropertyChanged(nameof(PlaybackRateText));
            return changed;
        }

        private static readonly double[] PipSpeedPresets = { 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0 };

        public double CurrentPlaybackRate => Math.Round(_rateTransition?.Target ?? Player?.Rate ?? 1.0, 2);

        public string PlaybackRateText => $"{CurrentPlaybackRate:0.##}×";

        public void ApplySpeed(double rate)
        {
            if (Player == null) return;
            var clamped = Math.Clamp(Math.Round(rate, 2), 0.25, 2.0);
            EndHoldSpeed();
            if (Session != null) Session.Command("rate", (long)Math.Round(clamped * 1000));
            else SetPlaybackRate((float)clamped);
        }

        public void CycleSpeed(int direction)
        {
            var current = CurrentPlaybackRate;
            const double epsilon = 0.01;
            int index = direction > 0
                ? Array.FindIndex(PipSpeedPresets, r => r > current + epsilon)
                : Array.FindLastIndex(PipSpeedPresets, r => r < current - epsilon);
            if (index < 0) index = direction > 0 ? 0 : PipSpeedPresets.Length - 1;
            ApplySpeed(PipSpeedPresets[index]);
        }
        private string? _infoHash;
        private DownloadItem? _item;
        private ITorrentManagerFile? _file;
        private int _fileIndex;
        private string _torrentTitle = string.Empty;
        private bool _watchOnly;
        private bool _isSwitching;
        private CancellationTokenSource? _fileCancellation;
        private Stream? _stream;
        private bool _streamRequested;
        private TorrentMediaServer? _input;
        private LibVLC? _libVLC;
        private bool _ownsLibVLC;
        private Media? _media;
        private bool _hasStartedPlaying;
        private bool _isSeeking;
        private long? _queuedStreamSeek;
        private long _streamSeekQueuedAt;
        private long? _streamSeekTarget;
        private bool _retriedStreamSeek;
        private bool _streamSeekWasBackward;
        private bool _isClosed;
        private long _lastResumeSaveAt;
        private PlaybackRateTransition? _rateTransition;
        private PlaybackRateDispatcher? _rateDispatcher;
        private LibVLCSharp.Shared.MediaPlayer? _rateDispatcherPlayer;
        private PlayerAudioOutput? _audioOutput;
        private long _lastPlaybackTime = -1;
        private long _lastProgressAt;
        private long _resumeMs;
        private int _aspectMode = Math.Clamp(AppHost.Current.Preferences.Get(AspectModeKey, 0), 0, AspectModes.Length - 1);
        private double _screenWidth;
        private double _screenHeight;
        private (uint Width, uint Height) _videoSize;
        private double _videoAspect = 16 / 9.0;
        private SavedTrack? _savedAudio;
        private SavedTrack? _savedSubtitle;
        private long _trackRestoreUntil;
        private float? _rateBeforeHold;
        private int? _suspendedVideoTrack;
        private VideoOutput _output;
        private DynamicRange _dynamicRange;
        private bool? _hdrOutputChoice;
        private long _hdrProbeUntil;
        private long _lastHdrProbeAt;
        private bool _isProbingHdr;
        private bool _pauseWhenStarted;
        private float _rateWhenStarted = 1;
        private double _volume = Math.Clamp(AppHost.Current.Preferences.Get(VolumeKey, 1.0), 0.0, 1.0);
        private bool _isMuted;

        private string _title = string.Empty;
        private string _statusText = L.Get("Tayyorlanmoqda…");
        private bool _isLoading = true;
        private bool _isBuffering;
        private string? _errorMessage;
        private bool _isPlaying;
        private double _positionSeconds;
        private double _durationSeconds = 1;
        private string _positionText = "0:00";
        private string _durationText = "0:00";
        private string _streamInfo = string.Empty;
        private double _bufferedFraction;
        private string? _resumeNotice;

        public PlayerViewModel(DownloadService downloads)
        {
            _downloads = downloads;
        }

        /// <summary>Film tugadi yoki foydalanuvchi faylni tanlamadi — sahifa yopilishi kerak.</summary>
        public event EventHandler? CloseRequested;

        /// <summary>
        /// HDR/SDR almashganda <see cref="Player"/> boshqasiga almashtiriladi: avval null (VideoView'dan ajratish),
        /// keyin yangisi (qayta ulash).
        /// </summary>
        public event EventHandler? PlayerChanged;

        public LibVLCSharp.Shared.MediaPlayer? Player { get; private set; }

        /// <summary>Video HDR (HDR10, HDR10+, HLG, Dolby Vision).</summary>
        public bool IsHdrVideo => _dynamicRange != DynamicRange.Sdr;

        /// <summary>HDR video hozir HDR'da (SDR'ga moslanmasdan) chiqarilyapti.</summary>
        public bool IsHdrOutput => IsHdrVideo && _output == VideoOutput.Hdr;

        /// <summary>HDR/SDR tugmasi faqat HDR videolarda va almashtirish mumkin bo'lgan qurilmada.</summary>
        public bool ShowHdrToggle => IsHdrVideo && AppHost.Current.CanSwitchHdr && ShowTransport;

        public string HdrToggleText => L.Get(IsHdrOutput ? "HDR" : "SDR");

        /// <summary>Video MediaCodec'dan to'g'ridan-to'g'ri ekranga chiqadi (HDR rejimi) — sahifa sirtni o'zi joylashtiradi.</summary>
        public bool IsDirectOutput => _output == VideoOutput.Hdr;

        /// <summary>Sahifa: video sirti tayyor bo'lishini kutish (HDR rejimida sirtlar qayta ulanadi).</summary>
        public Func<Task>? WaitForVideoSurface { get; set; }

        public string Title
        {
            get => _title;
            private set => SetProperty(ref _title, value);
        }

        public string StatusText
        {
            get => L.Get(_statusText);
            private set => SetProperty(ref _statusText, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    OnOverlayChanged();
                }
            }
        }

        public bool IsBuffering
        {
            get => _isBuffering;
            private set
            {
                if (SetProperty(ref _isBuffering, value))
                {
                    OnOverlayChanged();
                }
            }
        }

        public string? ErrorMessage
        {
            get => L.Get(_errorMessage);
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnOverlayChanged();
                }
            }
        }

        public bool HasError => ErrorMessage != null;

        public bool ShowSpinner => (IsLoading || IsBuffering) && !HasError;

        public bool ShowTransport => (!IsLoading || _streamSeekTarget != null) && !HasError;

        public bool IsPlaying
        {
            get => _isPlaying;
            private set
            {
                if (SetProperty(ref _isPlaying, value))
                {
                    OnPropertyChanged(nameof(PlayPauseIcon));
                }
            }
        }

        public string PlayPauseIcon => IsPlaying ? "ic_pause.png" : "ic_play.png";

        public double Volume
        {
            get => _volume;
            set
            {
                var clamped = Math.Clamp(value, 0, 1);
                if (SetProperty(ref _volume, clamped))
                {
                    AppHost.Current.Preferences.Set(VolumeKey, clamped);
                    if (clamped > 0 && _isMuted)
                    {
                        _isMuted = false;
                        OnPropertyChanged(nameof(IsMuted));
                    }

                    ApplyVolume();
                    OnPropertyChanged(nameof(EffectiveVolume));
                    OnPropertyChanged(nameof(VolumeIcon));
                }
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (SetProperty(ref _isMuted, value))
                {
                    ApplyVolume();
                    OnPropertyChanged(nameof(EffectiveVolume));
                    OnPropertyChanged(nameof(VolumeIcon));
                }
            }
        }

        public double EffectiveVolume
        {
            get => IsMuted ? 0 : Volume;
            set => Volume = value;
        }

        public string VolumeIcon => IsMuted || Volume <= 0 ? "ic_volume_off.png" : "ic_audio.png";

        public void AdjustVolume(double delta)
        {
            if (IsMuted && delta > 0)
            {
                IsMuted = false;
            }

            Volume = Math.Clamp(Volume + delta, 0, 1);
        }

        public void ToggleMute() => IsMuted = !IsMuted;

        private void ApplyVolume()
        {
            if (_audioOutput != null)
            {
                _audioOutput.Volume = (float)_volume;
                _audioOutput.Muted = _isMuted;
            }
            else if (Player != null)
            {
                Player.Mute = _isMuted;
                Player.Volume = (int)Math.Round(_volume * 100);
            }
        }

        public double PositionSeconds
        {
            get => _positionSeconds;
            private set
            {
                if (SetProperty(ref _positionSeconds, value))
                {
                    OnPropertyChanged(nameof(PlaybackFraction));
                }
            }
        }

        /// <summary>Slider uchun: Maximum Minimum'dan katta bo'lishi shart, shuning uchun kamida 1.</summary>
        public double DurationSeconds
        {
            get => _durationSeconds;
            private set
            {
                if (SetProperty(ref _durationSeconds, Math.Max(1, value)))
                {
                    OnPropertyChanged(nameof(PlaybackFraction));
                }
            }
        }

        public double PlaybackFraction => DurationSeconds > 0 ? Math.Clamp(PositionSeconds / DurationSeconds, 0, 1) : 0;

        public string PositionText
        {
            get => L.Get(_positionText);
            private set
            {
                if (SetProperty(ref _positionText, value))
                {
                    OnPropertyChanged(nameof(PipTimestamp));
                }
            }
        }

        public string DurationText
        {
            get => L.Get(_durationText);
            private set
            {
                if (SetProperty(ref _durationText, value))
                {
                    OnPropertyChanged(nameof(PipTimestamp));
                }
            }
        }

        public string PipTimestamp => $"{PositionText} / {DurationText}";

        /// <summary>Stream holati: tezlik, peerlar, faylning yuklangan qismi.</summary>
        public string StreamInfo
        {
            get => _streamInfo;
            private set
            {
                if (SetProperty(ref _streamInfo, value))
                {
                    OnPropertyChanged(nameof(HasStreamInfo));
                }
            }
        }

        public bool HasStreamInfo => StreamInfo.Length > 0;

        /// <summary>Hozirgi joydan keyin uzluksiz yuklangan qism (0..1) — slider ostidagi bufer chizig'i.</summary>
        public double BufferedFraction
        {
            get => _bufferedFraction;
            private set => SetProperty(ref _bufferedFraction, value);
        }

        public string? ResumeNotice
        {
            get => _resumeNotice;
            private set
            {
                if (SetProperty(ref _resumeNotice, value))
                {
                    OnPropertyChanged(nameof(HasResumeNotice));
                }
            }
        }

        public bool HasResumeNotice => ResumeNotice != null;

        /// <summary>Torrentdagi ko'rish mumkin bo'lgan fayllar (serial qismlari va h.k.).</summary>
        public ObservableCollection<PlaylistItem> Playlist { get; } = new();

        public bool HasPlaylist => Playlist.Count > 1;

        public bool HasNext => CurrentIndex >= 0 && CurrentIndex < Playlist.Count - 1;

        public string PlaylistHeader => L.Get(L.F("S047", Playlist.Count));

        private int CurrentIndex => Playlist.IndexOf(Playlist.FirstOrDefault(item => item.IsCurrent)!);

        private string LastFileKey => $"lastfile.{_item?.InfoHash}";

        private string ResumeKey => $"resume.{_item?.InfoHash}.{_fileIndex}";

        // Tanlangan audio/subtitr shu fayl uchun, hamda torrent uchun (serialning keyingi qismlarida ham shu til bo'lsin).
        private string AudioKey => $"audio.{_item?.InfoHash}.{_fileIndex}";

        private string TorrentAudioKey => $"audio.{_item?.InfoHash}";

        private string SubtitleKey => $"spu.{_item?.InfoHash}.{_fileIndex}";

        private string TorrentSubtitleKey => $"spu.{_item?.InfoHash}";

        private string ExternalSubtitleKey => $"subfile.{_item?.InfoHash}.{_fileIndex}";

        public void ApplyQueryAttributes(IDictionary<string, object> query)
        {
            _magnet = query.TryGetValue("Magnet", out var magnet) ? magnet as string : null;
            _invitedFileIndex = query.TryGetValue("FileIndex", out var index) ? index as int? : null;
            Session = query.TryGetValue("Session", out var session) ? session as WatchSession : null;
            Session?.Attach(this);
            _infoHash = query.TryGetValue("InfoHash", out var infoHash) ? infoHash as string : null;
            Title = _torrentTitle = query.TryGetValue("Title", out var title) ? title as string ?? string.Empty : string.Empty;
        }

        /// <summary>
        /// VLC dvigateli va player yaratiladi. <paramref name="platformOptions"/> — Windows'da VideoView swapchain
        /// parametrlari (ularsiz video ko'rinmaydi).
        /// </summary>
        public void CreatePlayer(string[] platformOptions)
        {
            LibVLCSharp.Shared.Core.Initialize();

            if (platformOptions.Length == 0)
            {
                _libVLC = GetSharedLibVLC(VideoOutput.Default);
            }
            else
            {
                // Windows: LibVLC aynan shu VideoView swapchain'i bilan yaratilishi shart.
                var options = BaseOptions.Concat(platformOptions);
                if (AppHost.Current.UseNvidiaSuperResolution)
                {
                    options = options.Append("--d3d11-upscale-mode=super");
                }
                _libVLC = new LibVLC(enableDebugLogs: false, options.ToArray());
                _ownsLibVLC = true;
            }

            Player = CreateMediaPlayer(_libVLC);
        }

        private static LibVLC GetSharedLibVLC(VideoOutput output)
        {
            return output switch
            {
                VideoOutput.ToneMapped => _sharedToneMappingLibVLC ??= new LibVLC(enableDebugLogs: false, BaseOptions.Concat(ToneMappingOptions).ToArray()),
                VideoOutput.Hdr => _sharedHdrLibVLC ??= new LibVLC(enableDebugLogs: false, BaseOptions.Concat(HdrOptions).ToArray()),
                // Desktop (Windows, D3D11 output): NVIDIA RTX Video Super Resolution, as in the MAUI WinUI build.
                _ when AppHost.Current.UseNvidiaSuperResolution => _sharedSuperResolutionLibVLC ??= new LibVLC(enableDebugLogs: false, BaseOptions.Append("--d3d11-upscale-mode=super").ToArray()),
                _ => _sharedLibVLC ??= new LibVLC(enableDebugLogs: false, BaseOptions)
            };
        }

        private LibVLCSharp.Shared.MediaPlayer CreateMediaPlayer(LibVLC libVLC)
        {
            // MediaPlayer hodisalariga (Playing, EndReached...) ataylab obuna bo'linmaydi: ular VLC'ning native
            // oqimlarida chaqiriladi va Android'da shu oqimlar tugayotganda libvlc JNI xatosi bilan ilovani yiqitadi
            // (LibVLCSharp #567). Holat o'rniga Tick() da Player.State orqali kuzatiladi.
            var player = new LibVLCSharp.Shared.MediaPlayer(libVLC)
            {
                EnableHardwareDecoding = true,
                EnableKeyInput = false,
                EnableMouseInput = false
            };
            if ((!OperatingSystem.IsAndroid() || OperatingSystem.IsAndroidVersionAtLeast(29))
                && AppHost.Current.CreatePcmDevice != null)
            {
                _audioOutput = new PlayerAudioOutput(player, libVLC);
            }
            ApplyVolume();
            return player;
        }

        public async Task StartAsync()
        {
            var token = _cancellation.Token;

            try
            {
                await _downloads.InitializeAsync();

                var created = false;
                _item = _infoHash != null ? _downloads.Find(_infoHash) : null;

                if (_item == null)
                {
                    if (_magnet == null)
                    {
                        throw new InvalidOperationException(L.Get("Torrent yuklamalar ro'yxatida topilmadi."));
                    }

                    // Ro'yxatda bor torrent ham shu yo'ldan o'tadi — magnet'dagi web-seed manzillari tiklanadi.
                    created = _downloads.FindByMagnet(_magnet) == null;
                    StatusText = L.Get("Torrent qo'shilmoqda…");
                    _item = await _downloads.AddAsync(_magnet, Title);
                }

                StatusText = L.Get("Torrent ma'lumoti olinmoqda…");
                await _downloads.WaitForMetadataAsync(_item, token);

                var playable = MediaFiles.GetPlayable(_item.Manager.Files);

                if (playable.Count == 0)
                {
                    throw new InvalidOperationException(L.Get("Bu torrentda video fayl yo'q."));
                }

                _watchOnly = created;

                var duplicateNames = playable
                    .GroupBy(file => Path.GetFileNameWithoutExtension(file.Path), StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() > 1)
                    .Select(group => group.Key)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < playable.Count; i++)
                {
                    var showFormat = duplicateNames.Contains(Path.GetFileNameWithoutExtension(playable[i].Path));
                    Playlist.Add(new PlaylistItem(i + 1, playable[i], showFormat));
                }

                OnPlaylistChanged();

                // Serialda oxirgi ko'rilgan qismdan, aks holda birinchisidan boshlanadi; boshqasini ro'yxatdan tanlash mumkin.
                var lastFile = _invitedFileIndex ?? AppHost.Current.Preferences.Get(LastFileKey, -1);
                var first = Playlist.FirstOrDefault(item => _item.Manager.Files.IndexOf(item.File) == lastFile) ?? Playlist[0];

                await PlayFileAsync(first);
            }
            catch (OperationCanceledException) when (_isClosed)
            {
            }
            catch (Exception ex)
            {
                if (!_isClosed)
                {
                    ErrorMessage = ex is InvalidOperationException ? ex.Message : Formatting.Error(ex);
                }
            }
        }

        /// <summary>Har ~0.5 soniyada sahifa taymeridan chaqiriladi.</summary>
        public void Tick()
        {
            if (_isClosed)
            {
                return;
            }

            UpdateStreamInfo();

            var player = Player;

            if (player == null)
            {
                return;
            }

            if (_audioOutput?.Error is { } audioError && !HasError) ShowError(audioError);

            UpdateDisplayModes();
            _ = RetryHdrProbeAsync();

            if (!_isSwitching)
            {
                HandlePlayerState(player.State);
                if (_rateBeforeHold != null && (HasError || _isClosed || player.State is VLCState.Stopped or VLCState.Ended or VLCState.Error))
                {
                    EndHoldSpeed();
                }
                if (!_isSwitching && !HasError) ApplyQueuedStreamSeek(player);
            }

            if (!_hasStartedPlaying || _isSwitching)
            {
                Session?.Tick(false);
                return;
            }

            RestoreTracks(player);

            var playbackTime = player.Time;
            if (playbackTime != _lastPlaybackTime)
            {
                _lastPlaybackTime = playbackTime;
                _lastProgressAt = Environment.TickCount64;
            }
            IsPlaying = Session?.WantsPlay ?? player.IsPlaying;
            // Read-ahead can wait while cached audio/video keeps playing. Let VLC
            // buffer naturally; never pause the decoder based on the read cursor.
            IsBuffering = player.State == VLCState.Buffering
                || _input?.IsWaiting == true && (_queuedStreamSeek != null
                    || (IsPlaying || _streamSeekTarget != null) && Environment.TickCount64 - _lastProgressAt > 1200);
            Session?.Tick(!IsBuffering && !IsLoading && !HasError && !_isSwitching);

            var length = player.Length;

            if (length > 0)
            {
                DurationSeconds = length / 1000.0;
                DurationText = FormatTime(length);
            }

            if (!_isSeeking)
            {
                var time = _queuedStreamSeek ?? _streamSeekTarget ?? Math.Max(0, player.Time);

                PositionSeconds = time / 1000.0;
                PositionText = FormatTime(time);
            }

            if (Environment.TickCount64 - _lastResumeSaveAt > 10_000)
            {
                SaveResumePosition();
            }
        }

        public void ShowError(Exception exception)
        {
            ErrorMessage = L.F("S137", exception.Message);
        }

        public void TogglePlay()
        {
            EndHoldSpeed();
            if (Session != null) { Session.Command(Session.WantsPlay ? "pause" : "play"); return; }
            var player = Player;

            if (player == null || !_hasStartedPlaying)
            {
                return;
            }

            if (player.IsPlaying)
            {
                player.SetPause(true);
            }
            else if (player.State == VLCState.Ended)
            {
                player.Stop();
                player.Play(_media!);
            }
            else
            {
                player.SetPause(false);
            }

            IsPlaying = !IsPlaying;
        }

        public void Pause()
        {
            EndHoldSpeed();
            if (Session != null) { Session.Command("pause"); return; }

            if (Player is { } player && _hasStartedPlaying)
            {
                player.SetPause(true);
                IsPlaying = false;
            }
        }

        public void Play()
        {
            EndHoldSpeed();
            if (Session != null) { Session.Command("play"); return; }

            var player = Player;
            if (player == null || !_hasStartedPlaying)
            {
                return;
            }

            if (player.State == VLCState.Ended)
            {
                player.Stop();
                player.Play(_media!);
            }
            else
            {
                player.SetPause(false);
            }

            IsPlaying = true;
        }

        /// <summary>
        /// Ilova fonga o'tdi: Android video sirtini (Surface) yo'q qiladi, VLC esa qaytib kelganda yangisiga o'zi ulanmaydi —
        /// video qora bo'lib qoladi. VLC'ning Android ilovasidagidek video treki vaqtincha o'chiriladi.
        /// </summary>
        public bool SuspendVideo()
        {
            if (Player is not { VideoTrack: not -1 } player || IsVideoSuspended)
            {
                return false;
            }

            _suspendedVideoTrack = player.VideoTrack;
            player.SetVideoTrack(-1);
            AppHost.Current.SetHdrActive(false);

            return true;
        }

        public bool IsVideoSuspended => _suspendedVideoTrack != null;

        /// <summary>Ilova qaytib ochildi: video treki yoqiladi va VLC yangi sirtga chiza boshlaydi.</summary>
        public void ResumeVideo()
        {
            if (_suspendedVideoTrack is not { } track || Player is not { } player)
            {
                return;
            }

            _suspendedVideoTrack = null;
            player.SetVideoTrack(track);

            // Yangi dekoder keyingi kalit kadrni kutadi (filmga qarab bir necha soniya qora ekran) — joyida seek qilinsa,
            // VLC oldingi kalit kadrdan boshlab darhol chizadi. NextFrame() ishlatilmaydi: yangi dekoder hali pauza
            // holatida bo'lmaydi va VLC assert bilan yiqiladi.
            if (player.IsSeekable)
            {
                player.Time = player.Time;
            }
        }

        public void BeginSeek()
        {
            _isSeeking = true;
        }

        public void PreviewSeek(double seconds)
        {
            PositionText = FormatTime((long)(seconds * 1000));
        }

        public void EndSeek(double seconds)
        {
            SeekTo(seconds);
            _isSeeking = false;
        }

        public void SeekBy(double seconds)
        {
            var position = (_queuedStreamSeek ?? _streamSeekTarget) is { } target ? target / 1000.0 : PositionSeconds;
            SeekTo(position + seconds);
        }

        public void SeekTo(double seconds)
        {
            if (_isClosed || HasError || Player is not { } player
                || (_streamSeekTarget == null && (!player.IsSeekable || !_hasStartedPlaying || _isSwitching)))
            {
                return;
            }

            seconds = Math.Clamp(seconds, 0, DurationSeconds);
            if (Session != null) { Session.Command("seek", (long)(seconds * 1000)); return; }

            RequestSeek(player, (long)(seconds * 1000));
            PositionSeconds = seconds;
            PositionText = FormatTime((long)(seconds * 1000));
        }

        private void RequestSeek(LibVLCSharp.Shared.MediaPlayer player, long time)
        {
            if (_stream != null)
            {
                // Coalesce taps during buffering. VLC maps the time to a byte range;
                // closing the current response on a forward seek can be read as EOF.
                if (_queuedStreamSeek == null) _streamSeekQueuedAt = Environment.TickCount64;
                _queuedStreamSeek = time;
                return;
            }

            player.Time = time;
            _lastPlaybackTime = -1;
        }

        private void ApplyQueuedStreamSeek(LibVLCSharp.Shared.MediaPlayer player)
        {
            if (_input is not { } input) return;

            var time = player.Time;
            // Prefetch can wait for a later piece while the cached target plays.
            // Clear the seek from the playback clock when it starts advancing.
            if (_streamSeekTarget is { } target && player.IsPlaying && time > target + 500)
            {
                _streamSeekTarget = null;
                _retriedStreamSeek = false;
            }

            if (_queuedStreamSeek is not { } queued)
            {
                // The old read may have stalled just after a rewind was queued
                // inside VLC. Retry from a fresh input if it still cannot run.
                if (_streamSeekWasBackward && input.IsWaiting && Environment.TickCount64 - _lastProgressAt > 1200)
                    TryRecoverStreamSeek();
                return;
            }
            bool backward = queued < (_streamSeekTarget ?? time);
            if (input.IsWaiting || !_hasStartedPlaying || !player.IsSeekable)
            {
                // Reopen immediately when the viewer backs out of a stalled
                // seek. The new input can read without the abandoned range.
                if ((backward && input.IsWaiting) || Environment.TickCount64 - _streamSeekQueuedAt >= 4000)
                    TryRecoverStreamSeek(allowNewRequest: true);
                return;
            }

            _queuedStreamSeek = null;
            _streamSeekTarget = queued;
            _retriedStreamSeek = false;
            _streamSeekWasBackward = backward;
            player.Time = queued;
        }

        public void RestartFromBeginning()
        {
            ResumeNotice = null;
            SeekTo(0);
        }

        public async Task ChooseAudioAsync()
        {
            if (Player == null)
            {
                return;
            }

            // -1 — "o'chirish"; filmda ovozsiz qolishning foydasi yo'q.
            var tracks = Player.AudioTrackDescription.Where(track => track.Id != -1).ToArray();

            if (tracks.Length == 0)
            {
                return;
            }

            var current = Player.AudioTrack;
            var index = await ChooseAsync(L.Get("Audio yo'lak"), tracks.Select(track => track.Name), Array.FindIndex(tracks, track => track.Id == current));

            if (index >= 0 && Player != null)
            {
                Player.SetAudioTrack(tracks[index].Id);

                // Foydalanuvchi o'zi tanladi — saqlangan tanlov endi ustiga yozilmasin.
                _savedAudio = null;
                SaveTrack(AudioKey, TorrentAudioKey, tracks[index].Id, tracks[index].Name);
            }
        }

        public async Task ChooseSubtitleAsync()
        {
            if (Player == null)
            {
                return;
            }

            var tracks = Player.SpuDescription;
            var current = Player.Spu;
            var options = tracks
                .Select(track => track.Id == -1 ? L.Instance["Off"] : track.Name)
                .Append(L.Instance["ChooseSubtitleFile"])
                .ToArray();
            var selected = Array.FindIndex(tracks, track => track.Id == current);
            var index = await ChooseAsync(L.Get("Subtitr"), options, selected);

            if (index < 0 || Player == null)
            {
                return;
            }

            if (index == tracks.Length)
            {
                await AddExternalSubtitleAsync();
                return;
            }

            Player.SetSpu(tracks[index].Id);

            _savedSubtitle = null;
            AppHost.Current.Preferences.Remove(ExternalSubtitleKey);
            SaveTrack(SubtitleKey, TorrentSubtitleKey, tracks[index].Id, tracks[index].Name);
        }

        private async Task AddExternalSubtitleAsync()
        {
            if (PickSubtitleFileAsync == null || Player == null)
            {
                return;
            }

            var path = await PickSubtitleFileAsync();
            if (string.IsNullOrWhiteSpace(path) || Player == null || _isClosed)
            {
                return;
            }

            var uri = new Uri(path).AbsoluteUri;
            if (!Player.AddSlave(MediaSlaveType.Subtitle, uri, select: true))
            {
                await AppHost.Current.AlertAsync(L.Get("Subtitr"), L.Instance["SubtitleLoadFailed"], "OK");
                return;
            }

            _savedSubtitle = null;
            AppHost.Current.Preferences.Set(ExternalSubtitleKey, path);
            StatusMessageRequested?.Invoke(this, Path.GetFileName(path));
        }

        /// <summary>Ekran formatini ro'yxatdagi keyingisiga almashtiradi va uning nomini qaytaradi.</summary>
        public string CycleAspectMode()
        {
            _aspectMode = (_aspectMode + 1) % AspectModes.Length;
            AppHost.Current.Preferences.Set(AspectModeKey, _aspectMode);

            ApplyAspectMode();

            return L.Get(AspectModes[_aspectMode]);
        }

        /// <summary>"To'ldirish" va "Cho'zish" ekran nisbatiga bog'liq — oyna o'lchami o'zgarganda qayta qo'llanadi.</summary>
        public void SetScreenSize(double width, double height)
        {
            _screenWidth = width;
            _screenHeight = height;

            ApplyAspectMode();
        }

        private void ApplyAspectMode()
        {
            if (Player == null || _screenWidth < 1 || _screenHeight < 1)
            {
                return;
            }

            var screen = $"{(int)_screenWidth}:{(int)_screenHeight}";

            (Player.CropGeometry, Player.AspectRatio) = _aspectMode switch
            {
                1 => (screen, null),
                2 => (null, screen),
                3 => (null, "16:9"),
                4 => (null, "4:3"),
                _ => ((string?)null, (string?)null)
            };
        }

        /// <summary>
        /// Video ekranda qanday nisbatda (eni / bo'yi) ko'rinadi — kichik oyna (PiP) shu shaklda ochiladi.
        /// Formatda 16:9 yoki 4:3 tanlangan bo'lsa o'sha; video hali ochilmagan bo'lsa 16:9.
        /// </summary>
        public double VideoAspectRatio
        {
            get
            {
                switch (_aspectMode)
                {
                    case 3:
                        return 16 / 9.0;
                    case 4:
                        return 4 / 3.0;
                }

                uint width = 0, height = 0;

                if (Player is not { } player || !player.Size(0, ref width, ref height) || width == 0 || height == 0)
                {
                    return _videoAspect;
                }

                // Treklar ro'yxati faqat video o'lchami o'zgarganda (yangi fayl) o'qiladi.
                if ((width, height) != _videoSize)
                {
                    _videoSize = (width, height);
                    _videoAspect = (double)width / height * GetSampleAspect(player);
                }

                return _videoAspect;
            }
        }

        /// <summary>Anamorf videolarda (masalan DVD) piksel kvadrat emas — ekrandagi nisbat kadr o'lchamidan farq qiladi.</summary>
        private double GetSampleAspect(LibVLCSharp.Shared.MediaPlayer player)
        {
            var videoTrack = player.VideoTrack;

            foreach (var track in _media?.Tracks ?? Array.Empty<MediaTrack>())
            {
                if (track.TrackType == TrackType.Video && track.Id == videoTrack && track.Data.Video is { SarNum: > 0, SarDen: > 0 } video)
                {
                    return (double)video.SarNum / video.SarDen;
                }
            }

            return 1;
        }

        public async Task ChooseSpeedAsync()
        {
            if (Player == null)
            {
                return;
            }

            EndHoldSpeed();
            var current = _rateTransition?.Target ?? Player.Rate;
            var index = await ChooseAsync(L.Get("Tezlik"), Speeds.Select(speed => $"{speed:0.##}×"), Array.FindIndex(Speeds, speed => Math.Abs(speed - current) < 0.01));

            if (index >= 0)
            {
                if (Session != null) Session.Command("rate", (long)(Speeds[index] * 1000));
                else SetPlaybackRate(Speeds[index]);
            }
        }

        /// <summary>Ekran bosib turilganda film vaqtincha 2x tezlikda o'ynaydi (faqat o'ynayotgan bo'lsa).</summary>
        public bool BeginHoldSpeed()
        {
            if (Player is not { IsPlaying: true } player || !_hasStartedPlaying || !IsPlaying
                || IsLoading || IsBuffering || _isSwitching || _isClosed || _rateBeforeHold != null)
            {
                return false;
            }

            var baseline = Session?.PlaybackRate ?? _rateTransition?.Target ?? player.Rate;
            _rateBeforeHold = baseline > 0 && float.IsFinite(baseline) ? baseline : 1f;
            if (Session != null) Session.Command("rate", (long)(HoldRate * 1000));
            else if (!SetPlaybackRate(HoldRate))
            {
                _rateBeforeHold = null;
                return false;
            }

            return true;
        }

        /// <summary>Barmoq qo'yib yuborildi — oldingi tezlik qaytadi.</summary>
        public void EndHoldSpeed()
        {
            if (_rateBeforeHold is { } rate)
            {
                _rateBeforeHold = null;
                if (Session != null) Session.Command("rate", (long)(rate * 1000));
                else SetPlaybackRate(rate);
            }
        }

        /// <summary>Player'dan chiqmasdan boshqa faylga (masalan serialning keyingi qismiga) o'tadi.</summary>
        public Task SwitchToAsync(PlaylistItem entry)
        {
            if (Session == null) return SwitchFileAsync(entry);
            if (!entry.IsCurrent) Session.Command("file", Playlist.IndexOf(entry));
            return Task.CompletedTask;
        }
        internal Task SwitchSharedFileAsync(int index) => SwitchFileAsync(Playlist[index]);
        private async Task SwitchFileAsync(PlaylistItem entry)
        {
            if (_isClosed || _isSwitching || entry.IsCurrent)
            {
                return;
            }

            _isSwitching = true;
            EndHoldSpeed();
            _rateTransition?.Cancel();

            try
            {
                SaveResumePosition();
                _fileCancellation?.Cancel();
                _input?.Cancel();

                if (Player is { } player)
                {
                    _audioOutput?.Cancel();
                    await Task.Run(player.Stop);
                }

                _media?.Dispose();
                _media = null;
                _input?.Dispose();
                _input = null;

                // Player bitta torrentda bitta faol stream bilan ishlaydi — yangisidan oldin eskisi yopiladi.
                _stream?.Dispose();
                _stream = null;

                ResetPlaybackState();
                await PlayFileAsync(entry);
            }
            catch (OperationCanceledException) when (_isClosed)
            {
            }
            catch (Exception ex)
            {
                if (!_isClosed)
                {
                    ErrorMessage = ex is InvalidOperationException ? ex.Message : Formatting.Error(ex);
                }
            }
            finally
            {
                _isSwitching = false;
            }
        }

        public Task PlayNextAsync()
        {
            return HasNext ? SwitchToAsync(Playlist[CurrentIndex + 1]) : Task.CompletedTask;
        }

        /// <summary>Ro'yxat ochiq turganda yuklanish foizlarini yangilaydi.</summary>
        public void RefreshPlaylist()
        {
            foreach (var item in Playlist)
            {
                item.Refresh();
            }
        }

        /// <summary>VLC to'xtatiladi (video sirtidan ajratishdan oldin chaqiriladi).</summary>
        public async Task StopPlaybackAsync()
        {
            if (_isClosed)
            {
                return;
            }

            EndHoldSpeed();
            _isClosed = true;
            _rateTransition?.Cancel();
            _rateDispatcher?.Cancel();

            AppHost.Current.SetHdrActive(false);
            SaveResumePosition();
            _fileCancellation?.Cancel();
            _cancellation.Cancel();
            _input?.Cancel();
            _audioOutput?.Cancel();

            var player = Player;

            if (player != null)
            {
                // Stop() VLC oqimlari tugashini kutadi — UI oqimini bloklamaslik uchun fonda.
                await Task.Run(player.Stop);
            }

            _media?.Dispose();
            _media = null;
        }

        /// <summary>VideoView'dan ajratilgandan keyin chaqiriladi.</summary>
        public void DisposePlayer()
        {
            _rateTransition?.Cancel();
            _rateTransition = null;
            _rateDispatcher?.Dispose();
            _rateDispatcher = null;
            _rateDispatcherPlayer = null;
            _audioOutput?.Dispose();
            _audioOutput = null;
            Player?.Dispose();
            Player = null;

            if (_ownsLibVLC)
            {
                _libVLC?.Dispose();
            }

            _libVLC = null;
        }

        /// <summary>Stream yopiladi va torrent tez yuklab olish rejimiga qaytariladi.</summary>
        public async Task ReleaseTorrentAsync()
        {
            try
            {
                if (_item != null && _streamRequested)
                {
                    _streamRequested = false;
                    await _downloads.CloseStreamAsync(_item, _stream);
                }

                _input?.Dispose();
                _input = null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Player] Torrent bo'shatilmadi: {ex}");
            }
        }

        /// <summary>Faylni o'ynatadi: to'liq yuklangan bo'lsa diskdan, aks holda yuklanish davomida stream qilib.</summary>
        private async Task PlayFileAsync(PlaylistItem entry)
        {
            var file = entry.File;

            _fileCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token);

            // Buferlanayotganda boshqa faylga o'tilsa yoki player yopilsa, shu fayl bo'yicha kutish bekor bo'ladi.
            var token = _fileCancellation.Token;

            _file = file;
            _fileIndex = _item!.Manager.Files.IndexOf(file);

            foreach (var item in Playlist)
            {
                item.IsCurrent = item == entry;
            }

            OnPropertyChanged(nameof(HasNext));

            Title = HasPlaylist ? entry.Title : _torrentTitle;
            AppHost.Current.Preferences.Set(LastFileKey, _fileIndex);

            _dynamicRange = DynamicRange.Sdr;
            _hdrOutputChoice = null;
            _hdrProbeUntil = Environment.TickCount64 + (long)HdrProbeWindow.TotalMilliseconds;
            OnHdrChanged();

            // To'liq yuklangan fayl to'g'ridan-to'g'ri diskdan o'ynatiladi — eng tez va silliq yo'l (StartMedia).
            if (!file.BitField.AllTrue || !File.Exists(file.FullPath))
            {
                StatusText = L.Get("Buferlanmoqda…");
                _streamRequested = true;

                Stream stream;

                try
                {
                    stream = await _downloads.OpenStreamAsync(_item, file, onlyThisFile: _watchOnly, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }

                if (token.IsCancellationRequested)
                {
                    stream.Dispose();

                    return;
                }

                _stream = stream;
            }

            // HDR video SDR'ga moslanishi kerak bo'lsa boshqa chiqish yo'li bilan ochiladi. Stream'da sarlavha odatda
            // prebuffer bilan yuklangan bo'ladi; bo'lmasa video o'ynay boshlagach aniqlanib, kerak bo'lsa qayta ochiladi.
            await DetectDynamicRangeAsync();

            if (token.IsCancellationRequested)
            {
                return;
            }

            UseOutput(RequiredOutput);

            if (WaitForVideoSurface != null)
            {
                await WaitForVideoSurface();
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            // To'xtagan joydan davom: VLC media'ni o'sha joydan ochadi (0 dan o'ynab, keyin seek qilmaydi —
            // stream'da bu yuklanmagan joyga ikki marta sakrash va ba'zan seek'ning yo'qolishiga olib kelardi).
            _resumeMs = AppHost.Current.Preferences.Get(ResumeKey, 0L);
            _savedAudio = SavedTrack.Load(AudioKey, sameFile: true) ?? SavedTrack.Load(TorrentAudioKey, sameFile: false);
            _savedSubtitle = SavedTrack.Load(SubtitleKey, sameFile: true) ?? SavedTrack.Load(TorrentSubtitleKey, sameFile: false);

            StartMedia(_resumeMs);
        }

        /// <summary>Joriy faylni VLC'da ochadi: stream ochilgan bo'lsa undan, aks holda diskdan.</summary>
        private void StartMedia(long startMs)
        {
            if (_audioOutput?.IsClosed == true)
            {
                _audioOutput.Dispose();
                _audioOutput = new PlayerAudioOutput(Player!, _libVLC!);
                ApplyVolume();
            }
            if (_stream == null)
            {
                _media = new Media(_libVLC!, _file!.FullPath, FromType.FromPath);
            }
            else
            {
                _input = new TorrentMediaServer(_stream);
                _media = new Media(_libVLC!, _input.Url, FromType.FromLocation);
                _media.AddOption(":network-caching=300");
            }

            if (startMs > 0)
            {
                _media.AddOption($":start-time={(startMs / 1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }

            StatusText = L.Get("Ochilmoqda…");
            if (Session != null) _media.AddOption(":start-paused");
            Player!.Play(_media);
        }

        /// <summary>Joriy video uchun kerakli chiqish yo'li (HDR videoda — tanlov yoki sozlamaga qarab).</summary>
        private VideoOutput RequiredOutput => !IsHdrVideo || !AppHost.Current.CanSwitchHdr ? VideoOutput.Default
            : _hdrOutputChoice ?? AppHost.Current.PreferHdrOutput ? VideoOutput.Hdr
            : VideoOutput.ToneMapped;

        /// <summary>HDR videoni HDR yoki SDR'da ko'rsatish (player'dagi tugma). OSD uchun yangi holat nomini qaytaradi.</summary>
        public async Task<string> ToggleHdrAsync()
        {
            _hdrOutputChoice = !IsHdrOutput;
            await ReopenAsync();

            var label = HdrProbe.GetLabel(_dynamicRange);

            return IsHdrOutput ? L.F("HdrMode", label) : $"{label} → SDR";
        }

        /// <summary>
        /// Fayl HDR ekanini sarlavhasidan aniqlaydi. Kerakli qism hali yuklanmagan bo'lsa false — Tick'da
        /// <see cref="HdrProbeWindow"/> davomida qayta uriniladi.
        /// </summary>
        private async Task<bool> DetectDynamicRangeAsync()
        {
            if (_file is not { } file || _item?.Manager is not { Torrent: not null } manager)
            {
                return false;
            }

            _isProbingHdr = true;

            try
            {
                Func<long, long, bool>? isAvailable = file.BitField.AllTrue ? null : (offset, length) => IsDownloaded(manager, file, offset, length);
                var range = await Task.Run(() => HdrProbe.Detect(file.FullPath, isAvailable));

                if (range is not { } value || file != _file)
                {
                    return false;
                }

                _hdrProbeUntil = 0;
                _dynamicRange = value;
                OnHdrChanged();

                return true;
            }
            finally
            {
                _isProbingHdr = false;
                _lastHdrProbeAt = Environment.TickCount64;
            }
        }

        /// <summary>Stream boshlanganda sarlavha hali yuklanmagan bo'lsa — HDR keyinroq aniqlanadi va kerak bo'lsa qayta ochiladi.</summary>
        private async Task RetryHdrProbeAsync()
        {
            var now = Environment.TickCount64;

            if (_hdrProbeUntil == 0 || _isProbingHdr || _isSwitching || !_hasStartedPlaying || now - _lastHdrProbeAt < 2000)
            {
                return;
            }

            if (now > _hdrProbeUntil)
            {
                _hdrProbeUntil = 0;

                return;
            }

            if (await DetectDynamicRangeAsync() && RequiredOutput != _output)
            {
                await ReopenAsync();
            }
        }

        private static bool IsDownloaded(TorrentManager manager, ITorrentManagerFile file, long offset, long length)
        {
            var pieceLength = manager.Torrent!.PieceLength;
            var first = (int)((file.OffsetInTorrent + offset) / pieceLength);
            var last = (int)((file.OffsetInTorrent + offset + length - 1) / pieceLength);

            return manager.Bitfield.FirstFalse(first, last) < 0;
        }

        /// <summary>
        /// Player'ni kerakli chiqish yo'lidagi LibVLC nusxasiga almashtiradi (<see cref="VideoOutput"/>).
        /// Faqat Android'da va video ochilmagan (to'xtatilgan) paytda.
        /// </summary>
        private void UseOutput(VideoOutput output)
        {
            if (_ownsLibVLC || output == _output || Player is not { } old)
            {
                return;
            }

            _rateWhenStarted = _rateBeforeHold ?? _rateTransition?.Target ?? old.Rate;
            _rateTransition?.Cancel();
            _rateTransition = null;
            _rateDispatcher?.Dispose();
            _rateDispatcher = null;
            _rateDispatcherPlayer = null;
            _rateBeforeHold = null;

            // Avval VideoView'dan ajratiladi, keyin yo'q qilinadi.
            Player = null;
            PlayerChanged?.Invoke(this, EventArgs.Empty);
            _audioOutput?.Dispose();
            _audioOutput = null;
            old.Dispose();

            _libVLC = GetSharedLibVLC(output);
            _output = output;
            Player = CreateMediaPlayer(_libVLC);
            PlayerChanged?.Invoke(this, EventArgs.Empty);
            OnHdrChanged();
        }

        /// <summary>Joriy faylni boshqa chiqish yo'li (HDR/SDR) bilan, to'xtagan joyidan qayta ochadi.</summary>
        private async Task ReopenAsync(long? streamSeek = null)
        {
            var output = RequiredOutput;

            if (_isClosed || _isSwitching || (streamSeek == null && output == _output) || Player is not { } player || _file == null)
            {
                OnHdrChanged();

                return;
            }

            _isSwitching = true;

            try
            {
                var startMs = streamSeek ?? (_hasStartedPlaying ? Math.Max(0, player.Time) : _resumeMs);
                _pauseWhenStarted = streamSeek != null
                    ? !(Session?.WantsPlay ?? (player.State != VLCState.Paused))
                    : _hasStartedPlaying && !IsPlaying;
                _queuedStreamSeek = null;
                if (streamSeek == null) _streamSeekTarget = null;
                RememberCurrentTracks(player);

                var stoppedInput = _input?.StopAsync() ?? Task.CompletedTask;
                _audioOutput?.Cancel();
                await Task.WhenAll(Task.Run(player.Stop), stoppedInput);

                if (_isClosed)
                {
                    return;
                }

                _media?.Dispose();
                _media = null;
                _input?.Dispose();
                _input = null;

                _hasStartedPlaying = false;
                _lastPlaybackTime = -1;

                _resumeMs = 0;
                ResumeNotice = null;
                IsBuffering = false;
                IsLoading = true;

                UseOutput(output);

                if (WaitForVideoSurface != null)
                {
                    await WaitForVideoSurface();
                }

                if (_isClosed)
                {
                    return;
                }

                // The slider stays live while we stop and reopen the stream.
                if (streamSeek != null && _queuedStreamSeek is { } latest)
                {
                    startMs = latest;
                    _streamSeekTarget = latest;
                    _queuedStreamSeek = null;
                }

                StartMedia(startMs);
            }
            catch (Exception ex) when (!_isClosed)
            {
                ErrorMessage = Formatting.Error(ex);
            }
            finally
            {
                _isSwitching = false;
            }
        }

        /// <summary>Qayta ochilganda hozirgi audio/subtitr tanlovi saqlanib qoladi.</summary>
        private void RememberCurrentTracks(LibVLCSharp.Shared.MediaPlayer player)
        {
            var audio = player.AudioTrack;
            var spu = player.Spu;

            if (player.AudioTrackDescription.FirstOrDefault(track => track.Id == audio) is { Name: { } audioName })
            {
                _savedAudio = new SavedTrack(audio, audioName, SameFile: true);
            }

            if (player.SpuDescription.FirstOrDefault(track => track.Id == spu) is { Name: { } spuName })
            {
                _savedSubtitle = new SavedTrack(spu, spuName, SameFile: true);
            }
        }

        /// <summary>
        /// Samsung HDR rejimi — HDR video HDR'da ekranda ko'rinib turganda. Kichik oynada (PiP) yoqilmaydi: yorqinlik
        /// butun ekranga ta'sir qiladi.
        /// </summary>
        private void UpdateDisplayModes()
        {
            AppHost.Current.SetHdrActive(_hasStartedPlaying && !_isClosed && IsHdrOutput && !IsVideoSuspended && !AppHost.Current.IsPictureInPictureActive);
        }

        private void OnHdrChanged()
        {
            OnPropertyChanged(nameof(IsHdrVideo));
            OnPropertyChanged(nameof(IsHdrOutput));
            OnPropertyChanged(nameof(ShowHdrToggle));
            OnPropertyChanged(nameof(HdrToggleText));
        }

        private void ResetPlaybackState()
        {
            _hasStartedPlaying = false;
            _rateTransition?.Cancel();
            _rateTransition = null;
            _rateDispatcher?.Dispose();
            _rateDispatcher = null;
            _rateDispatcherPlayer = null;
            _lastPlaybackTime = -1;
            _queuedStreamSeek = null;
            _streamSeekTarget = null;
            _retriedStreamSeek = false;
            _streamSeekWasBackward = false;
            _resumeMs = 0;

            ResumeNotice = null;
            ErrorMessage = null;
            IsBuffering = false;
            IsPlaying = false;
            IsLoading = true;
            StatusText = L.Get("Ochilmoqda…");
            PositionSeconds = 0;
            DurationSeconds = 1;
            PositionText = "0:00";
            DurationText = "0:00";
            BufferedFraction = 0;
        }

        private void OnPlaylistChanged()
        {
            OnPropertyChanged(nameof(HasPlaylist));
            OnPropertyChanged(nameof(HasNext));
            OnPropertyChanged(nameof(PlaylistHeader));
        }

        private void HandlePlayerState(VLCState state)
        {
            switch (state)
            {
                case VLCState.Playing when !_hasStartedPlaying:
                case VLCState.Paused when !_hasStartedPlaying && Session != null:
                    OnPlaying();
                    break;
                case VLCState.Error when !HasError:
                    if (TryRecoverStreamSeek()) break;
                    ErrorMessage = L.Get("Videoni o'ynatib bo'lmadi: fayl buzilgan yoki format qo'llab-quvvatlanmaydi.");
                    break;
                case VLCState.Ended when _hasStartedPlaying && !HasError:
                    OnEndReached();
                    break;
            }
        }

        private void OnPlaying()
        {
            if (_hasStartedPlaying || _isClosed)
            {
                return;
            }

            _hasStartedPlaying = true;
            if (Session != null) Player?.SetPause(true);
            _trackRestoreUntil = Environment.TickCount64 + (long)TrackRestoreWindow.TotalMilliseconds;
            IsLoading = false;

            ApplyAspectMode();

            // HDR/SDR almashganda (yangi player) oldingi holat qaytariladi.
            if (_pauseWhenStarted)
            {
                _pauseWhenStarted = false;
                Player?.SetPause(true);
            }

            if (Math.Abs(_rateWhenStarted - 1) > 0.01)
            {
                SetPlaybackRate(_rateWhenStarted);
            }

            _rateWhenStarted = 1;

            if (_resumeMs > 0)
            {
                ResumeNotice = L.F("S267", FormatTime(_resumeMs));
                _ = HideResumeNoticeAsync();
            }

            _ = LoadExternalSubtitlesAsync(_fileCancellation?.Token ?? _cancellation.Token);
        }

        private void OnEndReached()
        {
            if (_isClosed || !_hasStartedPlaying)
            {
                return;
            }

            if (_input != null && _file?.BitField.AllTrue == false && DurationSeconds > 1
                && _lastPlaybackTime < (DurationSeconds - 2) * 1000)
            {
                if (!TryRecoverStreamSeek()) ErrorMessage = L.Instance["StreamEndedEarly"];
                return;
            }

            AppHost.Current.Preferences.Remove(ResumeKey);
            if (Session is { Host: false }) return;

            // Serial: qism tugagach keyingisi o'zi boshlanadi.
            if (HasNext)
            {
                _ = PlayNextAsync();

                return;
            }

            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private bool TryRecoverStreamSeek(bool allowNewRequest = false)
        {
            if (_input == null || (_retriedStreamSeek && !allowNewRequest)
                || (_queuedStreamSeek ?? _streamSeekTarget) is not { } target)
                return false;

            _retriedStreamSeek = true;
            _streamSeekTarget = target;
            _ = ReopenAsync(target);
            return true;
        }

        private async Task HideResumeNoticeAsync()
        {
            await Task.Delay(TimeSpan.FromSeconds(7));
            ResumeNotice = null;
        }

        /// <summary>Torrentdagi .srt/.ass fayllari yuklanib bo'lishi bilan subtitr ro'yxatiga qo'shiladi.</summary>
        private async Task LoadExternalSubtitlesAsync(CancellationToken token)
        {
            // Serialda har qismga faqat o'zining subtitrlari qo'shiladi (fayl yoki papka nomida qism nomi bor).
            var videoName = Path.GetFileNameWithoutExtension(_file?.Path ?? string.Empty);
            var subtitles = _item?.Manager.Files
                .Where(MediaFiles.IsSubtitle)
                .Where(file => !HasPlaylist || file.Path.Contains(videoName, StringComparison.OrdinalIgnoreCase))
                .ToList() ?? new List<ITorrentManagerFile>();
            var added = new HashSet<ITorrentManagerFile>();

            try
            {
                var customSubtitle = AppHost.Current.Preferences.Get(ExternalSubtitleKey, string.Empty);
                if (!string.IsNullOrWhiteSpace(customSubtitle) && File.Exists(customSubtitle))
                {
                    Player?.AddSlave(MediaSlaveType.Subtitle, new Uri(customSubtitle).AbsoluteUri, select: true);
                }

                while (!token.IsCancellationRequested && added.Count < subtitles.Count)
                {
                    foreach (var subtitle in subtitles.Where(file => !added.Contains(file) && file.BitField.AllTrue && File.Exists(file.FullPath)))
                    {
                        Player?.AddSlave(MediaSlaveType.Subtitle, new Uri(subtitle.FullPath).AbsoluteUri, select: false);
                        added.Add(subtitle);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(2), token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        /// <summary>
        /// Shu fayl (yoki serialning oldingi qismi) uchun tanlangan audio/subtitr qayta qo'llanadi. Yo'laklar ro'yxati
        /// film ochilgandan keyin to'ladi, torrentdagi tashqi subtitrlar esa yuklanib bo'lgach qo'shiladi — shuning
        /// uchun topilguncha (ko'pi bilan <see cref="TrackRestoreWindow"/>) har tick'da qayta urinib ko'riladi.
        /// </summary>
        private void RestoreTracks(LibVLCSharp.Shared.MediaPlayer player)
        {
            if (_savedAudio == null && _savedSubtitle == null)
            {
                return;
            }

            if (Environment.TickCount64 > _trackRestoreUntil)
            {
                _savedAudio = _savedSubtitle = null;

                return;
            }

            if (_savedAudio is { } audio && player.AudioTrackCount > 0 && audio.Find(player.AudioTrackDescription) is { } audioId)
            {
                _savedAudio = null;

                if (player.AudioTrack != audioId)
                {
                    player.SetAudioTrack(audioId);
                }
            }

            if (_savedSubtitle is { } subtitle && player.SpuCount > 0 && subtitle.Find(player.SpuDescription) is { } subtitleId)
            {
                _savedSubtitle = null;

                if (player.Spu != subtitleId)
                {
                    player.SetSpu(subtitleId);
                }
            }
        }

        private static void SaveTrack(string fileKey, string torrentKey, int id, string name)
        {
            var value = SavedTrack.Format(id, name);

            AppHost.Current.Preferences.Set(fileKey, value);
            AppHost.Current.Preferences.Set(torrentKey, value);
        }

        private void UpdateStreamInfo()
        {
            var manager = _item?.Manager;

            if (manager == null)
            {
                return;
            }

            var transfer = $"↓ {Formatting.Speed(manager.Monitor.DownloadRate)} · {manager.Peers.Seeds + manager.Peers.Leechs} peer";

            if (_file == null)
            {
                // Metadata kutilmoqda.
                StreamInfo = transfer;

                return;
            }

            if (_stream == null)
            {
                StreamInfo = _streamRequested ? transfer : string.Empty;

                return;
            }

            var bitfield = _file.BitField;
            StreamInfo = L.F("S271", transfer, L.V(100.0 * bitfield.TrueCount / Math.Max(1, bitfield.Length), "0", 0));

            if (Player is { } player && bitfield.Length > 0)
            {
                var current = Math.Clamp((int)(player.Position * bitfield.Length), 0, bitfield.Length - 1);
                var firstMissing = bitfield.FirstFalse(current, bitfield.Length - 1);

                BufferedFraction = (firstMissing < 0 ? bitfield.Length : firstMissing) / (double)bitfield.Length;
            }
        }

        private void SaveResumePosition()
        {
            _lastResumeSaveAt = Environment.TickCount64;

            var player = Player;

            if (player == null || !_hasStartedPlaying || _item == null)
            {
                return;
            }

            var time = player.Time;
            var length = player.Length;

            // Boshida yoki oxirida (titrlar) to'xtatilgan bo'lsa eslab qolinmaydi.
            if (time > 30_000 && length > 0 && time < length - 120_000)
            {
                AppHost.Current.Preferences.Set(ResumeKey, time);
            }
            else if (length > 0 && time >= length - 120_000)
            {
                AppHost.Current.Preferences.Remove(ResumeKey);
            }
        }

        public Func<IReadOnlyList<string>, int, Task<int>>? SelectOptionAsync { get; set; }

        public Func<Task<string?>>? PickSubtitleFileAsync { get; set; }

        public event EventHandler<string>? StatusMessageRequested;

        private Task<int> ChooseAsync(string title, IEnumerable<string> options, int selected = -1)
        {
            return SelectOptionAsync?.Invoke(options.ToArray(), selected) ?? Task.FromResult(-1);
        }

        public async Task ChooseAspectAsync()
        {
            var index = await ChooseAsync(L.Get("Ekran formati"), AspectModes.Select(mode => L.Get(mode)), _aspectMode);
            if (index < 0) return;
            _aspectMode = index;
            AppHost.Current.Preferences.Set(AspectModeKey, index);
            ApplyAspectMode();
        }

        private static string FormatTime(long milliseconds)
        {
            var time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));

            return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
        }

        private void OnOverlayChanged()
        {
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(ShowSpinner));
            OnPropertyChanged(nameof(ShowTransport));
            OnPropertyChanged(nameof(ShowHdrToggle));
        }

        /// <summary>Video qaysi yo'l bilan ekranga chiqariladi (har biriga alohida LibVLC nusxasi).</summary>
        private enum VideoOutput
        {
            /// <summary>Oddiy (SDR) videolar: VLC OpenGL ES orqali.</summary>
            Default,

            /// <summary>HDR video SDR'ga moslab (libplacebo tone mapping).</summary>
            ToneMapped,

            /// <summary>HDR video HDR'da: MediaCodec to'g'ridan-to'g'ri ekranga.</summary>
            Hdr
        }

        /// <summary>Saqlangan audio/subtitr yo'lagi ("id|nom" ko'rinishida saqlanadi).</summary>
        /// <param name="SameFile">Tanlov shu faylning o'zida qilingan (aks holda serialning boshqa qismidan olingan).</param>
        private sealed record SavedTrack(int Id, string Name, bool SameFile)
        {
            public static string Format(int id, string name)
            {
                return $"{id}|{name}";
            }

            public static SavedTrack? Load(string key, bool sameFile)
            {
                var value = AppHost.Current.Preferences.Get(key, string.Empty);
                var separator = value.IndexOf('|');

                return separator > 0 && int.TryParse(value[..separator], out var id)
                    ? new SavedTrack(id, value[(separator + 1)..], sameFile)
                    : null;
            }

            /// <summary>Ro'yxatdan mos yo'lak id'si; hali topilmasa null.</summary>
            public int? Find(TrackDescription[] tracks)
            {
                if (SameFile && tracks.Any(track => track.Id == Id && track.Name == Name))
                {
                    return Id;
                }

                // Boshqa qismda yo'lak raqamlari farq qilishi mumkin — nom bo'yicha (shu nomli yo'lak bitta bo'lsa).
                var byName = tracks.Where(track => track.Name == Name).ToArray();

                if (byName.Length == 1)
                {
                    return byName[0].Id;
                }

                // "O'chirish" (-1) har faylda bor.
                return Id == -1 && tracks.Any(track => track.Id == -1) ? -1 : null;
            }
        }
    }
}
