/* RAGEFORGE - Standalone Radio View Model */

using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Audio;
using RageForge.Core.Carve;
using RageForge.Core.Index;
using RageForge.Gui.Audio;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public sealed partial class RadioBankGroupNode : ObservableObject
{
    public RadioBankKind? Kind { get; init; }
    public bool IsSongsView { get; init; }
    public bool IsHostCandidatesView { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Glyph { get; init; }

    [ObservableProperty] private int _count;
}

public sealed partial class RadioBankItem : ObservableObject
{
    public required RowItem Row { get; init; }
    public required IndexEntry Entry { get; init; }
    public required RadioBankKind Kind { get; init; }
    public AudioEntryMeta Meta { get; set; }
    public string? CustomLabel { get; private set; }

    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private bool _isFavorite;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTagColor))]
    private IBrush _tagAccentBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _tagRowBrush = Brushes.Transparent;
    [ObservableProperty] private bool _hasCustomTag;

    public bool HasTagColor => !ReferenceEquals(TagAccentBrush, Brushes.Transparent);
    public bool HasCustomLabel => !string.IsNullOrWhiteSpace(CustomLabel);

    public string KindText => RadioMetadata.Label(Kind);
    public string TypeText => Kind switch
    {
        RadioBankKind.Mix => "2-Stream Mix",
        RadioBankKind.Host => Meta.Group == AudioGroup.LargeSfxBanks ? "Host / Large SFX" : "Host / Dialogue",
        _ => "Music",
    };

    public string TracksText => Meta.StreamCount > 0 ? Meta.StreamCount.ToString("N0") : "—";

    public string DurationText
    {
        get
        {
            float sec = Meta.MaxTrackSeconds;
            if (sec <= 0f) return "—";
            if (sec < 10f) return $"{sec:0.0}s";
            var ts = TimeSpan.FromSeconds(sec);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";
        }
    }

    public string SizeText => Row.SizeText;
    public string ArchiveText => Entry.Archive;

    public void NotifyMetaChanged()
    {
        OnPropertyChanged(nameof(Meta));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(TracksText));
        OnPropertyChanged(nameof(DurationText));
    }

    public void SyncTags(FavoritesStore store, TagVisibilitySettings visibility)
    {
        var key = Row.FavoriteKey ?? FavoritesStore.KeyOf(Entry);
        bool catEnabled = visibility.IsCategoryEnabled(AssetCategory.Audio.ToString());
        bool showNames = visibility.ShowCustomNames && catEnabled;
        bool showColors = visibility.ShowColorTags && catEnabled;

        var fav = store.TryGet(key);
        var rawLabel = fav?.Label ?? store.GetLabel(key);
        var rawColor = store.GetColor(key);
        CustomLabel = rawLabel;

        Row.IsFavorite = fav is not null;
        Row.FavoriteLabel = showNames ? rawLabel : null;
        Row.TagColor = showColors ? rawColor : null;

        DisplayName = Row.DisplayName;
        IsFavorite = Row.IsFavorite;
        TagAccentBrush = Row.TagAccentBrush;
        TagRowBrush = Row.TagRowBrush;
        HasCustomTag = fav is not null || !string.IsNullOrWhiteSpace(rawLabel) || !string.IsNullOrWhiteSpace(rawColor);
    }
}

public sealed partial class RadioStationItem : ObservableObject
{
    public required RadioStation Station { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBanks), nameof(HasLinks), nameof(BadgeText), nameof(BadgeTip))]
    private int _bankCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLinks), nameof(BadgeText), nameof(BadgeTip))]
    private int _songCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLinks), nameof(BadgeText), nameof(BadgeTip))]
    private int _trackCount;

    [ObservableProperty] private bool _isPlaying;

    public string Key => Station.Key;
    public string DisplayName => Station.DisplayName;
    public bool HasBanks => BankCount > 0;
    public bool HasLinks => BankCount > 0 || SongCount > 0 || TrackCount > 0;
    public string BadgeText => TrackCount > 0 ? TrackCount.ToString("N0") : SongCount > 0 ? SongCount.ToString("N0") : BankCount > 0 ? BankCount.ToString("N0") : string.Empty;
    public string BadgeTip => TrackCount > 0
        ? $"{TrackCount:N0} station playlist entry/entries"
        : SongCount > 0
            ? $"{SongCount:N0} resolved song(s) in labeled bank(s)"
            : $"{BankCount:N0} labeled bank(s)";
}

public sealed record RadioSongItem(
    string Name,
    string? Artist,
    uint HashB,
    uint StreamId,
    int DurationMs,
    ulong SizeBytes,
    string Archive,
    string BankKey,
    RowItem? BankRow,
    int StreamIndex)
{
    public string DisplayName => RadioMetadata.FormatStationName(Name);
    public string ArtistText => string.IsNullOrWhiteSpace(Artist) ? "—" : Artist;
    public string RawName => Name;
    public string DurationText
    {
        get
        {
            if (DurationMs <= 0) return "—";
            var ts = TimeSpan.FromMilliseconds(DurationMs);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";
        }
    }
    public string SizeText => SizeBytes > 0 ? RowItem.FormatSize(SizeBytes) : "—";
    public string ArchiveText => Archive;
    public string StreamText => $"0x{StreamId:X8}";
    public bool IsPlayable => BankRow is not null;
    public string BankText => BankRow?.Entry?.Name ?? "—";
}

public sealed record RadioStationTrack(
    int Number,
    string Title,
    string? Artist,
    string Kind,
    int DurationMs,
    ulong SizeBytes,
    string Archive,
    RowItem? BankRow,
    uint StreamId,
    int StreamIndex,
    bool IsChatter,
    string? ForSong = null)
{
    public string ArtistText => string.IsNullOrWhiteSpace(Artist) ? "—" : Artist;
    public string DurationText
    {
        get
        {
            if (DurationMs <= 0) return "—";
            var ts = TimeSpan.FromMilliseconds(DurationMs);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";
        }
    }
    public string SizeText => SizeBytes > 0 ? RowItem.FormatSize(SizeBytes) : "—";
    public string ArchiveText => Archive;
    public bool IsPlayable => BankRow is not null;
}
public sealed record RadioQueueItem(
    string Title,
    string? Artist,
    RowItem Row,
    uint StreamId,
    int StreamIndex,
    bool IsChatter)
{
    public string NowPlayingText => IsChatter
        ? $"{Title} (chatter / ad)"
        : string.IsNullOrWhiteSpace(Artist) ? Title : $"{Title} — {Artist}";
}

public sealed partial class RadioViewModel : ViewModelBase, IDisposable
{
    private const int MaxStationTextEntries = 300;

    private readonly FavoritesStore _favorites;
    private readonly Func<string> _gameRoot;
    private readonly Func<IReadOnlyList<IndexEntry>> _index;
    private readonly Action<string> _status;
    private readonly RadioCatalogData? _catalog;

    private Dictionary<string, AudioEntryMeta> _metaCache = new(StringComparer.Ordinal);
    private List<RadioBankItem> _allBanks = [];
    private List<RadioStationItem> _allStations = [];
    private List<RadioSongItem> _allSongs = [];
    private Dictionary<uint, RadioSongItem> _songByStreamId = [];
    private Dictionary<string, List<RadioSongItem>> _songsByBankKey = new(StringComparer.Ordinal);
    private Dictionary<string, List<RadioSongItem>> _songsByStation = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<RadioStationTrack>> _catalogTracksByStation = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<RadioStationTrack>> _hostTracksByStation = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<RadioStationTrack>> _stationTracksByStation = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, RadioCatalogStation> _catalogStationByDisplay = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, IndexEntry> _audioEntryByKey = new(StringComparer.Ordinal);
    private Dictionary<uint, RadioSongItem> _songsByHashB = [];
    private Dictionary<(string Archive, ulong Offset), IndexEntry> _audioEntryByLocation = [];
    private Dictionary<(string Archive, ulong Offset, uint StreamId), (RowItem Row, int StreamIndex, ulong Size)?> _catalogRowCache = [];
    private List<RadioStationTrack> _stationTracksFull = [];
    private List<RadioQueueItem> _radioQueue = [];
    private int _radioQueueIndex = -1;
    private int _radioGeneration;
    private CancellationTokenSource? _radioCts;
    private readonly AudioPlayer _simPlayer = new();
    private CancellationTokenSource? _simCts;
    private CancellationTokenSource? _simExportCts;
    private int _simGeneration;
    private bool _simAdvanceQueued;
    private SimulationSourceSet? _simSources;
    private RadioBroadcastPlan? _simCurrentPlan;
    private RadioStationItem? _activePlaybackStation;
    private bool _syncingSimVolume;
    private Avalonia.Threading.DispatcherTimer? _simTicker;
    private readonly System.Diagnostics.Stopwatch _radioWorldClock = System.Diagnostics.Stopwatch.StartNew();
    private readonly int _radioSessionSeed = Environment.TickCount;
    private readonly Dictionary<string, (RadioBroadcastPlan Plan, SimulationSourceSet Sources)> _stationPlanCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _stationClockOffsets = new(StringComparer.OrdinalIgnoreCase);
    private double _simWindowStartSeconds;
    private const double LiveWindowSeconds = 60.0;
    private string _simRoot = string.Empty;
    private int _loadedEntryCount = -1;
    private string _loadedRoot = string.Empty;
    private bool _metaLoaded;
    private bool _stationsLoaded;
    private bool _songsLoaded;
    private bool _hostBanksLoaded;
    private bool _songsFromCache;
    private bool _forceSongRescan;
    private bool _suppressStationClear;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _filterCts;
    private CancellationTokenSource? _stationsCts;
    private CancellationTokenSource? _songsCts;
    private bool _disposed;

    public event Action? SongsLoaded;
    public event Action<RadioQueueItem>? PlaybackRequested;
    public event Action? StopPlaybackRequested;

    public RadioViewModel(
        FavoritesStore favorites,
        Func<string> gameRoot,
        Func<IReadOnlyList<IndexEntry>> index,
        Action<string> status,
        RadioCatalogData? catalog = null)
    {
        _favorites = favorites;
        _gameRoot = gameRoot;
        _index = index;
        _status = status;
        _catalog = catalog;

        Groups.Add(new RadioBankGroupNode
        {
            Kind = null,
            Name = "All Banks",
            Description = RadioMetadata.Description(null),
            Glyph = "\uE8D6",
        });
        Groups.Add(new RadioBankGroupNode
        {
            Kind = RadioBankKind.Music,
            Name = "Music Banks",
            Description = RadioMetadata.Description(RadioBankKind.Music),
            Glyph = "\uE90A",
        });
        Groups.Add(new RadioBankGroupNode
        {
            Kind = RadioBankKind.Mix,
            Name = "Mixes",
            Description = RadioMetadata.Description(RadioBankKind.Mix),
            Glyph = "\uE8F1",
        });
        Groups.Add(new RadioBankGroupNode
        {
            Kind = RadioBankKind.Host,
            IsHostCandidatesView = true,
            Name = "Unassigned Host Banks",
            Description = RadioMetadata.Description(RadioBankKind.Host),
            Glyph = "\uE720",
        });
        Groups.Add(new RadioBankGroupNode
        {
            Kind = null,
            IsSongsView = true,
            Name = "All Songs",
            Description = "Every native song resolved to a playable AWC stream",
            Glyph = "\uE8D6",
        });
        _selectedGroup = Groups[0];
        _simPlayer.Stopped += OnSimulationPlayerStopped;
    }

    private void ResetHostState()
    {
        _hostTracksByStation = new(StringComparer.OrdinalIgnoreCase);
        _stationTracksByStation = new(StringComparer.OrdinalIgnoreCase);
        _audioEntryByKey.Clear();
        _hostBanksLoaded = false;
    }

    public IReadOnlyList<string> SortOptions { get; } =
    [
        "Size (Largest)",
        "Tracks (Most)",
        "Name",
        "Offset (Clusters)",
    ];

    public IReadOnlyList<string> StationSortOptions { get; } =
    [
        "Natural Order",
        "Title",
        "Artist",
        "Duration",
        "Kind",
    ];

    public IReadOnlyList<string> StationKindOptions { get; } =
    [
        "All",
        "Songs Only",
        "Host Lines",
        "Chatter & Ads",
    ];
    public ObservableCollection<RadioBankGroupNode> Groups { get; } = [];
    [ObservableProperty] private RadioBankGroupNode? _selectedGroup;

    [ObservableProperty] private ObservableCollection<RadioBankItem> _banks = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRenameSelectedBank), nameof(CanLabelSelectedBankAsHost))]
    private RadioBankItem? _selectedBank;

    [ObservableProperty] private ObservableCollection<RadioSongItem> _songs = [];
    [ObservableProperty] private RadioSongItem? _selectedSong;
    [ObservableProperty] private string _songSearch = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBankMode))]
    private bool _isSongsMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBankMode))]
    private bool _isStationPlaylistMode;

    [ObservableProperty] private ObservableCollection<RadioStationTrack> _stationTracks = [];
    [ObservableProperty] private RadioStationTrack? _selectedStationTrack;
    [ObservableProperty] private string _stationPlaylistInfo = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(StationNumberHeader),
        nameof(StationTitleHeader),
        nameof(StationArtistHeader),
        nameof(StationKindHeader),
        nameof(StationDurationHeader),
        nameof(StationSizeHeader),
        nameof(StationArchiveHeader))]
    private string _stationSortBy = "Number";
    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(StationNumberHeader),
        nameof(StationTitleHeader),
        nameof(StationArtistHeader),
        nameof(StationKindHeader),
        nameof(StationDurationHeader),
        nameof(StationSizeHeader),
        nameof(StationArchiveHeader))]
    private bool _stationSortDescending;
    [ObservableProperty] private string _stationKindFilter = "All";

    public string StationNumberHeader => FormatSortHeader("#", "Number");
    public string StationTitleHeader => FormatSortHeader("Title", "Title");
    public string StationArtistHeader => FormatSortHeader("Artist", "Artist");
    public string StationKindHeader => FormatSortHeader("Kind", "Kind");
    public string StationDurationHeader => FormatSortHeader("Duration", "Duration");
    public string StationSizeHeader => FormatSortHeader("Size", "Size");
    public string StationArchiveHeader => FormatSortHeader("Archive", "Archive");

    private string FormatSortHeader(string label, string key) =>
        string.Equals(StationSortBy, key, StringComparison.Ordinal)
            ? $"{label} {(StationSortDescending ? "\u25BC" : "\u25B2")}"
            : label;

    [RelayCommand]
    private void SortStationBy(string column)
    {
        if (string.Equals(StationSortBy, column, StringComparison.Ordinal))
        {
            StationSortDescending = !StationSortDescending;
        }
        else
        {
            StationSortBy = column;
            StationSortDescending = false;
        }
        ApplyStationTrackView();
    }

    public bool IsBankMode => !IsSongsMode && !IsStationPlaylistMode;
    [ObservableProperty] private bool _isLoadingSongs;
    [ObservableProperty] private double _songScanProgress;
    [ObservableProperty] private string _songScanStatus = string.Empty;
    [ObservableProperty] private string _songInfo = "No songs loaded yet.";

    [ObservableProperty] private bool _isRadioPlaying;
    [ObservableProperty] private bool _shuffleRadio;
    [ObservableProperty] private bool _includeAds;
    [ObservableProperty] private string _nowPlayingText = "Nothing playing";
    [ObservableProperty] private string _queuePositionText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SimulationButtonText), nameof(HasSimulationStatus), nameof(CanSimulateStation), nameof(CanExportSimulationMix))]
    private bool _isSimulating;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSimulationStatus), nameof(CanSimulateStation), nameof(CanExportSimulationMix))]
    private bool _isSimulationExporting;
    [ObservableProperty] private double _simulationProgress;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSimulationStatus))]
    private string _simulationStatusText = string.Empty;
    [ObservableProperty] private string _simulationNowPlayingText = string.Empty;
    [ObservableProperty] private string _simulationNextText = string.Empty;
    [ObservableProperty] private double _simulationTrackProgress;
    [ObservableProperty] private bool _tuningStaticEnabled = true;
    [ObservableProperty] private bool _includeGlobalAds = true;
    [ObservableProperty] private string _exportMixLength = "15 min";

    public IReadOnlyList<string> ExportMixLengths { get; } = ["15 min", "30 min", "60 min"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SimulationVolumeGlyph), nameof(SimulationVolumeText))]
    private double _simulationVolumePercent = 80;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SimulationVolumeGlyph), nameof(SimulationVolumeText))]
    private bool _isSimulationMuted;

    public string SimulationVolumeGlyph => IsSimulationMuted || SimulationVolumePercent < 0.5 ? "\uE74F" : "\uE767";
    public string SimulationVolumeText => IsSimulationMuted ? "Mute" : $"{Math.Round(SimulationVolumePercent):0}%";
    public string SimulationButtonText => IsSimulating ? "Stop Radio" : "Tune In";
    public bool HasSimulationStatus => IsSimulating || IsSimulationExporting || !string.IsNullOrWhiteSpace(SimulationStatusText);
    public bool CanSimulateStation => IsSimulating || (SelectedStation is not null && !IsSimulationExporting);
    public bool CanExportSimulationMix => SelectedStation is not null && !IsSimulationExporting;
    public bool CanZapStations => Stations.Count > 1 && !IsSimulationExporting;
    public event Action? SimulationStarted;
    public event Action<double, bool>? SimulationVolumeChanged;

    partial void OnIncludeGlobalAdsChanged(bool value) => _stationPlanCache.Clear();

    [RelayCommand]
    private void ToggleSimulationMute() => IsSimulationMuted = !IsSimulationMuted;

    partial void OnSimulationVolumePercentChanged(double value)
    {
        double clamped = Math.Clamp(value, 0, 100);
        _simPlayer.Volume = (float)(clamped / 100.0);
        if (!_syncingSimVolume && IsSimulationMuted && clamped > 0.5)
            IsSimulationMuted = false;
        if (!_syncingSimVolume)
            SimulationVolumeChanged?.Invoke(clamped, IsSimulationMuted);
    }

    partial void OnIsSimulationMutedChanged(bool value)
    {
        _simPlayer.IsMuted = value;
        if (!_syncingSimVolume)
            SimulationVolumeChanged?.Invoke(Math.Clamp(SimulationVolumePercent, 0, 100), value);
    }

    public void SetSimulationVolume(double volumePercent, bool muted)
    {
        _syncingSimVolume = true;
        try
        {
            SimulationVolumePercent = Math.Clamp(volumePercent, 0, 100);
            IsSimulationMuted = muted;
            _simPlayer.Volume = (float)(SimulationVolumePercent / 100.0);
            _simPlayer.IsMuted = IsSimulationMuted;
        }
        finally
        {
            _syncingSimVolume = false;
        }
    }

    private void UpdatePlayingStationIndicator(RadioStationItem? active)
    {
        _activePlaybackStation = active;
        foreach (var s in _allStations)
            s.IsPlaying = active is not null && ReferenceEquals(s, active);
    }

    [ObservableProperty] private ObservableCollection<RadioStationItem> _stations = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStationFilter), nameof(CanRenameSelectedBank), nameof(CanLabelSelectedBankAsHost), nameof(CanSimulateStation), nameof(CanExportSimulationMix))]
    private RadioStationItem? _selectedStation;

    [ObservableProperty] private int _stationCount;
    [ObservableProperty] private bool _stationFilterEmpty;
    [ObservableProperty] private string _stationFilterHint = string.Empty;

    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private string _stationSearch = string.Empty;
    [ObservableProperty] private string _sortBy = "Size (Largest)";
    [ObservableProperty] private bool _onlyUntagged;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private double _scanProgress;
    [ObservableProperty] private string _scanStatus = string.Empty;
    [ObservableProperty] private string _listInfo = "0 banks";

    public bool HasStationFilter => SelectedStation is not null;
    public bool CanRenameSelectedBank => SelectedBank is not null && SelectedStation is not null;
    public bool CanLabelSelectedBankAsHost => SelectedBank is not null && SelectedStation is not null;

    partial void OnSelectedGroupChanged(RadioBankGroupNode? value)
    {
        if (IsRadioPlaying)
            StopRadio();
        IsStationPlaylistMode = false;
        StationTracks = [];
        StationPlaylistInfo = string.Empty;
        SelectedStationTrack = null;
        if (value?.IsSongsView == true)
        {
            IsSongsMode = true;
            EnsureSongsLoaded();
            ApplySongFilter();
            return;
        }

        IsSongsMode = false;
        if (!_suppressStationClear && SelectedStation is not null && value?.IsHostCandidatesView != true)
        {
            SelectedStation = null;
            return;
        }

        ApplyFilter();
    }

    partial void OnSortByChanged(string value) => ApplyFilter();
    partial void OnOnlyUntaggedChanged(bool value) => ApplyFilter();
    partial void OnSongSearchChanged(string value) => ApplySongFilter();
    partial void OnStationSortByChanged(string value) => ApplyStationTrackView();
    partial void OnStationKindFilterChanged(string value) => ApplyStationTrackView();

    partial void OnSelectedBankChanged(RadioBankItem? value)
    {
        if (IsRadioPlaying)
            StopRadio();
    }

    partial void OnSelectedStationChanged(RadioStationItem? value)
    {
        bool wasSimulating = IsSimulating;
        if (!wasSimulating || value is null)
            StopSimulation();
        if (IsRadioPlaying)
            StopRadio();
        if (value is not null)
        {
            var catalogTracks = EnsureCatalogStationTracks(value);
            if (catalogTracks.Count > 0)
            {
                _suppressStationClear = true;
                try
                {
                    if (SelectedGroup is not null && SelectedGroup != Groups[0])
                        SelectedGroup = Groups[0];
                }
                finally
                {
                    _suppressStationClear = false;
                }
                IsSongsMode = false;
                IsStationPlaylistMode = true;
                IncludeAds = true;
                _stationTracksFull = [.. catalogTracks];
                ApplyStationTrackView();
                SelectedBank = null;
                UpdateGroupCounts();
                if (wasSimulating)
                    _ = StartSimulationAsync(isZap: true);
                return;
            }
        }
        if (wasSimulating)
            StopSimulation();
        IsStationPlaylistMode = false;
        StationTracks = [];
        StationPlaylistInfo = string.Empty;
        SelectedStationTrack = null;
        if (value is not null)
        {
            _suppressStationClear = true;
            try
            {
                if (SelectedGroup is not null && SelectedGroup != Groups[0])
                    SelectedGroup = Groups[0];
            }
            finally
            {
                _suppressStationClear = false;
            }
            if (OnlyUntagged)
                OnlyUntagged = false;
            if (Search.Length > 0)
                Search = string.Empty;
        }

        if (value is not null
            && _songsByStation.TryGetValue(value.DisplayName, out var linkedSongs)
            && linkedSongs.Count > 0)
        {
            _suppressStationClear = true;
            try
            {
                SelectedGroup = Groups[4];
            }
            finally
            {
                _suppressStationClear = false;
            }
            IsSongsMode = true;
            SelectedBank = null;
            UpdateGroupCounts();
            ApplySongFilter();
            return;
        }

        UpdateGroupCounts();
        ApplyFilter();
        if (IsSongsMode)
            ApplySongFilter();
    }

    [RelayCommand]
    private void ClearStationFilter() => SelectedStation = null;

    [RelayCommand]
    private async Task PlayStationAsync()
    {
        StopRadio();
        var catalogTracks = CurrentCatalogTracks();
        if (catalogTracks.Count > 0)
        {
            var catalogQueue = BuildCatalogRadioQueue(catalogTracks, IncludeAds);
            if (catalogQueue.Count > 0)
            {
                _radioQueue = catalogQueue;
                _radioQueueIndex = 0;
                IsRadioPlaying = true;
                PlayCurrentRadioItem();
                return;
            }
        }

        var songs = SongsForCurrentScope().ToList();
        if (songs.Count == 0)
        {
            NowPlayingText = SelectedStation is { } station
                ? $"No resolved songs linked to {station.DisplayName}."
                : "No resolved songs available yet.";
            QueuePositionText = string.Empty;
            return;
        }

        var cts = new CancellationTokenSource();
        _radioCts = cts;
        int generation = ++_radioGeneration;
        IsRadioPlaying = true;
        NowPlayingText = "Building radio queue...";
        QueuePositionText = string.Empty;

        try
        {
            var root = _gameRoot();
            var queue = await Task.Run(
                () => BuildRadioQueue(songs, root, IncludeAds, ShuffleRadio, cts.Token),
                cts.Token);
            if (cts.IsCancellationRequested || generation != _radioGeneration)
                return;
            if (queue.Count == 0)
            {
                StopRadio();
                return;
            }

            _radioQueue = queue;
            _radioQueueIndex = 0;
            PlayCurrentRadioItem();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StopRadio();
            NowPlayingText = $"Radio queue failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void StopRadio()
    {
        StopSimulation();
        bool wasPlaying = IsRadioPlaying;
        _radioGeneration++;
        _radioCts?.Cancel();
        _radioCts?.Dispose();
        _radioCts = null;
        _radioQueue = [];
        _radioQueueIndex = -1;
        IsRadioPlaying = false;
        if (wasPlaying)
        {
            NowPlayingText = "Stopped";
            QueuePositionText = string.Empty;
            StopPlaybackRequested?.Invoke();
        }
    }

    [RelayCommand]
    private async Task ToggleSimulationAsync()
    {
        if (IsSimulating)
        {
            StopSimulation();
            return;
        }

        StopRadio();
        await StartSimulationAsync(isZap: false);
    }

    [RelayCommand]
    private void ZapPreviousStation() => ZapStation(-1);

    [RelayCommand]
    private void ZapNextStation() => ZapStation(1);

    private void ZapStation(int delta)
    {
        var playable = Stations.Where(s => s.TrackCount > 0 || s.SongCount > 0).ToList();
        if (playable.Count == 0) playable = [.. Stations];
        if (playable.Count == 0) return;

        int idx = SelectedStation is null ? -1 : playable.IndexOf(SelectedStation);
        int next = idx < 0 ? 0 : (idx + delta + playable.Count) % playable.Count;
        bool shouldAutoTune = IsSimulating;
        SelectedStation = playable[next];
        if (!shouldAutoTune && !IsSimulating)
            _ = StartSimulationAsync(isZap: true);
    }

    [RelayCommand]
    private async Task SkipSimulatedTrackAsync()
    {
        if (!IsSimulating || SelectedStation is not { } station || _simCurrentPlan is not { } plan)
            return;

        double currentTimelinePos = _simWindowStartSeconds + (_simPlayer.PlaybackPositionSeconds ?? _simPlayer.Position.TotalSeconds);
        var nextSong = plan.Events.FirstOrDefault(e => e.Clip.Kind == RadioSimClipKind.Song && e.StartSeconds > currentTimelinePos + 1.0)
            ?? plan.Events.FirstOrDefault(e => e.Clip.Kind == RadioSimClipKind.Song);
        if (nextSong is null) return;

        double currentClock = _radioWorldClock.Elapsed.TotalSeconds;
        _stationClockOffsets[station.Key] = nextSong.StartSeconds - currentClock;
        await StartSimulationAsync(isZap: true);
    }

    public void StopSimulation()
    {
        bool wasSimulating = IsSimulating;
        _simGeneration++;
        _simCts?.Cancel();
        _simCts?.Dispose();
        _simCts = null;
        _simSources = null;
        _simCurrentPlan = null;
        _simTicker?.Stop();
        _simAdvanceQueued = false;
        IsSimulating = false;
        _simPlayer.Stop();
        if (!IsRadioPlaying)
            UpdatePlayingStationIndicator(null);
        if (wasSimulating)
        {
            SimulationStatusText = "Simulation stopped.";
            SimulationNowPlayingText = string.Empty;
            SimulationNextText = string.Empty;
        }
    }

    [RelayCommand]
    private void CancelSimulationExport()
    {
        _simExportCts?.Cancel();
        SimulationStatusText = "Cancelling export...";
    }

    public async Task ExportSimulationMixAsync(string path)
    {
        if (IsSimulationExporting) return;
        var tracks = CurrentSimulationTracks();
        var sources = BuildSimulationSources(tracks);
        string root = _gameRoot();
        sources.GameRoot = root;
        if (sources.Songs.Count == 0)
        {
            SimulationStatusText = "No playable station songs to export.";
            return;
        }

        var cts = new CancellationTokenSource();
        _simExportCts = cts;
        IsSimulationExporting = true;
        SimulationProgress = 0;
        SimulationStatusText = "Preparing simulated broadcast...";
        try
        {
            double exportSeconds = ExportMixLength switch
            {
                "30 min" => 1800,
                "60 min" => 3600,
                _ => 900,
            };
            if (IncludeGlobalAds)
                AppendGlobalAdsAndNews(sources);

            var plan = await Task.Run(
                () => BuildSimulationPlan(sources, exportSeconds, Environment.TickCount),
                cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            SimulationStatusText = $"Rendering {plan.TimelineDurationSeconds / 60.0:F1} min broadcast...";

            var clips = await Task.Run(
                () => DecodeSimulationClips(plan.Events, sources, root, cts.Token),
                cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            var progress = new Progress<double>(p =>
            {
                SimulationProgress = 40 + 60 * p;
                SimulationStatusText = $"Writing mix... {SimulationProgress:F0}%";
            });
            await using var stream = File.Create(path);
            await RadioMixRenderer.WriteMixWavAsync(stream, plan, clips, progress, cts.Token);
            SimulationProgress = 100;
            SimulationStatusText = $"Exported simulated mix: {Path.GetFileName(path)}";
        }
        catch (OperationCanceledException)
        {
            SimulationProgress = 0;
            SimulationStatusText = "Simulation export cancelled.";
        }
        catch (Exception ex)
        {
            SimulationProgress = 0;
            SimulationStatusText = $"Simulation export failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_simExportCts, cts))
                _simExportCts = null;
            cts.Dispose();
            IsSimulationExporting = false;
        }
    }

    private async Task StartSimulationAsync(bool isZap = false)
    {
        if (SelectedStation is not { } station)
        {
            SimulationStatusText = "Select a station first.";
            return;
        }

        var oldCts = _simCts;
        oldCts?.Cancel();
        oldCts?.Dispose();
        var cts = new CancellationTokenSource();
        _simCts = cts;
        _simRoot = _gameRoot();
        int generation = ++_simGeneration;
        _simAdvanceQueued = false;
        IsSimulating = true;
        UpdatePlayingStationIndicator(station);
        SimulationProgress = 0;
        SimulationTrackProgress = 0;
        SimulationStatusText = isZap ? $"Tuning {station.DisplayName}..." : "Tuning station...";
        SimulationStarted?.Invoke();

        try
        {
            if (!_stationPlanCache.TryGetValue(station.Key, out var cached))
            {
                var tracks = EnsureCatalogStationTracks(station);
                var sources = BuildSimulationSources(tracks);
                sources.GameRoot = _simRoot;
                if (IncludeGlobalAds)
                    AppendGlobalAdsAndNews(sources);
                if (sources.Songs.Count == 0)
                {
                    StopSimulation();
                    SimulationStatusText = $"No playable songs for {station.DisplayName}.";
                    return;
                }
                int stationSeed = _radioSessionSeed ^ (int)RageForge.Core.Hashing.Joaat.Hash(station.Key);
                var plan = await Task.Run(() => BuildSimulationPlan(sources, 3600, stationSeed), cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (!IsSimulating || generation != _simGeneration) return;
                cached = (plan, sources);
                _stationPlanCache[station.Key] = cached;
            }

            _simSources = cached.Sources;
            _simCurrentPlan = cached.Plan;
            double duration = Math.Max(1.0, cached.Plan.TimelineDurationSeconds);
            double offset = _stationClockOffsets.TryGetValue(station.Key, out var o) ? o : 0;
            double clockPos = (_radioWorldClock.Elapsed.TotalSeconds + offset) % duration;
            if (clockPos < 0) clockPos += duration;

            await PlaySimulationWindowAsync(cached.Plan, cached.Sources, _simRoot, clockPos, isZap && TuningStaticEnabled, generation, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (IsSimulating && generation == _simGeneration)
            {
                StopSimulation();
                SimulationStatusText = $"Simulation failed: {ex.Message}";
            }
        }
    }

    private void AppendGlobalAdsAndNews(SimulationSourceSet target)
    {
        if (target.Ads.Count > 0 && target.News.Count > 0) return;
        foreach (var other in _allStations)
        {
            if (other.TrackCount == 0 && !_catalogTracksByStation.ContainsKey(other.DisplayName))
                continue;
            var tracks = EnsureCatalogStationTracks(other);
            foreach (var track in tracks)
            {
                if (track.BankRow?.Entry is null || track.DurationMs <= 0) continue;
                var kind = ClassifySimulationKind(track);
                if (kind is not (RadioSimClipKind.Ad or RadioSimClipKind.News)) continue;
                string id = $"global:{track.Archive}:{track.StreamIndex}:{track.StreamId}:{track.Number}";
                if (target.Tracks.ContainsKey(id)) continue;
                var clip = new RadioSimClip(id, track.Title, kind.Value, track.DurationMs / 1000.0);
                target.Tracks[id] = track;
                if (kind.Value == RadioSimClipKind.Ad) target.Ads.Add(clip);
                else target.News.Add(clip);
            }
        }
    }

    private async Task PlaySimulationWindowAsync(
        RadioBroadcastPlan plan,
        SimulationSourceSet sources,
        string root,
        double windowStartSeconds,
        bool prependStatic,
        int generation,
        CancellationToken ct)
    {
        double duration = Math.Max(1.0, plan.TimelineDurationSeconds);
        double start = windowStartSeconds % duration;
        if (start < 0) start += duration;
        double len = Math.Min(LiveWindowSeconds, Math.Max(1.0, duration - start));

        var windowEvents = RadioMixRenderer.GetEventsInWindow(plan, start, len);
        var clips = await Task.Run(
            () => DecodeSimulationClips(windowEvents, sources, root, ct),
            ct);
        ct.ThrowIfCancellationRequested();
        if (!IsSimulating || generation != _simGeneration) return;

        var audio = await Task.Run(
            () => RadioMixRenderer.RenderWindow(plan, clips, start, len, prependStatic, ct),
            ct);
        ct.ThrowIfCancellationRequested();
        if (!IsSimulating || generation != _simGeneration) return;

        _simCurrentPlan = plan;
        _simWindowStartSeconds = start;
        UpdateSimulationTicker(start);
        StartSimulationTicker();
        _simPlayer.Play(audio);
    }

    private void StartSimulationTicker()
    {
        if (_simTicker is null)
        {
            _simTicker = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _simTicker.Tick += (_, _) =>
            {
                if (!IsSimulating || _simCurrentPlan is null)
                {
                    _simTicker?.Stop();
                    return;
                }
                double pos = _simWindowStartSeconds + (_simPlayer.PlaybackPositionSeconds ?? _simPlayer.Position.TotalSeconds);
                UpdateSimulationTicker(pos);
            };
        }
        _simTicker.Stop();
        _simTicker.Start();
    }

    private void UpdateSimulationTicker(double positionSeconds)
    {
        var plan = _simCurrentPlan;
        if (plan is null || plan.Events.Count == 0)
        {
            SimulationNowPlayingText = string.Empty;
            SimulationNextText = string.Empty;
            SimulationTrackProgress = 0;
            return;
        }

        var active = plan.Events.Where(e => positionSeconds >= e.StartSeconds && positionSeconds <= e.EndSeconds).ToList();
        var activeHost = active.FirstOrDefault(e => e.DucksMusic);
        var activeMain = active.FirstOrDefault(e => !e.DucksMusic)
            ?? active.FirstOrDefault()
            ?? plan.Events.FirstOrDefault(e => e.StartSeconds >= positionSeconds)
            ?? plan.Events[^1];

        SimulationNowPlayingText = activeHost is not null && activeMain != activeHost
            ? $"Now: {activeMain.Clip.Label} · Host: {activeHost.Clip.Label}"
            : $"Now: {activeMain.Clip.Label} ({activeMain.Clip.Kind})";

        var next = plan.Events.FirstOrDefault(e => e.StartSeconds > activeMain.StartSeconds && !e.DucksMusic);
        SimulationNextText = next is null
            ? "Next: looping broadcast"
            : $"Next: {next.Clip.Label} ({next.Clip.Kind})";

        double trackElapsed = Math.Max(0, positionSeconds - activeMain.StartSeconds);
        double trackDur = Math.Max(0.1, activeMain.DurationSeconds);
        SimulationTrackProgress = Math.Clamp(trackElapsed / trackDur * 100.0, 0, 100);

        var posTs = TimeSpan.FromSeconds(trackElapsed);
        var durTs = TimeSpan.FromSeconds(trackDur);
        string stationName = _activePlaybackStation?.DisplayName ?? "Radio";
        SimulationStatusText = $"{stationName} · {(int)posTs.TotalMinutes}:{posTs.Seconds:D2} / {(int)durTs.TotalMinutes}:{durTs.Seconds:D2}";
    }

    private void OnSimulationPlayerStopped()
    {
        if (!IsSimulating || _simAdvanceQueued) return;
        var cts = _simCts;
        if (cts is null || cts.IsCancellationRequested) return;
        _simAdvanceQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (!IsSimulating || cts.IsCancellationRequested || _simSources is null || _simCurrentPlan is null) return;
                double nextStart = _simWindowStartSeconds + LiveWindowSeconds;
                if (nextStart >= _simCurrentPlan.TimelineDurationSeconds - 0.5)
                    nextStart = 0;
                await PlaySimulationWindowAsync(_simCurrentPlan, _simSources, _simRoot, nextStart, prependStatic: false, ++_simGeneration, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (IsSimulating)
                {
                    StopSimulation();
                    SimulationStatusText = $"Simulation failed: {ex.Message}";
                }
            }
            finally
            {
                _simAdvanceQueued = false;
            }
        });
    }

    private IReadOnlyList<RadioStationTrack> CurrentSimulationTracks()
    {
        if (SelectedStation is not { } station)
            return [];
        return EnsureCatalogStationTracks(station);
    }

    private static SimulationSourceSet BuildSimulationSources(IEnumerable<RadioStationTrack> tracks)
    {
        var set = new SimulationSourceSet();
        foreach (var track in tracks)
        {
            if (track.BankRow?.Entry is null || track.DurationMs <= 0)
                continue;
            var kind = ClassifySimulationKind(track);
            if (kind is null) continue;

            string id = $"{track.Archive}:{track.StreamIndex}:{track.StreamId}:{track.Number}";
            var clip = new RadioSimClip(
                id,
                track.Title,
                kind.Value,
                track.DurationMs / 1000.0,
                ForSong: track.ForSong,
                Artist: track.Artist);
            set.Tracks[id] = track;
            switch (kind.Value)
            {
                case RadioSimClipKind.Song: set.Songs.Add(clip); break;
                case RadioSimClipKind.Host: set.Hosts.Add(clip); break;
                case RadioSimClipKind.Ident: set.Idents.Add(clip); break;
                case RadioSimClipKind.Ad: set.Ads.Add(clip); break;
                case RadioSimClipKind.News: set.News.Add(clip); break;
            }
        }
        return set;
    }

    private static RadioSimClipKind? ClassifySimulationKind(RadioStationTrack track)
    {
        string kind = track.Kind;
        string title = track.Title;
        if (kind.Equals("Song", StringComparison.OrdinalIgnoreCase)) return RadioSimClipKind.Song;
        if (kind.Contains("News", StringComparison.OrdinalIgnoreCase)) return RadioSimClipKind.News;
        if (kind.Contains("Ad", StringComparison.OrdinalIgnoreCase)) return RadioSimClipKind.Ad;
        if (kind.Contains("Stinger", StringComparison.OrdinalIgnoreCase)
            || kind.Contains("Ident", StringComparison.OrdinalIgnoreCase)
            || kind.Contains("Jingle", StringComparison.OrdinalIgnoreCase)
            || title.Contains("stinger", StringComparison.OrdinalIgnoreCase)
            || title.Contains("ident", StringComparison.OrdinalIgnoreCase)
            || title.Contains("jingle", StringComparison.OrdinalIgnoreCase))
            return RadioSimClipKind.Ident;
        if (kind.Contains("Host", StringComparison.OrdinalIgnoreCase)
            || kind.Contains("DJ", StringComparison.OrdinalIgnoreCase))
            return RadioSimClipKind.Host;
        if (kind.Contains("Chatter", StringComparison.OrdinalIgnoreCase) || track.IsChatter)
            return RadioSimClipKind.Ident;
        return null;
    }

    private static RadioBroadcastPlan BuildSimulationPlan(
        SimulationSourceSet sources,
        double targetSeconds,
        int seed,
        RadioSimHistory? history = null)
    {
        var options = new RadioSimOptions
        {
            TargetDurationSeconds = targetSeconds,
            Seed = seed,
        };
        return RadioMixPlanner.BuildPlan(
            sources.Songs,
            sources.Hosts,
            sources.Idents,
            sources.Ads,
            sources.News,
            options,
            clip => LoadSimulationMarkers(clip, sources),
            history);
    }

    private static AwcMarkerTrack? LoadSimulationMarkers(RadioSimClip clip, SimulationSourceSet sources)
    {
        if (!sources.Tracks.TryGetValue(clip.Id, out var track)) return null;
        if (track.BankRow?.Entry is not { } entry) return null;
        try
        {
            var data = RageResource.ReadAll(
                Path.Combine(sources.GameRoot, entry.Archive), entry.ToCarved());
            if (AwcFile.Parse(data, data.Length) is not { } awc) return null;
            var markerTracks = awc.ReadMarkerTracks(data);
            return markerTracks.FirstOrDefault(t => t.StreamIndex == track.StreamIndex)
                ?? markerTracks.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, DecodedAudio> DecodeSimulationClips(
        IReadOnlyList<RadioBroadcastEvent> events,
        SimulationSourceSet sources,
        string root,
        CancellationToken ct)
    {
        var result = new Dictionary<string, DecodedAudio>(StringComparer.Ordinal);
        foreach (var clip in events.Select(e => e.Clip).DistinctBy(c => c.Id))
        {
            ct.ThrowIfCancellationRequested();
            if (!sources.Tracks.TryGetValue(clip.Id, out var track)) continue;
            if (track.BankRow?.Entry is not { } entry) continue;
            try
            {
                var data = RageResource.ReadAll(Path.Combine(root, entry.Archive), entry.ToCarved());
                ct.ThrowIfCancellationRequested();
                var decoded = AwcDecoder.Decode(data, ct);
                DecodedAudio? audio = track.StreamId != 0
                    ? decoded.FirstOrDefault(a => a.StreamId == track.StreamId)
                    : null;
                audio ??= decoded.ElementAtOrDefault(track.StreamIndex);
                audio ??= decoded.FirstOrDefault();
                if (audio is not null)
                    result[clip.Id] = audio;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
            }
        }
        return result;
    }

    private sealed class SimulationSourceSet
    {
        public string GameRoot { get; set; } = string.Empty;
        public List<RadioSimClip> Songs { get; } = [];
        public List<RadioSimClip> Hosts { get; } = [];
        public List<RadioSimClip> Idents { get; } = [];
        public List<RadioSimClip> Ads { get; } = [];
        public List<RadioSimClip> News { get; } = [];
        public Dictionary<string, RadioStationTrack> Tracks { get; } = new(StringComparer.Ordinal);
    }

    [RelayCommand]
    private void NextRadioTrack()
    {
        if (!IsRadioPlaying || _radioQueue.Count == 0)
            return;
        _radioQueueIndex = (_radioQueueIndex + 1) % _radioQueue.Count;
        PlayCurrentRadioItem();
    }

    [RelayCommand]
    private void PrevRadioTrack()
    {
        if (!IsRadioPlaying || _radioQueue.Count == 0)
            return;
        _radioQueueIndex = (_radioQueueIndex - 1 + _radioQueue.Count) % _radioQueue.Count;
        PlayCurrentRadioItem();
    }

    public void NotifyTrackEnded()
    {
        if (!IsRadioPlaying || _radioQueue.Count == 0)
            return;
        _radioQueueIndex = (_radioQueueIndex + 1) % _radioQueue.Count;
        PlayCurrentRadioItem();
    }

    public void NotifyPlaybackUnavailable()
    {
        if (!IsRadioPlaying)
            return;
        NowPlayingText = "This track could not be played.";
        StopRadio();
    }

    private void PlayCurrentRadioItem()
    {
        if (_radioQueueIndex < 0 || _radioQueueIndex >= _radioQueue.Count)
        {
            StopRadio();
            return;
        }

        var item = _radioQueue[_radioQueueIndex];
        NowPlayingText = item.NowPlayingText;
        QueuePositionText = $"{_radioQueueIndex + 1:N0} / {_radioQueue.Count:N0}";
        PlaybackRequested?.Invoke(item);
    }

    partial void OnShuffleRadioChanged(bool value)
    {
        if (IsRadioPlaying)
            _ = RebuildRadioQueueAsync();
    }

    partial void OnIncludeAdsChanged(bool value)
    {
        if (IsRadioPlaying)
            _ = RebuildRadioQueueAsync();
    }

    private async Task RebuildRadioQueueAsync()
    {
        if (!IsRadioPlaying)
            return;

        var current = _radioQueueIndex >= 0 && _radioQueueIndex < _radioQueue.Count
            ? _radioQueue[_radioQueueIndex]
            : null;
        var catalogTracks = CurrentCatalogTracks();
        if (catalogTracks.Count > 0)
        {
            var catalogQueue = BuildCatalogRadioQueue(catalogTracks, IncludeAds);
            if (catalogQueue.Count == 0)
            {
                StopRadio();
                return;
            }
            int catalogIndex = current is null
                ? 0
                : catalogQueue.FindIndex(x => x.StreamId == current.StreamId && x.Title == current.Title);
            _radioQueue = catalogQueue;
            _radioQueueIndex = catalogIndex >= 0 ? catalogIndex : 0;
            IsRadioPlaying = true;
            PlayCurrentRadioItem();
            return;
        }

        var songs = SongsForCurrentScope().ToList();
        if (songs.Count == 0)
        {
            StopRadio();
            return;
        }

        var cts = new CancellationTokenSource();
        _radioCts?.Cancel();
        _radioCts?.Dispose();
        _radioCts = cts;
        int generation = ++_radioGeneration;
        try
        {
            var root = _gameRoot();
            var queue = await Task.Run(
                () => BuildRadioQueue(songs, root, IncludeAds, ShuffleRadio, cts.Token),
                cts.Token);
            if (cts.IsCancellationRequested || generation != _radioGeneration)
                return;
            if (queue.Count == 0)
            {
                StopRadio();
                return;
            }

            int index = current is null
                ? 0
                : queue.FindIndex(x => x.StreamId == current.StreamId && x.IsChatter == current.IsChatter);
            _radioQueue = queue;
            _radioQueueIndex = index >= 0 ? index : 0;
            PlayCurrentRadioItem();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StopRadio();
            NowPlayingText = $"Radio queue failed: {ex.Message}";
        }
    }

    private static List<RadioQueueItem> BuildRadioQueue(
        IReadOnlyList<RadioSongItem> songs,
        string root,
        bool includeAds,
        bool shuffle,
        CancellationToken ct)
    {
        var random = shuffle ? new Random() : null;
        var songItems = songs
            .Where(s => s.BankRow is not null)
            .Select(s => new RadioQueueItem(s.DisplayName, s.Artist, s.BankRow!, s.StreamId, s.StreamIndex, false))
            .ToList();
        if (random is not null)
            Shuffle(songItems, random);

        if (!includeAds)
            return songItems;

        var chatter = BuildChatterPool(songs, root, random, ct);
        if (chatter.Count == 0)
            return songItems;

        var queue = new List<RadioQueueItem>(songItems.Count + chatter.Count);
        int chatterIndex = 0;
        for (int i = 0; i < songItems.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            queue.Add(songItems[i]);
            if ((i + 1) % 2 == 0)
                queue.Add(chatter[chatterIndex++ % chatter.Count]);
        }
        return queue;
    }

    private static void Shuffle<T>(IList<T> items, Random random)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    private static List<RadioQueueItem> BuildChatterPool(
        IReadOnlyList<RadioSongItem> songs,
        string root,
        Random? random,
        CancellationToken ct)
    {
        var result = new List<RadioQueueItem>();
        var seenBanks = new HashSet<string>(StringComparer.Ordinal);
        var seenIds = songs.Select(s => s.StreamId).ToHashSet();
        int ordinal = 0;
        foreach (var song in songs)
        {
            ct.ThrowIfCancellationRequested();
            if (song.BankRow is not { } row || row.Entry is not { } entry)
                continue;
            string key = FavoritesStore.KeyOf(entry);
            if (!seenBanks.Add(key))
                continue;
            if (entry.Size > 64UL * 1024 * 1024)
                continue;

            byte[] data;
            try
            {
                data = RageResource.ReadAll(Path.Combine(root, entry.Archive), entry.ToCarved());
            }
            catch
            {
                continue;
            }

            var infos = AwcFile.ReadStreamInfos(data);
            for (int i = 0; i < infos.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var info = infos[i];
                if (info.Id == 0 || seenIds.Contains(info.Id))
                    continue;
                if (info.Seconds is < 2f or > 60f)
                    continue;
                ordinal++;
                result.Add(new RadioQueueItem(
                    $"Chatter / Ad {ordinal:D2}",
                    null,
                    row,
                    info.Id,
                    i,
                    true));
            }
        }

        if (random is not null)
            Shuffle(result, random);
        return result;
    }

    [RelayCommand]
    private void RenameSelectedBankToStation()
    {
        if (SelectedBank is not { } bank || SelectedStation is not { } station)
            return;

        var key = bank.Row.FavoriteKey ?? FavoritesStore.KeyOf(bank.Entry);
        _favorites.SetLabel(key, station.DisplayName);
        RefreshTagsInPlace();
        _status($"Renamed {bank.Entry.Name} to {station.DisplayName}");
    }

    [RelayCommand]
    private void LabelSelectedBankAsHost()
    {
        if (SelectedBank is not { } bank || SelectedStation is not { } station)
            return;

        var key = bank.Row.FavoriteKey ?? FavoritesStore.KeyOf(bank.Entry);
        _favorites.SetLabel(key, $"{station.DisplayName} Host Voice Lines");
        RefreshTagsInPlace();
        _status($"Labeled {bank.Entry.Name} as host lines for {station.DisplayName}");
    }

    [RelayCommand]
    private void ShowStationPlaylist()
    {
        if (SelectedStation is null)
            return;

        _suppressStationClear = true;
        try
        {
            if (SelectedGroup is not null && SelectedGroup != Groups[0])
                SelectedGroup = Groups[0];
        }
        finally
        {
            _suppressStationClear = false;
        }
        RefreshSelectedStationPlaylist();
    }

    partial void OnSearchChanged(string value)
    {
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        var cts = _filterCts = new CancellationTokenSource();
        var token = cts.Token;
        _ = Task.Delay(120, token).ContinueWith(
            _ => Avalonia.Threading.Dispatcher.UIThread.Post(ApplyFilter),
            token,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            TaskScheduler.Default);
    }

    partial void OnStationSearchChanged(string value) => ApplyStationFilter();

    public void Activate()
    {
        var allEntries = _index();
        var root = _gameRoot();
        if (allEntries.Count == 0)
        {
            StopRadio();
            _allBanks.Clear();
            _allStations.Clear();
            _allSongs.Clear();
            _songByStreamId = [];
            _songsByBankKey = new(StringComparer.Ordinal);
            _songsByStation = new(StringComparer.OrdinalIgnoreCase);
            _catalogRowCache = [];
            _catalogTracksByStation = new(StringComparer.OrdinalIgnoreCase);
            _catalogStationByDisplay = new(StringComparer.OrdinalIgnoreCase);
            ResetHostState();
            _stationsLoaded = false;
            _songsLoaded = false;
            _songsFromCache = false;
            UpdateGroupCounts();
            SelectedBank = null;
            SelectedStation = null;
            SelectedSong = null;
            SelectedStationTrack = null;
            IsStationPlaylistMode = false;
            StationTracks = [];
            StationPlaylistInfo = string.Empty;
            StationCount = 0;
            StationFilterEmpty = false;
            StationFilterHint = string.Empty;
            Banks = [];
            Stations = [];
            Songs = [];
            ListInfo = "0 banks";
            SongInfo = "No songs loaded yet.";
            return;
        }

        if (!_metaLoaded)
        {
            _metaCache = AudioMetaCache.Load();
            _metaLoaded = true;
        }

        if (_loadedEntryCount != allEntries.Count || !string.Equals(_loadedRoot, root, StringComparison.OrdinalIgnoreCase))
        {
            StopRadio();
            _songsCts?.Cancel();
            _songsCts?.Dispose();
            _songsCts = null;
            _songsLoaded = false;
            _songsFromCache = false;
            _allSongs.Clear();
            _songByStreamId = [];
            _songsByBankKey = new(StringComparer.Ordinal);
            _songsByStation = new(StringComparer.OrdinalIgnoreCase);
            _catalogRowCache = [];
            _catalogTracksByStation = new(StringComparer.OrdinalIgnoreCase);
            _catalogStationByDisplay = new(StringComparer.OrdinalIgnoreCase);
            ResetHostState();
            IsStationPlaylistMode = false;
            StationTracks = [];
            StationPlaylistInfo = string.Empty;
            SelectedStationTrack = null;
            BuildAllBanks(allEntries);
            _loadedEntryCount = allEntries.Count;
            _loadedRoot = root;
            _stationsLoaded = false;
            UpdateGroupCounts();
            ApplyFilter();
            if (IsSongsMode)
                ApplySongFilter();
        }

        if (!IsScanning && !_songsFromCache && CountUncached() > 0)
            _ = ScanMissingAsync(force: false);

        if (!_stationsLoaded)
            EnsureStations(root, allEntries);

        EnsureSongsLoaded();
    }

    [RelayCommand]
    private void Rescan()
    {
        RadioSongCache.Delete();
        _forceSongRescan = true;
        _songsCts?.Cancel();
        _songsCts?.Dispose();
        _songsCts = null;
        _songsLoaded = false;
        _songsFromCache = false;
        _allSongs.Clear();
        _songByStreamId = [];
        _songsByBankKey = new(StringComparer.Ordinal);
        _songsByStation = new(StringComparer.OrdinalIgnoreCase);
        _catalogTracksByStation = new(StringComparer.OrdinalIgnoreCase);
        _stationTracksByStation = new(StringComparer.OrdinalIgnoreCase);
        _stationTracksFull = [];
        StationTracks = [];
        StationPlaylistInfo = string.Empty;
        SelectedStationTrack = null;
        UpdateGroupCounts();
        ApplySongFilter();
        UpdateStationBankCounts();
        EnsureSongsLoaded();

        if (!IsScanning)
            _ = ScanMissingAsync(force: true);
    }

    [RelayCommand]
    private void CancelScan() => _scanCts?.Cancel();

    private void BuildAllBanks(IReadOnlyList<IndexEntry> allEntries)
    {
        var list = new List<RadioBankItem>();
        _audioEntryByKey.Clear();
        foreach (var e in allEntries)
        {
            if (e.Category != AssetCategory.Audio)
                continue;

            string key = FavoritesStore.KeyOf(e);
            _audioEntryByKey[key] = e;
            var row = RowItem.ForEntry(e);
            var meta = _metaCache.TryGetValue(key, out var cached) && cached.Size == e.Size
                ? cached
                : new AudioEntryMeta(e.Size, AudioGroup.Unknown, 0, 0, 0, 0, 0, AwcFeatures.None);

            var kind = RadioMetadata.Classify(e.Size, meta.StreamCount, meta.Group);
            if (kind is null && !RadioMetadata.LooksLikeHostCandidate(meta.StreamCount, meta.Group))
                continue;

            var item = new RadioBankItem
            {
                Row = row,
                Entry = e,
                Kind = kind ?? RadioBankKind.Host,
                Meta = meta,
            };
            item.SyncTags(_favorites, TagVisibilitySettings.Shared);
            list.Add(item);
        }
        _allBanks = list;
        UpdateStationBankCounts();
    }

    private int CountUncached()
    {
        int missing = 0;
        foreach (var e in _index())
        {
            if (!NeedsRadioMeta(e))
                continue;
            var key = FavoritesStore.KeyOf(e);
            if (!_metaCache.TryGetValue(key, out var cached) || cached.Size != e.Size)
                missing++;
        }
        return missing;
    }

    private static bool NeedsRadioMeta(IndexEntry e) =>
        e.Category == AssetCategory.Audio
        && (e.Size >= RadioMetadata.MinBankSize
            || Path.GetFileName(e.Archive).Equals("audio.rpf", StringComparison.OrdinalIgnoreCase));

    private async Task ScanMissingAsync(bool force)
    {
        var root = _gameRoot();
        if (string.IsNullOrWhiteSpace(root))
            return;

        var entries = _index()
            .Where(NeedsRadioMeta)
            .ToList();
        if (entries.Count == 0)
            return;

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = _scanCts = new CancellationTokenSource();
        var ct = cts.Token;

        if (force)
        {
            foreach (var e in entries)
                _metaCache.Remove(FavoritesStore.KeyOf(e));
        }

        IsScanning = true;
        ScanProgress = 0;
        ScanStatus = $"Scanning headers for {entries.Count:N0} radio candidate banks...";
        _status(ScanStatus);

        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (_disposed || ct.IsCancellationRequested) return;
            ScanProgress = p.Total > 0 ? 100.0 * p.Done / p.Total : 100.0;
            ScanStatus = $"Analyzing radio bank headers: {p.Done:N0} / {p.Total:N0}";
        });

        try
        {
            int scanned = await AudioMetaCache.ScanMissingAsync(root, entries, _metaCache, progress, ct);
            if (_disposed || ct.IsCancellationRequested) return;

            BuildAllBanks(_index());
            UpdateGroupCounts();
            ApplyFilter();
            ScanStatus = $"Classified {scanned:N0} radio candidate headers.";
            _status(ScanStatus);
        }
        catch (OperationCanceledException)
        {
            ScanStatus = "Radio header scan cancelled.";
            _status(ScanStatus);
        }
        catch (Exception ex)
        {
            ScanStatus = $"Radio header scan failed: {ex.Message}";
            _status(ScanStatus);
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void UpdateGroupCounts()
    {
        int music = 0, mix = 0, hosts = 0;
        foreach (var bank in _allBanks)
        {
            switch (bank.Kind)
            {
                case RadioBankKind.Mix:
                    mix++;
                    break;
                case RadioBankKind.Host:
                    if (IsUnassignedHostBank(bank))
                        hosts++;
                    break;
                default:
                    music++;
                    break;
            }
        }

        Groups[0].Count = _allBanks.Count;
        Groups[1].Count = music;
        Groups[2].Count = mix;
        Groups[3].Count = hosts;
        Groups[4].Count = SongsInCurrentScopeCount();
    }

    private static bool IsUnassignedHostBank(RadioBankItem bank) =>
        bank.Kind == RadioBankKind.Host
        && !bank.HasCustomLabel
        && RadioMetadata.LooksLikeHostAnchorShape(
            bank.Entry.Size,
            bank.Meta.StreamCount,
            bank.Meta.Group,
            bank.Meta.MaxTrackSeconds);

    private void RebuildSongIndexes()
    {
        _songByStreamId = _allSongs
            .GroupBy(s => s.StreamId)
            .ToDictionary(g => g.Key, g => g.First());
        _songsByBankKey = _allSongs
            .GroupBy(s => s.BankKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.StreamIndex).ToList(), StringComparer.Ordinal);

        _songsByStation = new Dictionary<string, List<RadioSongItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var station in _allStations)
        {
            var linked = new List<RadioSongItem>();
            var seen = new HashSet<uint>();
            foreach (var bank in _allBanks)
            {
                if (!string.Equals(bank.CustomLabel, station.DisplayName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!_songsByBankKey.TryGetValue(bank.Row.FavoriteKey ?? FavoritesStore.KeyOf(bank.Entry), out var bankSongs))
                    continue;
                foreach (var song in bankSongs)
                    if (seen.Add(song.StreamId))
                        linked.Add(song);
            }
            if (linked.Count > 0)
            {
                linked.Sort((a, b) => a.StreamIndex.CompareTo(b.StreamIndex));
                _songsByStation[station.DisplayName] = linked;
            }
        }

        RebuildCatalogStationMap();
    }

    public RadioSongItem? FindSongByStreamId(uint streamId) =>
        _songByStreamId.TryGetValue(streamId, out var song) ? song : null;

    private IReadOnlyList<RadioSongItem> SongsForCurrentScope()
    {
        if (IsSongsMode && Songs.Count > 0)
            return Songs;
        if (SelectedStation is { } station)
            return _songsByStation.TryGetValue(station.DisplayName, out var stationSongs) ? stationSongs : [];
        if (SelectedBank is { } bank
            && _songsByBankKey.TryGetValue(bank.Row.FavoriteKey ?? FavoritesStore.KeyOf(bank.Entry), out var bankSongs))
            return bankSongs;
        return _allSongs;
    }

    private void RefreshSelectedStationPlaylist()
    {
        if (SelectedStation is { } station)
        {
            var tracks = EnsureCatalogStationTracks(station);
            if (tracks.Count > 0)
            {
                _stationTracksFull = [.. tracks];
                IsSongsMode = false;
                IsStationPlaylistMode = true;
                ApplyStationTrackView();
                return;
            }
        }

        if (IsStationPlaylistMode)
        {
            IsStationPlaylistMode = false;
            _stationTracksFull = [];
            StationTracks = [];
            StationPlaylistInfo = string.Empty;
            SelectedStationTrack = null;
        }
    }

    private void RebuildCatalogStationMap()
    {
        _catalogStationByDisplay = new Dictionary<string, RadioCatalogStation>(StringComparer.OrdinalIgnoreCase);
        _stationTracksByStation = new Dictionary<string, List<RadioStationTrack>>(StringComparer.OrdinalIgnoreCase);
        if (_catalog is null || _allStations.Count == 0)
            return;

        _songsByHashB = _allSongs
            .GroupBy(s => s.HashB)
            .ToDictionary(g => g.Key, g => g.First());
        _audioEntryByLocation = _index()
            .Where(e => e.Category == AssetCategory.Audio)
            .GroupBy(e => (e.Archive, e.Offset))
            .ToDictionary(g => g.Key, g => g.First());

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var station in _allStations)
        {
            var catalogStation = MatchCatalogStation(station, used);
            if (catalogStation is null)
                continue;
            _catalogStationByDisplay[station.DisplayName] = catalogStation;
            used.Add(catalogStation.Key);
        }
    }

    private IReadOnlyList<RadioStationTrack> EnsureCatalogStationTracks(RadioStationItem station)
    {
        if (_stationTracksByStation.TryGetValue(station.DisplayName, out var cached))
            return cached;

        var tracks = new List<RadioStationTrack>();
        if (_catalogStationByDisplay.TryGetValue(station.DisplayName, out var catalogStation))
        {
            if (!_catalogTracksByStation.TryGetValue(station.DisplayName, out var catalogTracks))
            {
                catalogTracks = BuildCatalogStationTracks(catalogStation);
                if (catalogTracks.Count > 0)
                    _catalogTracksByStation[station.DisplayName] = catalogTracks;
            }
            tracks.AddRange(catalogTracks);
        }

        if (!_hostBanksLoaded)
            RebuildHostBanks();
        if (_hostTracksByStation.TryGetValue(station.DisplayName, out var hostTracks))
            tracks.AddRange(hostTracks);

        if (tracks.Count == 0)
            return [];

        for (int i = 0; i < tracks.Count; i++)
        {
            if (tracks[i].Number != i + 1)
                tracks[i] = tracks[i] with { Number = i + 1 };
        }

        _stationTracksByStation[station.DisplayName] = tracks;
        station.TrackCount = tracks.Count;
        return tracks;
    }

    private void ApplyStationTrackView()
    {
        if (!IsStationPlaylistMode || _stationTracksFull.Count == 0)
        {
            StationTracks = [];
            StationPlaylistInfo = IsStationPlaylistMode
                ? $"{SelectedStation?.DisplayName ?? "Station"} - no playlist entries"
                : string.Empty;
            return;
        }

        IEnumerable<RadioStationTrack> source = StationKindFilter switch
        {
            "Songs Only" => _stationTracksFull.Where(t => !t.IsChatter),
            "Host Lines" => _stationTracksFull.Where(t => t.Kind == "Host"),
            "Chatter & Ads" => _stationTracksFull.Where(t => t.IsChatter),
            _ => _stationTracksFull,
        };

        var list = source.ToList();
        Comparison<RadioStationTrack> comparison = StationSortBy switch
        {
            "Title" => (a, b) =>
            {
                int c = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Number.CompareTo(b.Number);
            },
            "Artist" => (a, b) =>
            {
                int c = string.Compare(a.ArtistText, b.ArtistText, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Number.CompareTo(b.Number);
            },
            "Duration" => (a, b) =>
            {
                int c = a.DurationMs.CompareTo(b.DurationMs);
                return c != 0 ? c : a.Number.CompareTo(b.Number);
            },
            "Kind" => (a, b) =>
            {
                int c = string.Compare(a.Kind, b.Kind, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Number.CompareTo(b.Number);
            },
            "Size" => (a, b) =>
            {
                int c = a.SizeBytes.CompareTo(b.SizeBytes);
                return c != 0 ? c : a.Number.CompareTo(b.Number);
            },
            "Archive" => (a, b) =>
            {
                int c = string.Compare(a.Archive, b.Archive, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Number.CompareTo(b.Number);
            },
            _ => (a, b) => a.Number.CompareTo(b.Number),
        };
        list.Sort(StationSortDescending ? (a, b) => comparison(b, a) : comparison);

        var previous = SelectedStationTrack;
        StationTracks = new ObservableCollection<RadioStationTrack>(list);
        SelectedStationTrack = previous is not null && list.Contains(previous) ? previous : null;
        string name = SelectedStation?.DisplayName ?? "Station";
        StationPlaylistInfo = $"{name}  |  {list.Count:N0} of {_stationTracksFull.Count:N0} entries";
        if (IsRadioPlaying)
            _ = RebuildRadioQueueAsync();
    }
    private RadioCatalogStation? MatchCatalogStation(RadioStationItem station, HashSet<string> used)
    {
        if (_catalog is null)
            return null;

        string display = NormalizeName(station.DisplayName);
        string key = NormalizeName(station.Station.Key);
        RadioCatalogStation? best = null;
        int bestScore = 0;
        foreach (var catalogStation in _catalog.Stations)
        {
            if (used.Contains(catalogStation.Key))
                continue;
            string catalogName = NormalizeName(catalogStation.Name);
            string catalogKey = NormalizeName(catalogStation.Key);
            int score = MatchScore(display, catalogName) + MatchScore(key, catalogName)
                + MatchScore(display, catalogKey) + MatchScore(key, catalogKey);
            if (score > bestScore)
            {
                bestScore = score;
                best = catalogStation;
            }
        }
        return bestScore >= 100 ? best : null;
    }

    private static int MatchScore(string left, string right)
    {
        if (left.Length < 4 || right.Length < 4)
            return 0;
        if (left == right)
            return 1000 + left.Length;
        if (right.Contains(left, StringComparison.Ordinal))
            return 200 + left.Length;
        if (left.Contains(right, StringComparison.Ordinal))
            return 200 + right.Length;
        return 0;
    }

    private static string NormalizeName(string value)
    {
        var sb = new StringBuilder();
        foreach (char c in value)
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToUpperInvariant(c));
        string normalized = sb.ToString();
        if (normalized.StartsWith("CORERADIOSTATION", StringComparison.Ordinal))
            normalized = normalized["CORERADIOSTATION".Length..];
        if (normalized.StartsWith("RADIO", StringComparison.Ordinal) && normalized.Length > 5)
            normalized = normalized["RADIO".Length..];
        return normalized;
    }

    private (RowItem Row, int StreamIndex, ulong Size)? ResolveCatalogRow(string archive, ulong offset, uint streamId)
    {
        var key = (archive, offset, streamId);
        if (_catalogRowCache.TryGetValue(key, out var cached))
            return cached;

        string root = _gameRoot();
        if (string.IsNullOrWhiteSpace(root))
            return null;
        string path = Path.Combine(root, archive);
        if (!File.Exists(path))
            return null;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            long remaining = Math.Max(0, fs.Length - (long)offset);
            int want = (int)Math.Min(256 * 1024, remaining);
            if (want < 16)
                return null;
            fs.Position = (long)offset;
            var header = new byte[want];
            int got = 0;
            while (got < want)
            {
                int n = fs.Read(header, got, want - got);
                if (n <= 0) break;
                got += n;
            }
            if (got < 16)
                return null;

            var awc = AwcFile.Parse(header.AsSpan(0, got), remaining);
            if (awc is null)
                return null;
            var infos = AwcFile.ReadStreamInfos(header.AsSpan(0, got));
            int streamIndex = 0;
            if (streamId != 0 && infos.Length > 0)
            {
                int found = Array.FindIndex(infos, x => x.Id == streamId);
                if (found >= 0)
                    streamIndex = found;
            }

            ulong extent = awc.Extent > 0 ? (ulong)awc.Extent : 0;
            ulong size = streamIndex < infos.Length && infos[streamIndex].PayloadBytes >= 1024
                ? (ulong)infos[streamIndex].PayloadBytes
                : extent;
            if (extent > int.MaxValue)
                return null;

            IndexEntry entry;
            if (_audioEntryByLocation.TryGetValue((archive, offset), out var indexed))
            {
                entry = indexed;
                if (indexed.Size > extent)
                    extent = indexed.Size;
            }
            else
            {
                entry = new IndexEntry
                {
                    Archive = archive,
                    Offset = offset,
                    Size = extent,
                    Kind = ResourceKind.Audio,
                    Sub = infos.Length > 0 ? $"{infos.Length}st" : string.Empty,
                    Name = $"station_{offset:x}",
                    Category = AssetCategory.Audio,
                    Streams = [],
                };
            }

            var result = (RowItem.ForEntry(entry), streamIndex, size);
            _catalogRowCache[key] = result;
            return result;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
    private List<RadioStationTrack> BuildCatalogStationTracks(RadioCatalogStation station)
    {
        var tracks = new List<RadioStationTrack>();
        var seenOffsets = new HashSet<ulong>();
        int ordinal = 0;
        foreach (ulong offset in station.Members)
        {
            if (!seenOffsets.Add(offset))
                continue;
            _catalog!.RecordingsByOffset.TryGetValue(("audio.rpf", offset), out var recording);
            if (recording is null)
                continue;
            uint streamId = recording.Role == "music" && recording.HashB is { } musicHash
                ? musicHash & 0x1FFF_FFFFu
                : 0;
            var resolved = ResolveCatalogRow(recording.Archive, offset, streamId);
            RowItem? row = resolved?.Row;
            string archive = row?.Entry?.Archive ?? recording.Archive;
            ulong size = resolved?.Size ?? 0;

            if (string.Equals(recording.Role, "music", StringComparison.OrdinalIgnoreCase)
                && recording.HashB is { } hashB)
            {
                ordinal++;
                if (_songsByHashB.TryGetValue(hashB, out var song))
                {
                    tracks.Add(new RadioStationTrack(
                        ordinal,
                        song.DisplayName,
                        song.Artist,
                        "Song",
                        song.DurationMs > 0 ? song.DurationMs : recording.DurationMs ?? 0,
                        song.SizeBytes > 0 ? song.SizeBytes : size,
                        song.Archive,
                        song.BankRow ?? row,
                        song.StreamId,
                        song.StreamIndex,
                        false));
                }
                else
                {
                    string title = !string.IsNullOrWhiteSpace(recording.NativeName)
                        ? RadioMetadata.FormatStationName(recording.NativeName)
                        : $"Song {ordinal:00}";
                    string? artist = _catalog!.NamesByHash.TryGetValue(hashB, out var credit)
                        ? credit.Artist
                        : null;
                    tracks.Add(new RadioStationTrack(
                        ordinal,
                        title,
                        artist,
                        "Song",
                        recording.DurationMs ?? 0,
                        size,
                        archive,
                        row,
                        hashB & 0x1FFF_FFFFu,
                        resolved?.StreamIndex ?? 0,
                        false));
                }
            }
            else if (recording.Role is "non-song" or "premixed")
            {
                ordinal++;
                string title = !string.IsNullOrWhiteSpace(recording.NativeName)
                    ? recording.NativeName
                    : $"Chatter / Ad {ordinal:00}";
                string kind = !string.IsNullOrWhiteSpace(recording.ForSong)
                    ? "Host"
                    : recording.DurationMs is > 30_000
                        ? "Ad"
                        : recording.Role is "premixed"
                            ? "Chatter"
                            : "Host";
                tracks.Add(new RadioStationTrack(
                    ordinal,
                    title,
                    null,
                    kind,
                    recording.DurationMs ?? 0,
                    size,
                    archive,
                    row,
                    0,
                    resolved?.StreamIndex ?? 0,
                    true,
                    recording.ForSong));
            }
        }
        return tracks;
    }

    private IReadOnlyList<RadioStationTrack> CurrentCatalogTracks()
    {
        if (IsStationPlaylistMode)
            return StationTracks;
        if (SelectedStation is { } station
            && _stationTracksByStation.TryGetValue(station.DisplayName, out var tracks))
            return tracks;
        return [];
    }
    private static List<RadioQueueItem> BuildCatalogRadioQueue(IReadOnlyList<RadioStationTrack> tracks, bool includeNonSongs = true)
    {
        var result = new List<RadioQueueItem>(tracks.Count);
        foreach (var track in tracks)
        {
            if (!includeNonSongs && track.IsChatter)
                continue;
            if (track.BankRow is not { } row)
                continue;
            result.Add(new RadioQueueItem(
                track.Title,
                track.Artist,
                row,
                track.StreamId,
                track.StreamIndex,
                track.IsChatter));
        }
        return result;
    }
    private IReadOnlyList<RadioSongItem> SongViewSource()
    {
        if (SelectedStation is { } station)
            return _songsByStation.TryGetValue(station.DisplayName, out var stationSongs) ? stationSongs : [];
        return _allSongs;
    }

    private int SongsInCurrentScopeCount() => SongViewSource().Count;

    public void ApplyFilter()
    {
        if (_allBanks.Count == 0)
        {
            SelectedBank = null;
            Banks = [];
            StationFilterEmpty = false;
            StationFilterHint = string.Empty;
            ListInfo = "0 banks";
            return;
        }

        var selectedKind = SelectedGroup?.Kind;
        bool hostCandidatesView = SelectedGroup?.IsHostCandidatesView == true;
        var needle = Search.Trim();
        bool hasSearch = needle.Length > 0;
        bool onlyUntagged = OnlyUntagged;

        var filtered = new List<RadioBankItem>();
        foreach (var bank in _allBanks)
        {
            if (selectedKind is { } kind && bank.Kind != kind)
                continue;
            if (hostCandidatesView && !IsUnassignedHostBank(bank))
                continue;
            if (onlyUntagged && bank.HasCustomTag)
                continue;
            if (hasSearch
                && !bank.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !bank.Entry.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !bank.ArchiveText.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !bank.KindText.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !bank.TypeText.Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;

            filtered.Add(bank);
        }

        var station = SelectedStation;
        if (!hostCandidatesView && station is not null)
        {
            filtered = filtered
                .Where(b => string.Equals(b.CustomLabel, station.DisplayName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        Comparison<RadioBankItem> cmp = SortBy switch
        {
            "Tracks (Most)" => (a, b) =>
            {
                int c = b.Meta.StreamCount.CompareTo(a.Meta.StreamCount);
                return c != 0 ? c : b.Entry.Size.CompareTo(a.Entry.Size);
            },
            "Name" => (a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase),
            "Offset (Clusters)" => (a, b) =>
            {
                int c = string.Compare(a.Entry.Archive, b.Entry.Archive, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Entry.Offset.CompareTo(b.Entry.Offset);
            },
            _ => (a, b) => b.Entry.Size.CompareTo(a.Entry.Size),
        };
        if (hostCandidatesView)
        {
            filtered.Sort((a, b) =>
            {
                int c = string.Compare(a.Entry.Archive, b.Entry.Archive, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Entry.Offset.CompareTo(b.Entry.Offset);
            });
        }
        else
        {
            filtered.Sort(cmp);
        }

        var prev = SelectedBank;
        var prevKey = prev?.Row.FavoriteKey;
        Banks = new ObservableCollection<RadioBankItem>(filtered);

        RadioBankItem? restore = null;
        if (prev is not null && filtered.Contains(prev))
            restore = prev;
        else if (prevKey is not null)
            restore = filtered.FirstOrDefault(b => string.Equals(b.Row.FavoriteKey, prevKey, StringComparison.Ordinal));

        if (restore is not null)
            SelectedBank = restore;
        else if (!hostCandidatesView && station is not null && filtered.Count > 0)
            SelectedBank = filtered[0];
        else if (SelectedBank is not null && !filtered.Contains(SelectedBank))
            SelectedBank = null;

        StationFilterEmpty = !hostCandidatesView && station is not null && filtered.Count == 0;
        StationFilterHint = StationFilterEmpty ? $"No bank labeled '{station!.DisplayName}' yet" : string.Empty;
        ListInfo = hostCandidatesView
            ? $"{filtered.Count:N0} unassigned host candidate(s)"
            : $"{filtered.Count:N0} banks";
    }

    private const int HeaderProbeBytes = 1 << 20;
    private const int NestedScanChunkBytes = 8 << 20;
    private const int MaxNestedAWCBytes = 64 << 20;

    private readonly record struct PlayableBank(RowItem Row, int StreamIndex, long PayloadBytes, ulong BankSize, int StreamCount, string BankKey);

    private void EnsureSongsLoaded()
    {
        if (_songsLoaded || _songsCts is not null || _disposed)
            return;
        var entries = _index();
        var root = _gameRoot();
        if (entries.Count == 0 || string.IsNullOrWhiteSpace(root))
        {
            _songsLoaded = true;
            SongInfo = "No indexed entries loaded yet.";
            return;
        }
        if (!_forceSongRescan && TryLoadSongsFromCache(root, entries))
            return;
        _forceSongRescan = false;
        var cts = _songsCts = new CancellationTokenSource();
        _ = LoadSongsAsync(root, entries, cts);
    }

    private bool TryLoadSongsFromCache(string root, IReadOnlyList<IndexEntry> entries)
    {
        string? archive = FindRadioArchive(entries);
        if (archive is null)
            return false;
        string archivePath = Path.Combine(root, archive);
        var cache = RadioSongCache.Load();
        if (cache is null
            || !string.Equals(cache.Archive, archive, StringComparison.OrdinalIgnoreCase)
            || !RadioSongCache.Matches(cache, archivePath))
        {
            RadioSongCache.Delete();
            return false;
        }

        var songs = new List<RadioSongItem>(cache.Songs.Count);
        foreach (var cached in cache.Songs)
        {
            if (cached.Bank is null)
                continue;
            var entry = cached.Bank.ToEntry();
            var row = RowItem.ForEntry(entry);
            string? artist = cached.Artist;
            if (_catalog is not null
                && _catalog.NamesByHash.TryGetValue(cached.HashB, out var credit)
                && !string.IsNullOrWhiteSpace(credit.Artist))
                artist = credit.Artist;
            songs.Add(new RadioSongItem(
                Name: cached.Name,
                Artist: artist,
                HashB: cached.HashB,
                StreamId: cached.StreamId,
                DurationMs: cached.DurationMs,
                SizeBytes: cached.SizeBytes,
                Archive: string.IsNullOrWhiteSpace(cached.Archive) ? entry.Archive : cached.Archive,
                BankKey: string.IsNullOrWhiteSpace(cached.BankKey) ? FavoritesStore.KeyOf(entry) : cached.BankKey,
                BankRow: row,
                StreamIndex: cached.StreamIndex));
        }

        if (songs.Count == 0)
        {
            RadioSongCache.Delete();
            return false;
        }

        _allSongs = songs;
        _songsLoaded = true;
        _songsFromCache = true;
        RebuildSongIndexes();
        UpdateGroupCounts();
        ApplySongFilter();
        UpdateStationBankCounts();
        RefreshSelectedStationPlaylist();
        SongScanProgress = 100;
        SongScanStatus = $"Loaded {songs.Count:N0} cached resolved song(s).";
        SongInfo = SongScanStatus;
        SongsLoaded?.Invoke();
        _status(SongScanStatus);
        return true;
    }

    private static string? FindRadioArchive(IReadOnlyList<IndexEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.Category == AssetCategory.Audio
                && Path.GetFileName(entry.Archive).Equals("audio.rpf", StringComparison.OrdinalIgnoreCase))
                return entry.Archive;
        }
        return null;
    }

    private static RadioSongCacheFile? BuildSongCache(string root, IReadOnlyList<IndexEntry> entries, IReadOnlyList<RadioSongItem> songs)
    {
        string? archive = FindRadioArchive(entries);
        if (archive is null)
            return null;
        string archivePath = Path.Combine(root, archive);
        if (!File.Exists(archivePath))
            return null;
        var info = new FileInfo(archivePath);
        var cache = new RadioSongCacheFile
        {
            Archive = archive,
            ArchiveLength = info.Length,
            ArchiveStampTicks = info.LastWriteTimeUtc.Ticks,
        };
        foreach (var song in songs)
        {
            if (song.BankRow?.Entry is not { } entry)
                continue;
            cache.Songs.Add(new RadioSongCacheSong
            {
                Name = song.Name,
                Artist = song.Artist,
                HashB = song.HashB,
                StreamId = song.StreamId,
                DurationMs = song.DurationMs,
                SizeBytes = song.SizeBytes,
                Archive = song.Archive,
                BankKey = song.BankKey,
                StreamIndex = song.StreamIndex,
                Bank = new RadioSongCacheEntry
                {
                    Archive = entry.Archive,
                    Offset = entry.Offset,
                    Size = entry.Size,
                    Kind = (int)entry.Kind,
                    Sub = entry.Sub,
                    Name = entry.Name,
                    Tag = entry.Tag,
                    Category = (int)entry.Category,
                    Streams = [.. entry.Streams.Select(s => new RadioSongCacheStream
                    {
                        Offset = s.Offset,
                        Csize = s.Csize,
                        Usize = s.Usize,
                    })],
                },
            });
        }
        return cache.Songs.Count > 0 ? cache : null;
    }

    private static void SaveSongCache(string root, IReadOnlyList<IndexEntry> entries, IReadOnlyList<RadioSongItem> songs)
    {
        var cache = BuildSongCache(root, entries, songs);
        if (cache is not null)
            RadioSongCache.Save(cache);
    }
    private async Task LoadSongsAsync(string root, IReadOnlyList<IndexEntry> entries, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        IsLoadingSongs = true;
        SongScanProgress = 0;
        SongScanStatus = "Locating native song and music configs...";
        SongInfo = SongScanStatus;
        _status(SongScanStatus);

        var progress = new Progress<(string Status, double Percent)>(p =>
        {
            if (_disposed || ct.IsCancellationRequested) return;
            SongScanStatus = p.Status;
            SongScanProgress = p.Percent;
        });

        try
        {
            var songs = await Task.Run(() => BuildSongs(root, entries, _catalog, ct, progress), ct);
            if (ct.IsCancellationRequested || _disposed)
                return;

            _allSongs = songs;
            _songsLoaded = true;
            _songsFromCache = false;
            RebuildSongIndexes();
            UpdateGroupCounts();
            ApplySongFilter();
            UpdateStationBankCounts();
            RefreshSelectedStationPlaylist();
            SongScanStatus = $"Resolved {songs.Count:N0} playable song(s).";
            SongScanProgress = 100;
            SongsLoaded?.Invoke();
            _ = Task.Run(() => SaveSongCache(root, entries, songs));
            _status(SongScanStatus);
        }
        catch (OperationCanceledException)
        {
            SongScanStatus = "Song scan cancelled.";
            _status(SongScanStatus);
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                SongScanStatus = $"Song scan failed: {ex.Message}";
                _status(SongScanStatus);
            }
        }
        finally
        {
            IsLoadingSongs = false;
            if (ReferenceEquals(_songsCts, cts))
                _songsCts = null;
            cts.Dispose();
        }
    }

    private static List<RadioSongItem> BuildSongs(
        string root,
        IReadOnlyList<IndexEntry> entries,
        RadioCatalogData? catalog,
        CancellationToken ct,
        IProgress<(string Status, double Percent)>? progress)
    {
        var audioEntries = entries
            .Where(e => e.Archive.Equals("audio.rpf", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var binaryEntries = audioEntries
            .Where(e => e.Category == AssetCategory.Binary && e.Size >= 64 * 1024 && e.Size <= 64UL * 1024 * 1024)
            .OrderByDescending(e => e.Size)
            .ToList();

        progress?.Report(("Locating game song config...", 1));
        byte[]? gameConfig = null;
        int gameSongCount = 0;
        foreach (var entry in binaryEntries)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var data = RageResource.ReadAll(Path.Combine(root, entry.Archive), entry.ToCarved());
                var parsedSongs = RadioMetadata.ParseSongNames(data);
                if (parsedSongs.Count > gameSongCount)
                {
                    gameSongCount = parsedSongs.Count;
                    gameConfig = data;
                }
                if (gameSongCount >= 500)
                    break;
            }
            catch
            {
                // Non-config binary entry.
            }
        }

        progress?.Report(("Locating music duration table...", 5));
        byte[]? musicConfig = null;
        int musicCount = 0;
        foreach (var entry in binaryEntries)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var data = RageResource.ReadAll(Path.Combine(root, entry.Archive), entry.ToCarved());
                var records = RadioMetadata.ParseMusicRecords(data);
                if (records.Count > musicCount)
                {
                    musicCount = records.Count;
                    musicConfig = data;
                }
                if (musicCount >= 500)
                    break;
            }
            catch
            {
                // Non-music config entry.
            }
        }

        if (gameConfig is null || musicConfig is null || gameSongCount == 0 || musicCount == 0)
            return [];

        var names = RadioMetadata.ParseSongNames(gameConfig);
        var music = RadioMetadata.ParseMusicRecords(musicConfig);
        var musicByHash = music
            .GroupBy(m => m.HashB)
            .ToDictionary(g => g.Key, g => g.First());
        var playableNames = names
            .Where(n => musicByHash.ContainsKey(n.HashB))
            .ToList();
        if (playableNames.Count == 0)
            return [];

        var needed = new HashSet<uint>(playableNames.Select(n => musicByHash[n.HashB].StreamId));
        progress?.Report(($"Scanning AWC headers for {needed.Count:N0} streams...", 10));
        var banks = BuildBankMap(root, audioEntries, needed, ct, progress);

        var songs = new List<RadioSongItem>(playableNames.Count);
        foreach (var name in playableNames)
        {
            ct.ThrowIfCancellationRequested();
            var record = musicByHash[name.HashB];
            if (!banks.TryGetValue(record.StreamId, out var bank))
                continue;

            ulong size = bank.PayloadBytes >= 1024 ? (ulong)bank.PayloadBytes : bank.BankSize;
            string? artist = catalog is not null
                && catalog.NamesByHash.TryGetValue(name.HashB, out var credit)
                && !string.IsNullOrWhiteSpace(credit.Artist)
                    ? credit.Artist
                    : null;
            songs.Add(new RadioSongItem(
                Name: name.Name,
                Artist: artist,
                HashB: name.HashB,
                StreamId: record.StreamId,
                DurationMs: record.DurationMs,
                SizeBytes: size,
                Archive: bank.Row.Entry?.Archive ?? bank.Row.Location,
                BankKey: bank.BankKey,
                BankRow: bank.Row,
                StreamIndex: bank.StreamIndex));
        }

        songs.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        progress?.Report(($"Resolved {songs.Count:N0} playable songs.", 100));
        return songs;
    }

    private static Dictionary<uint, PlayableBank> BuildBankMap(
        string root,
        IReadOnlyList<IndexEntry> audioEntries,
        HashSet<uint> needed,
        CancellationToken ct,
        IProgress<(string Status, double Percent)>? progress)
    {
        var map = new Dictionary<uint, PlayableBank>();
        var nestedCandidates = new List<IndexEntry>();
        int total = audioEntries.Count;
        int done = 0;

        foreach (var entry in audioEntries)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            if (done % 25 == 0 || done == total)
                progress?.Report(($"Scanning indexed AWC headers {done:N0}/{total:N0}...", 10 + 30.0 * done / Math.Max(1, total)));

            byte[] header;
            try
            {
                header = ReadHeader(root, entry, ct);
            }
            catch
            {
                continue;
            }

            var infos = AwcFile.ReadStreamInfos(header);
            if (infos.Length == 0)
                continue;

            if (entry.IsRaw && entry.Size >= RadioMetadata.MinBankSize && infos.Length is >= 2 and <= 250)
                nestedCandidates.Add(entry);

            var row = RowItem.ForEntry(entry);
            for (int i = 0; i < infos.Length; i++)
            {
                uint id = infos[i].Id;
                if (!needed.Contains(id))
                    continue;
                RegisterBank(map, id, new PlayableBank(row, i, infos[i].PayloadBytes, entry.Size, infos.Length, FavoritesStore.KeyOf(entry)));
            }
        }

        var unresolved = needed.Where(id => !map.ContainsKey(id)).ToHashSet();
        if (unresolved.Count == 0 || nestedCandidates.Count == 0)
            return map;

        int nestedIndex = 0;
        foreach (var entry in nestedCandidates)
        {
            ct.ThrowIfCancellationRequested();
            nestedIndex++;
            progress?.Report(($"Scanning nested AWC headers {nestedIndex:N0}/{nestedCandidates.Count:N0}...", 40 + 60.0 * nestedIndex / nestedCandidates.Count));

            try
            {
                ScanNestedBanks(root, entry, unresolved, map, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Skip malformed or unreadable bank.
            }

            if (unresolved.All(map.ContainsKey))
                break;
        }
        return map;
    }

    private static void RegisterBank(Dictionary<uint, PlayableBank> map, uint id, PlayableBank candidate)
    {
        if (!map.TryGetValue(id, out var existing))
        {
            map[id] = candidate;
            return;
        }

        bool candidateBetter = candidate.StreamCount == 2 && existing.StreamCount != 2
            || candidate.StreamCount == existing.StreamCount && candidate.BankSize < existing.BankSize;
        if (candidateBetter)
            map[id] = candidate;
    }

    private static void ScanNestedBanks(
        string root,
        IndexEntry bank,
        HashSet<uint> unresolved,
        Dictionary<uint, PlayableBank> map,
        CancellationToken ct)
    {
        var path = Path.Combine(root, bank.Archive);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        long length = (long)bank.Size;
        var buffer = new byte[NestedScanChunkBytes];

        for (long pos = 0; pos < length; pos += NestedScanChunkBytes)
        {
            ct.ThrowIfCancellationRequested();
            int want = (int)Math.Min(NestedScanChunkBytes, length - pos);
            fs.Position = (long)bank.Offset + pos;
            int got = ReadAtLeast(fs, buffer, want);
            if (got < 16)
                break;

            int misalign = (int)((bank.Offset + (ulong)pos) & 0xFFFu);
            int start = misalign == 0 ? 0 : 0x1000 - misalign;
            for (int i = start; i + 4 <= got; i += 0x1000)
            {
                if (buffer[i] != (byte)'A' || buffer[i + 1] != (byte)'D'
                    || buffer[i + 2] != (byte)'A' || buffer[i + 3] != (byte)'T')
                    continue;

                long relative = pos + i;
                long available = length - relative;
                if (available < 16)
                    continue;

                byte[] header;
                try
                {
                    header = ReadAt(path, (long)bank.Offset + relative, 262144, ct);
                }
                catch
                {
                    continue;
                }

                var infos = AwcFile.ReadStreamInfos(header);
                if (infos.Length == 0 || !infos.Any(x => unresolved.Contains(x.Id)))
                    continue;

                var awc = AwcFile.Parse(header, available);
                int extent = awc?.Extent ?? 0;
                if (extent <= 0 || extent > MaxNestedAWCBytes)
                    continue;

                ulong offset = bank.Offset + (ulong)relative;
                var nested = new IndexEntry
                {
                    Archive = bank.Archive,
                    Offset = offset,
                    Size = (ulong)extent,
                    Kind = ResourceKind.Audio,
                    Sub = $"{infos.Length}st",
                    Name = $"song_{offset:x}",
                    Category = AssetCategory.Audio,
                    Streams = [],
                };
                var row = RowItem.ForEntry(nested);
                for (int stream = 0; stream < infos.Length; stream++)
                {
                    uint id = infos[stream].Id;
                    if (!unresolved.Contains(id) || map.ContainsKey(id))
                        continue;
                    RegisterBank(map, id, new PlayableBank(row, stream, infos[stream].PayloadBytes, (ulong)extent, infos.Length, FavoritesStore.KeyOf(bank)));
                    unresolved.Remove(id);
                }
                if (unresolved.Count == 0)
                    return;
            }
        }
    }

    private static byte[] ReadHeader(string root, IndexEntry entry, CancellationToken ct)
    {
        var path = Path.Combine(root, entry.Archive);
        if (!entry.IsRaw)
            return entry.Size > MaxNestedAWCBytes ? [] : RageResource.ReadAll(path, entry.ToCarved());

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        long remaining = Math.Max(0, fs.Length - (long)entry.Offset);
        int want = (int)Math.Min(Math.Min((ulong)HeaderProbeBytes, entry.Size), (ulong)remaining);
        if (want < 16)
            return [];

        fs.Position = (long)entry.Offset;
        var buffer = new byte[want];
        int got = ReadAtLeast(fs, buffer, want);
        ct.ThrowIfCancellationRequested();
        return got == want ? buffer : buffer[..got];
    }

    private static byte[] ReadAt(string path, long offset, int count, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        long remaining = Math.Max(0, fs.Length - offset);
        int want = (int)Math.Min((long)count, remaining);
        if (want <= 0)
            return [];
        fs.Position = offset;
        var buffer = new byte[want];
        int got = ReadAtLeast(fs, buffer, want);
        ct.ThrowIfCancellationRequested();
        return got == want ? buffer : buffer[..got];
    }

    private static int ReadAtLeast(FileStream fs, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = fs.Read(buffer, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    public void ApplySongFilter()
    {
        if (_allSongs.Count == 0)
        {
            Songs = [];
            SelectedSong = null;
            SongInfo = SelectedStation is { } loadingStation
                ? $"No resolved songs linked to {loadingStation.DisplayName} yet."
                : IsLoadingSongs ? SongScanStatus : "No native songs resolved yet.";
            return;
        }

        var source = SongViewSource();
        var needle = SongSearch.Trim();
        var filtered = needle.Length == 0
            ? source.ToList()
            : source.Where(s => s.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || s.RawName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || (s.Artist?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false)
                || s.ArchiveText.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || s.StreamText.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();

        var previous = SelectedSong;
        Songs = new ObservableCollection<RadioSongItem>(filtered);
        if (previous is not null && filtered.Contains(previous))
            SelectedSong = previous;
        else if (SelectedSong is not null && !filtered.Contains(SelectedSong))
            SelectedSong = null;

        if (SelectedStation is { } station)
            SongInfo = $"{filtered.Count:N0} of {source.Count:N0} song(s) linked to {station.DisplayName}";
        else
            SongInfo = filtered.Count == source.Count
                ? $"{filtered.Count:N0} song(s)"
                : $"{filtered.Count:N0} of {source.Count:N0} song(s)";
    }

    private void EnsureStations(string root, IReadOnlyList<IndexEntry> allEntries)
    {
        if (_stationsLoaded || _stationsCts is not null)
            return;
        if (allEntries.Count == 0)
            return;

        var cts = _stationsCts = new CancellationTokenSource();
        _ = LoadStationsAsync(root, allEntries, cts);
    }

    private async Task LoadStationsAsync(string root, IReadOnlyList<IndexEntry> allEntries, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            var stations = await Task.Run(() => FindStations(root, allEntries, ct), ct);
            if (ct.IsCancellationRequested || _disposed)
                return;

            _allStations = [];
            foreach (var station in stations)
                _allStations.Add(new RadioStationItem { Station = station });

            _stationsLoaded = true;
            StationCount = _allStations.Count;
            if (_songsLoaded)
                RebuildSongIndexes();
            else
                RebuildCatalogStationMap();
            RebuildHostBanks();
            UpdateStationBankCounts();
            RefreshSelectedStationPlaylist();
            UpdateGroupCounts();
            ApplyStationFilter();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested)
            {
                _stationsLoaded = true;
                _allStations = [];
                Stations = [];
                StationCount = 0;
            }
        }
        finally
        {
            if (ReferenceEquals(_stationsCts, cts))
                _stationsCts = null;
            cts.Dispose();
        }
    }

    private static IReadOnlyList<RadioStation> FindStations(string root, IReadOnlyList<IndexEntry> allEntries, CancellationToken ct)
    {
        var textEntries = allEntries
            .Where(e => e.Kind == ResourceKind.Text && e.Category == AssetCategory.UiText)
            .ToList();
        var audioEntries = textEntries
            .Where(e => Path.GetFileName(e.Archive).Equals("audio.rpf", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var candidates = audioEntries.Count > 0
            ? audioEntries
            : textEntries.Take(MaxStationTextEntries).ToList();

        foreach (var entry in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var path = Path.Combine(root, entry.Archive);
                var data = RageResource.ReadAll(path, entry.ToCarved());
                var text = DecodeText(data);
                if (text.IndexOf(RadioMetadata.StationPrefix, StringComparison.Ordinal) < 0)
                    continue;

                var stations = RadioMetadata.ParseStationRegistry(text);
                if (stations.Count > 0)
                    return stations;
            }
            catch
            {
                // Malformed or truncated text entry: keep looking for the registry.
            }
        }
        return [];
    }

    private static string DecodeText(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);

        var utf8 = Encoding.UTF8.GetString(data);
        if (utf8.Contains(RadioMetadata.StationPrefix, StringComparison.Ordinal))
            return utf8;

        var unicode = Encoding.Unicode.GetString(data);
        return unicode.Contains(RadioMetadata.StationPrefix, StringComparison.Ordinal) ? unicode : utf8;
    }

    private void UpdateStationBankCounts()
    {
        if (_allStations.Count == 0)
            return;

        var bankCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var songCounts = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var bank in _allBanks)
        {
            if (string.IsNullOrWhiteSpace(bank.CustomLabel))
                continue;
            bankCounts[bank.CustomLabel] = bankCounts.GetValueOrDefault(bank.CustomLabel) + 1;
            if (!_songsByBankKey.TryGetValue(bank.Row.FavoriteKey ?? FavoritesStore.KeyOf(bank.Entry), out var bankSongs))
                continue;
            if (!songCounts.TryGetValue(bank.CustomLabel, out var ids))
            {
                ids = [];
                songCounts[bank.CustomLabel] = ids;
            }
            foreach (var song in bankSongs)
                ids.Add(song.StreamId);
        }

        foreach (var station in _allStations)
        {
            station.BankCount = bankCounts.GetValueOrDefault(station.DisplayName);
            station.SongCount = songCounts.TryGetValue(station.DisplayName, out var ids) ? ids.Count : 0;
            int catalogCount = _catalogTracksByStation.TryGetValue(station.DisplayName, out var tracked)
                ? tracked.Count
                : _catalogStationByDisplay.TryGetValue(station.DisplayName, out var catalogStation)
                    ? catalogStation.Members.Distinct().Count()
                    : 0;
            int hostCount = _hostTracksByStation.TryGetValue(station.DisplayName, out var hosts)
                ? hosts.Count
                : 0;
            station.TrackCount = _stationTracksByStation.TryGetValue(station.DisplayName, out var merged)
                ? merged.Count
                : catalogCount + hostCount;
        }

        SortStationsInPlace();
    }

    private void RebuildHostBanks()
    {
        _hostTracksByStation = new(StringComparer.OrdinalIgnoreCase);
        _stationTracksByStation = new(StringComparer.OrdinalIgnoreCase);
        _hostBanksLoaded = true;

        if (_allStations.Count == 0)
            return;
        var labels = _favorites.GetAllLabelsSnapshot();
        if (labels.Count == 0)
            return;
        string root = _gameRoot();
        if (string.IsNullOrWhiteSpace(root))
            return;

        var stations = _allStations
            .OrderByDescending(s => s.DisplayName.Length)
            .ToList();

        var hostTracksByStation = new Dictionary<string, List<RadioStationTrack>>(StringComparer.OrdinalIgnoreCase);
        bool deferredForSongLabels = false;
        foreach (var (key, label) in labels)
        {
            if (!RadioMetadata.LooksLikeHostVoiceLabel(label))
                continue;
            if (!_audioEntryByKey.TryGetValue(key, out var entry))
                continue;

            string? forSong = null;
            RadioStationItem? station;
            if (TryParseHostForSongLabel(label, out string? parsedSong))
            {
                station = SelectedStation;
                forSong = parsedSong;
                if (station is null)
                {
                    deferredForSongLabels = true;
                    continue;
                }
            }
            else
            {
                station = stations.FirstOrDefault(s => RadioMetadata.LabelTargetsStation(label, s.DisplayName));
            }
            if (station is null)
                continue;

            if (!hostTracksByStation.TryGetValue(station.DisplayName, out var tracks))
            {
                tracks = [];
                hostTracksByStation[station.DisplayName] = tracks;
            }
            AppendHostTracks(root, entry, tracks, forSong);
        }

        _hostTracksByStation = hostTracksByStation;
        _hostBanksLoaded = !deferredForSongLabels;
    }

    private static bool TryParseHostForSongLabel(string? label, out string? forSong)
    {
        forSong = null;
        if (string.IsNullOrWhiteSpace(label))
            return false;

        string text = label.Trim();
        if (!text.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
            return false;

        string song = text["Host:".Length..].Trim();
        if (song.Length == 0)
            return false;

        forSong = song;
        return true;
    }

    private static void AppendHostTracks(
        string root,
        IndexEntry entry,
        List<RadioStationTrack> tracks,
        string? forSong = null)
    {
        byte[] header;
        try
        {
            header = ReadHeader(root, entry, CancellationToken.None);
        }
        catch
        {
            return;
        }

        var infos = AwcFile.ReadStreamInfos(header);
        if (infos.Length == 0)
            return;

        var row = RowItem.ForEntry(entry);
        for (int i = 0; i < infos.Length; i++)
        {
            var info = infos[i];
            if (info.Id == 0)
                continue;
            tracks.Add(new RadioStationTrack(
                Number: tracks.Count + 1,
                Title: $"Radio host VLs {i + 1:000}",
                Artist: null,
                Kind: "Host",
                DurationMs: (int)Math.Round(info.Seconds * 1000.0),
                SizeBytes: info.PayloadBytes > 0 ? (ulong)info.PayloadBytes : entry.Size,
                Archive: entry.Archive,
                BankRow: row,
                StreamId: info.Id,
                StreamIndex: i,
                IsChatter: true,
                ForSong: forSong));
        }
    }

    private static List<RadioStationItem> OrderStations(IEnumerable<RadioStationItem> stations) =>
        stations
            .OrderBy(s => s.HasLinks ? 0 : 1)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void SortStationsInPlace()
    {
        if (Stations.Count < 2)
            return;

        var ordered = OrderStations(Stations);
        for (int target = 0; target < ordered.Count; target++)
        {
            int current = Stations.IndexOf(ordered[target]);
            if (current >= 0 && current != target)
                Stations.Move(current, target);
        }
    }

    public void ApplyStationFilter()
    {
        if (_allStations.Count == 0)
        {
            Stations = [];
            return;
        }

        var needle = StationSearch.Trim();
        var filtered = needle.Length == 0
            ? _allStations
            : _allStations.Where(s => s.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || s.Key.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
        filtered = OrderStations(filtered);

        var previousSelection = SelectedStation;
        Stations = new ObservableCollection<RadioStationItem>(filtered);
        if (previousSelection is not null && filtered.Contains(previousSelection))
            SelectedStation = previousSelection;
    }

    public void RefreshTagsInPlace()
    {
        var vis = TagVisibilitySettings.Shared;
        foreach (var bank in _allBanks)
            bank.SyncTags(_favorites, vis);

        if (_songsLoaded)
            RebuildSongIndexes();
        RebuildHostBanks();
        UpdateStationBankCounts();
        UpdateGroupCounts();
        ApplyFilter();
        if (SelectedStation is not null && IsStationPlaylistMode)
            RefreshSelectedStationPlaylist();
        if (IsSongsMode)
            ApplySongFilter();
    }

    public async Task ExportStationWavsAsync(string folder)
    {
        if (SelectedBank is not { } bank)
        {
            _status("Select a radio bank first.");
            return;
        }

        var root = _gameRoot();
        var entry = bank.Entry;
        string stem = SafeStem(bank.DisplayName);
        _status($"Exporting {bank.DisplayName}...");
        try
        {
            int written = await Task.Run(() =>
            {
                var path = Path.Combine(root, entry.Archive);
                var data = RageResource.ReadAll(path, entry.ToCarved());
                var decoded = AwcDecoder.Decode(data);
                Directory.CreateDirectory(folder);

                for (int i = 0; i < decoded.Count; i++)
                {
                    var file = Path.Combine(folder, $"{stem}_{i + 1:D2}.wav");
                    using var fs = File.Create(file);
                    AwcDecoder.WriteWav(fs, decoded[i]);
                }
                return decoded.Count;
            });
            _status($"Exported {written:N0} track(s) from {bank.DisplayName} to {folder}");
        }
        catch (Exception ex)
        {
            _status($"Export failed: {ex.Message}");
        }
    }

    private static string SafeStem(string name)
    {
        var stem = string.IsNullOrWhiteSpace(name) ? "radio" : name;
        foreach (var c in Path.GetInvalidFileNameChars())
            stem = stem.Replace(c, '_');
        return stem;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        _stationsCts?.Cancel();
        _stationsCts?.Dispose();
        _songsCts?.Cancel();
        _songsCts?.Dispose();
        _radioCts?.Cancel();
        _radioCts?.Dispose();
        _simTicker?.Stop();
        _simCts?.Cancel();
        _simCts?.Dispose();
        _simExportCts?.Cancel();
        _simExportCts?.Dispose();
        _simPlayer.Dispose();
    }
}
