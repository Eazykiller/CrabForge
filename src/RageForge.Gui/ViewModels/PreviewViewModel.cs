/* RAGEFORGE - Preview View Model */

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Audio;
using RageForge.Core.Carve;
using RageForge.Core.Imaging;
using RageForge.Core.Index;
using RageForge.Core.Model;
using RageForge.Core.Shaders;
using RageForge.Core.Ttpf;
using RageForge.Core.Video;
using RageForge.Gui.Audio;
using RageForge.Gui.Imaging;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public enum PreviewMode
{
    None,
    Model,
    Image,
    Audio,
    Video,
    Text,
    Shader,
}

public sealed record DictTexture(string Name, uint Width, uint Height, string Format, EmbeddedTexture Source)
{
    public string Display => $"{Name}    {Width}x{Height}    {Format}";
}

public sealed record AudioTrackLabel(string Title, string? Artist = null);

public sealed class AudioTrack : ObservableObject
{
    private string? _songTitle;
    private string? _songArtist;

    public AudioTrack(int index, DecodedAudio audio, string? songTitle = null, string? songArtist = null)
    {
        Index = index;
        Audio = audio;
        _songTitle = songTitle;
        _songArtist = songArtist;
    }

    public int Index { get; }
    public DecodedAudio Audio { get; }

    public string? SongTitle
    {
        get => _songTitle;
        set
        {
            if (SetProperty(ref _songTitle, value))
                OnPropertyChanged(nameof(Display));
        }
    }

    public string? SongArtist
    {
        get => _songArtist;
        set
        {
            if (SetProperty(ref _songArtist, value))
                OnPropertyChanged(nameof(Display));
        }
    }

    public string Display
    {
        get
        {
            string name = string.IsNullOrWhiteSpace(SongTitle)
                ? $"Track {Index:D2}"
                : string.IsNullOrWhiteSpace(SongArtist) ? SongTitle : $"{SongTitle} — {SongArtist}";
            return $"{name}    {Audio.Channels} ch    {Audio.SampleRate / 1000.0:0.#} kHz    {Audio.Seconds:F1} s";
        }
    }
}

public sealed partial class MeshLayerItem : ObservableObject
{
    private readonly Action _onChanged;

    public MeshLayerItem(int index, int triangles, string shaderLabel, int textureSlotCount, bool hasTexture, Action onChanged)
    {
        Index = index;
        Label = $"#{index + 1} · {triangles:N0} tris";
        Subtitle = $"{shaderLabel} · {(hasTexture ? "textured" : "untextured")}";
        TextureSlotCount = textureSlotCount;
        _onChanged = onChanged;
    }

    public int Index { get; }
    public string Label { get; }
    public string Subtitle { get; }
    public int TextureSlotCount { get; }
    public bool HasTextureSlots => TextureSlotCount > 0;

    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private string _textureSlotText = "Default";

    partial void OnIsVisibleChanged(bool value) => _onChanged();
}

public sealed partial class PreviewViewModel : ViewModelBase, IDisposable
{
    private const int MaxListed = 50000;
    private const int MaxTextBytes = 2 << 20;
    private const int HexBytes = 64 << 10;

    private RowItem _row;
    private readonly string _gameRoot;
    private readonly Func<Task<TextureCatalog>> _catalog;
    private readonly AudioPlayer _player = new();
    private readonly IReadOnlyList<RowItem> _siblings;
    private int _siblingIndex;
    private CancellationTokenSource _cts = new();
    private CancellationTokenSource? _shaderCts;
    private CancellationTokenSource? _videoPlayCts;
    private CancellationTokenSource? _videoDecodeCts;
    private Process? _videoDecoderProc;
    private string? _videoWorkDir;
    private byte[]? _videoWavBytes;
    private int _videoFrameDigits;
    private double _videoFps = 30.0;
    private int _videoTotalFrames;

    private byte[]? _data;
    private DecodedTexture? _texture;
    private byte[]? _rawRgba;
    private int _rawW;
    private int _rawH;
    private bool _suppressChannelRebuild;
    private Ps09Cache? _shaderCache;
    private List<DecodedMesh>? _meshList;
    private byte[]? _frame;
    private float _yaw = 0.6f, _pitch = 0.5f, _zoom = 1f;
    private int _viewW = 640, _viewH = 480;
    private bool _rendering, _renderPending;

    private static readonly string VolumePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "volume.txt");

    private readonly Func<ModelLookup>? _modelEntries;
    private readonly FavoritesStore? _favorites;

    public PreviewViewModel(
        RowItem row,
        string gameRoot,
        Func<Task<TextureCatalog>> catalog,
        Func<ModelLookup>? modelEntries = null,
        IReadOnlyList<RowItem>? siblings = null,
        int siblingIndex = -1,
        FavoritesStore? favorites = null)
    {
        _row = row;
        _gameRoot = gameRoot;
        _catalog = catalog;
        _modelEntries = modelEntries;
        _favorites = favorites;
        _siblings = siblings is { Count: > 0 } ? siblings : [row];
        _siblingIndex = siblingIndex >= 0 && siblingIndex < _siblings.Count ? siblingIndex : 0;
        Title = row.Name;
        LoadSavedVolume();
        UpdateFavoriteState();
        if (_favorites is not null)
            _favorites.Changed += OnFavoritesChanged;
        _player.Stopped += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => IsPlaying = false);
    }

    [ObservableProperty] private string _title = string.Empty;
    public bool CanFavorite => _favorites is not null && (_row.Entry is not null || (_row.Texture is not null && _row.Store is not null));
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteGlyph), nameof(FavoriteTip))]
    private bool _isFavorite;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteTip))]
    private string _favoriteLabel = string.Empty;

    public string FavoriteGlyph => IsFavorite ? "\uE735" : "\uE734";
    public string FavoriteTip => IsFavorite
        ? $"Favorite: {FavoriteLabel} (click or Ctrl+D to edit)"
        : "Add to Favorites (Ctrl+D)";

    public string CurrentOriginalName => _row.Name;

    public void SetFavorite(string label)
    {
        if (_favorites is null) return;
        var key = FavoritesStore.KeyOf(_row, _gameRoot);
        if (string.IsNullOrEmpty(key)) return;
        var finalLabel = string.IsNullOrWhiteSpace(label) ? _row.Name : label.Trim();
        _favorites.Set(new FavoriteEntry(key, finalLabel, _row.Name, _row.Type, _row.Size, _row.Location));
        Status = $"Saved favorite: {finalLabel}";
    }

    public void RemoveFavorite()
    {
        if (_favorites is null) return;
        var key = FavoritesStore.KeyOf(_row, _gameRoot);
        if (_favorites.Remove(key))
            Status = "Removed from Favorites.";
    }

    private void OnFavoritesChanged() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateFavoriteState);

    private void UpdateFavoriteState()
    {
        OnPropertyChanged(nameof(CanFavorite));
        var key = FavoritesStore.KeyOf(_row, _gameRoot);
        if (_favorites?.TryGet(key) is { } fav)
        {
            IsFavorite = true;
            FavoriteLabel = fav.Label;
            Title = fav.Label != _row.Name ? $"{fav.Label} [{_row.Name}]" : _row.Name;
        }
        else if (_favorites?.GetLabel(key) is { } lbl)
        {
            IsFavorite = false;
            FavoriteLabel = lbl;
            Title = lbl != _row.Name ? $"{lbl} [{_row.Name}]" : _row.Name;
        }
        else
        {
            IsFavorite = false;
            FavoriteLabel = string.Empty;
            Title = _row.Name;
        }
    }

    public bool HasCustomLabel => !string.IsNullOrEmpty(FavoriteLabel) && !FavoriteLabel.Equals(_row.Name, StringComparison.Ordinal);

    public void SetCustomLabel(string? label)
    {
        if (_favorites is null) return;
        var key = FavoritesStore.KeyOf(_row, _gameRoot);
        if (string.IsNullOrEmpty(key)) return;
        var clean = string.IsNullOrWhiteSpace(label) || label.Trim().Equals(_row.Name, StringComparison.Ordinal) ? null : label.Trim();
        _favorites.SetLabel(key, clean);
        UpdateFavoriteState();
        Status = clean is null ? $"Cleared custom name for {_row.Name}" : $"Renamed -> {clean}";
    }
    public bool CanNavigate => _siblings.Count > 1;
    public bool CanNavigatePrev => _siblingIndex > 0;
    public bool CanNavigateNext => _siblingIndex >= 0 && _siblingIndex < _siblings.Count - 1;
    public string PositionText => _siblings.Count > 1 ? $"{_siblingIndex + 1:N0} / {_siblings.Count:N0}" : string.Empty;
    public ObservableCollection<AudioTrack> Tracks { get; } = [];
    public ObservableCollection<DictTexture> DictTextures { get; } = [];

    [ObservableProperty] private DictTexture? _selectedDictTexture;

    public bool HasDictionary => DictTextures.Count > 0;

    partial void OnSelectedDictTextureChanged(DictTexture? value) => _ = ShowDictTextureAsync(value);

    private async Task ShowDictTextureAsync(DictTexture? value)
    {
        if (value is null) return;
        var ct = _cts.Token;
        Info = $"{DictTextures.Count} textures    {value.Name}    decoding...";
        DecodedTexture? tex;
        try
        {
            tex = await Task.Run(() => value.Source.Decode(), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (ct.IsCancellationRequested || _disposed || value != SelectedDictTexture) return;
        if (tex is not { } t)
        {
            _rawRgba = null;
            _rawW = 0;
            _rawH = 0;
            Image = null;
            _texture = null;
            Info = $"{DictTextures.Count} textures    {value.Name}    cannot be decoded";
            return;
        }
        _texture = t;
        ImageZoom = null;
        SetRawRgba(t.Rgba, (int)t.Width, (int)t.Height);
        Info = $"{DictTextures.Count} textures    {value.Name}    {value.Width}x{value.Height}    {value.Format}";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModel), nameof(IsImage), nameof(IsAudio), nameof(IsVideo), nameof(IsAudioOrVideo), nameof(IsText), nameof(IsShader), nameof(IsLoading), nameof(IsGpuModel), nameof(IsSoftwareModel))]
    private PreviewMode _mode;

    public bool IsModel => Mode == PreviewMode.Model;
    public bool IsImage => Mode == PreviewMode.Image;
    public bool IsAudio => Mode == PreviewMode.Audio;
    public bool IsVideo => Mode == PreviewMode.Video;
    public bool IsAudioOrVideo => Mode is PreviewMode.Audio or PreviewMode.Video;
    public bool IsText => Mode == PreviewMode.Text;
    public bool IsShader => Mode == PreviewMode.Shader;
    public bool IsLoading => Mode == PreviewMode.None;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeText), nameof(VolumeGlyph))]
    private double _volumePercent = 80;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeText), nameof(VolumeGlyph))]
    private bool _isMuted;

    public string VolumeText => IsMuted ? "Mute" : $"{Math.Round(VolumePercent):0}%";
    public string VolumeGlyph => IsMuted || VolumePercent < 0.5 ? "\uE74F" : "\uE767";

    [RelayCommand]
    public void ToggleMute() => IsMuted = !IsMuted;

    private bool _loadingVolume;

    partial void OnVolumePercentChanged(double value)
    {
        var clamped = Math.Clamp(value, 0, 100);
        _player.Volume = (float)(clamped / 100.0);
        if (!_loadingVolume && IsMuted && clamped > 0.5)
            IsMuted = false;
        SaveVolume();
    }

    partial void OnIsMutedChanged(bool value)
    {
        _player.IsMuted = value;
        SaveVolume();
    }

    private void LoadSavedVolume()
    {
        _loadingVolume = true;
        try
        {
            if (File.Exists(VolumePath))
            {
                var parts = File.ReadAllText(VolumePath).Trim().Split(':');
                if (parts.Length >= 1 && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                    VolumePercent = Math.Clamp(v, 0, 100);
                if (parts.Length >= 2 && bool.TryParse(parts[1], out var m))
                    IsMuted = m;
            }
        }
        catch { }
        finally
        {
            _player.Volume = (float)(Math.Clamp(VolumePercent, 0, 100) / 100.0);
            _player.IsMuted = IsMuted;
            _loadingVolume = false;
        }
    }

    private void SaveVolume()
    {
        if (_loadingVolume) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(VolumePath)!);
            File.WriteAllText(VolumePath, $"{VolumePercent.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}:{IsMuted}");
        }
        catch { }
    }

    [ObservableProperty] private string _info = "Loading...";
    [ObservableProperty] private string _status = string.Empty;
    [ObservableProperty] private Bitmap? _image;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImageZoomed), nameof(ImageZoomText))]
    private double? _imageZoom;

    public bool IsImageZoomed => ImageZoom is not null;
    public string ImageZoomText => ImageZoom is { } z ? $"{Math.Round(z * 100):0}%" : "Fit";

    [RelayCommand]
    public void ResetImageZoom() => ImageZoom = null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private bool _channelR = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private bool _channelG = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private bool _channelB = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private bool _channelA = true;

    public bool HasChannelFilter => !ChannelR || !ChannelG || !ChannelB || !ChannelA;

    partial void OnChannelRChanged(bool value) => RebuildChannelImage();
    partial void OnChannelGChanged(bool value) => RebuildChannelImage();
    partial void OnChannelBChanged(bool value) => RebuildChannelImage();
    partial void OnChannelAChanged(bool value) => RebuildChannelImage();

    [RelayCommand]
    private void ResetChannelsAndRefresh()
    {
        ResetChannels();
        RebuildChannelImage();
    }

    private void ResetChannels()
    {
        _suppressChannelRebuild = true;
        try
        {
            ChannelR = true;
            ChannelG = true;
            ChannelB = true;
            ChannelA = true;
        }
        finally
        {
            _suppressChannelRebuild = false;
        }
    }

    private void SetRawRgba(byte[] rgba, int w, int h)
    {
        _rawRgba = rgba;
        _rawW = w;
        _rawH = h;
        RebuildChannelImage();
    }

    private void RebuildChannelImage()
    {
        if (_suppressChannelRebuild || _rawRgba is null || _rawW <= 0 || _rawH <= 0) return;

        bool r = ChannelR, g = ChannelG, b = ChannelB, a = ChannelA;
        if (r && g && b && a)
        {
            Image = BitmapFactory.FromRgba(_rawRgba, _rawW, _rawH);
            return;
        }

        var src = _rawRgba;
        var dst = new byte[src.Length];
        int activeCount = (r ? 1 : 0) + (g ? 1 : 0) + (b ? 1 : 0) + (a ? 1 : 0);

        if (activeCount == 1)
        {
            int ch = r ? 0 : g ? 1 : b ? 2 : 3;
            for (int i = 0; i + 3 < src.Length; i += 4)
            {
                byte v = src[i + ch];
                dst[i] = v;
                dst[i + 1] = v;
                dst[i + 2] = v;
                dst[i + 3] = 255;
            }
        }
        else
        {
            for (int i = 0; i + 3 < src.Length; i += 4)
            {
                dst[i] = r ? src[i] : (byte)0;
                dst[i + 1] = g ? src[i + 1] : (byte)0;
                dst[i + 2] = b ? src[i + 2] : (byte)0;
                dst[i + 3] = a ? src[i + 3] : (byte)255;
            }
        }

        Image = BitmapFactory.FromRgba(dst, _rawW, _rawH);
    }

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentAudio))]
    private AudioTrack? _selectedTrack;

    public DecodedAudio? CurrentAudio => SelectedTrack?.Audio;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _isVideoPlaying;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVideoFrame))]
    private Bitmap? _videoFrame;
    public bool HasVideoFrame => VideoFrame is not null;
    [ObservableProperty] private double _videoPosition;
    [ObservableProperty] private double _videoDuration = 1.0;
    [ObservableProperty] private string _videoTimeText = string.Empty;
    [ObservableProperty] private ObservableCollection<ShaderEntry> _shaders = [];
    [ObservableProperty] private ShaderEntry? _selectedShader;
    [ObservableProperty] private bool _showHlsl;
    [ObservableProperty] private string _shaderText = string.Empty;
    [ObservableProperty] private string _shaderFilter = string.Empty;
    [ObservableProperty] private IReadOnlyList<DecodedMesh>? _meshes;
    [ObservableProperty] private RageForge.Core.World.Scene? _scene;

    private IndexEntry? _modelEntry;
    private List<DecodedMesh>? _allMeshes;
    private List<DecodedTexture?>? _originalTextures;
    private List<ulong[]>? _meshSlotHashes;
    private readonly Dictionary<int, int> _meshSlotIndex = new();
    private bool _suppressMeshFilter;

    public ObservableCollection<MeshLayerItem> MeshLayers { get; } = [];

    [ObservableProperty] private bool _isMeshPanelOpen;
    [ObservableProperty] private bool _texturedMeshesOnly;

    public string MeshPanelButtonText => _allMeshes is { Count: > 0 } ? $"Meshes ({_allMeshes.Count})" : "Meshes";

    partial void OnTexturedMeshesOnlyChanged(bool value) => ApplyMeshFilter();

    [RelayCommand]
    private void ShowAllMeshes()
    {
        _suppressMeshFilter = true;
        try
        {
            TexturedMeshesOnly = false;
            foreach (var layer in MeshLayers)
                layer.IsVisible = true;
        }
        finally
        {
            _suppressMeshFilter = false;
        }
        ApplyMeshFilter();
    }

    [RelayCommand]
    private void HideAllMeshes()
    {
        _suppressMeshFilter = true;
        try
        {
            foreach (var layer in MeshLayers)
                layer.IsVisible = false;
        }
        finally
        {
            _suppressMeshFilter = false;
        }
        ApplyMeshFilter();
    }

    public void ShowMeshLayer(int index)
    {
        _suppressMeshFilter = true;
        try
        {
            for (int i = 0; i < MeshLayers.Count; i++)
                MeshLayers[i].IsVisible = index < 0 || i == index;
        }
        finally
        {
            _suppressMeshFilter = false;
        }
        ApplyMeshFilter();
    }

    public async Task CycleMeshTextureAsync(MeshLayerItem? item)
    {
        if (item is null || _allMeshes is null || _originalTextures is null || _meshSlotHashes is null)
            return;
        int idx = item.Index;
        if (idx < 0 || idx >= _allMeshes.Count)
            return;

        var hashes = _meshSlotHashes[idx];
        var mesh = _allMeshes[idx];
        int current = _meshSlotIndex.TryGetValue(idx, out var s) ? s : -1;
        // Cycle: -1 (Default) -> 0..hashes.Length-1 (Slot i) -> hashes.Length (None) -> -1
        int next = hashes.Length == 0
            ? (current == -1 ? 0 : -1)
            : (current >= hashes.Length ? -1 : current + 1);
        _meshSlotIndex[idx] = next;

        if (next == -1)
        {
            mesh.Texture = _originalTextures[idx];
            item.TextureSlotText = "Default";
        }
        else if (next >= hashes.Length)
        {
            mesh.Texture = null;
            item.TextureSlotText = "None";
        }
        else
        {
            item.TextureSlotText = $"#{next + 1}/{hashes.Length}";
            var hash = hashes[next];
            try
            {
                var catalog = await _catalog();
                mesh.Texture = await Task.Run(() => catalog.Decode(hash));
            }
            catch
            {
                mesh.Texture = null;
            }
        }

        ApplyMeshFilter();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGpuModel), nameof(IsSoftwareModel))]
    private bool _useSoftware;

    public bool IsGpuModel => IsModel && !UseSoftware;
    public bool IsSoftwareModel => IsModel && UseSoftware;

    partial void OnUseSoftwareChanged(bool value)
    {
        if (value)
            RequestRender();
    }

    private bool _disposed;

    partial void OnImageChanged(Bitmap? oldValue, Bitmap? newValue)
    {
        oldValue?.Dispose();
        if (_disposed)
            newValue?.Dispose();
    }

    partial void OnVideoFrameChanged(Bitmap? oldValue, Bitmap? newValue)
    {
        oldValue?.Dispose();
        if (_disposed)
            newValue?.Dispose();
    }

    public void ReloadScene()
    {
        if (Scene is null || _disposed) return;
        Scene = null;
        _ = LoadAsync();
    }

    public void ShowText(string info, string text)
    {
        Info = info;
        Text = text;
        Mode = PreviewMode.Text;
    }

    public async Task LoadAsync()
    {
        var ct = _cts.Token;
        try
        {
            if (_row.Texture is { } tex && _row.Store is { } store)
            {
                await LoadTextureAsync(store, tex, ct);
                return;
            }
            if (_row.Entry is { } e)
                await LoadEntryAsync(e, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Info = $"Failed: {ex.Message}";
            Text = ex.ToString();
            Mode = PreviewMode.Text;
        }
    }

    private async Task LoadTextureAsync(TtpfStore store, TtpfTexture t, CancellationToken ct)
    {
        if (!t.Decodable)
        {
            Text = $"{t.HashHex}\n{t.Width} x {t.Height}  {t.FormatName}\n\nNot decodable (BCPack or unsupported tile mode).";
            Info = $"{t.Width} x {t.Height}  {t.FormatName}";
            Mode = PreviewMode.Text;
            return;
        }
        var decoded = await Task.Run(() => TtpfDecoder.Decode(store, t), ct);
        ct.ThrowIfCancellationRequested();
        _texture = decoded;
        ImageZoom = null;
        SetRawRgba(decoded.Rgba, (int)decoded.Width, (int)decoded.Height);
        Mode = PreviewMode.Image;
        Info = $"{t.Width} x {t.Height}  {t.FormatName}" + (decoded.Mip == 0 ? string.Empty : $"  (shown mip {decoded.Mip})");
    }

    private async Task LoadEntryAsync(IndexEntry e, CancellationToken ct)
    {
        var path = Path.Combine(_gameRoot, e.Archive);
        byte[]? data = null;
        if (e.Tag is "it" or "mp")
        {
            var entries = await Task.Run(() => (_modelEntries?.Invoke() ?? ModelLookup.Empty).Models, ct);
            var placement = await Task.Run(() => RageForge.Core.World.MapPlacement.Parse(RageResource.Load(path, e.ToCarved(), withGfx: false)), ct);
            ct.ThrowIfCancellationRequested();
            if (placement is not null)
            {
                var names = entries.ToDictionary(k => k.Key, k => k.Value.Name);
                var (summary, body) = DescribePlacement(placement, names);
                Text = body;
                Info = $"Loading models...    {summary}";
                var catalog = (await _catalog()).Resized(256, 1L << 30);
                var progress = new Progress<(int Done, int Total)>(p => Info = $"Loading models {p.Done:N0}/{p.Total:N0}...");
                var scene = await Task.Run(() => RageForge.Core.World.Scene.Build(placement, entries, _gameRoot, catalog, progress, ct), ct);
                ct.ThrowIfCancellationRequested();
                Scene = scene;
                Mode = PreviewMode.Model;
                Info = $"{summary}    {scene.Models.Count:N0} models loaded" + (scene.MissingModels > 0 ? $", {scene.MissingModels:N0} missing" : string.Empty)
                    + "    WASD/ZQSD move, E/Space up, C down, Shift faster, Ctrl slower";
                return;
            }
        }
        if (e.Tag == "td")
        {
            var textures = await Task.Run(() =>
            {
                var r = RageResource.Load(path, e.ToCarved(), withGfx: true);
                return TextureDictionary.Read(r).Values
                    .Select(t => new DictTexture(t.Name, t.Width, t.Height, TtpfFormats.DxgiName(t.Dxgi), t))
                    .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (textures.Count > 0)
            {
                foreach (var t in textures) DictTextures.Add(t);
                OnPropertyChanged(nameof(HasDictionary));
                Mode = PreviewMode.Image;
                SelectedDictTexture = DictTextures[0];
                return;
            }
        }
        if (Categorizer.IsModel(e.Category))
        {
            var catalog = await _catalog();
            ct.ThrowIfCancellationRequested();
            var (meshes, raw) = await Task.Run(() =>
            {
                var r = RageResource.Load(path, e.ToCarved(), withGfx: true);
                ct.ThrowIfCancellationRequested();
                var m = Drawable.ExtractMeshes(r, catalog);
                return (m, m.Count == 0 ? [.. r.Sys, .. r.Gfx] : null as byte[]);
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (meshes.Count > 0)
            {
                ShowModel(e, meshes);
                return;
            }
            data = raw;
        }

        data ??= await Task.Run(() => RageResource.ReadAll(path, e.ToCarved()), ct);
        ct.ThrowIfCancellationRequested();
        _data = data;

        switch (e.Kind)
        {
            case ResourceKind.Audio:
                var tracks = await Task.Run(() => AwcDecoder.Decode(data), ct);
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < tracks.Count; i++)
                    Tracks.Add(new AudioTrack(i, tracks[i]));
                SelectedTrack = Tracks.FirstOrDefault();
                Mode = PreviewMode.Audio;
                Info = $"{tracks.Count} track(s)    {RowItem.FormatSize((ulong)data.Length)}";
                return;

            case ResourceKind.Video:
                var v = Bk2Info.Parse(data, (ulong)data.Length);
                var trackIds = Bk2Info.ReadAudioTrackIds(data);
                Text = v is { } bk
                    ? $"Bink 2 video\n\nResolution   {bk.Width} x {bk.Height}\nFrames       {bk.Frames:N0}\nFrame rate   {bk.Fps:0.##} fps\nDuration     {bk.Seconds:F1} s\nSize         {RowItem.FormatSize((ulong)data.Length)}"
                      + (trackIds.Length > 0 ? $"\nAudio tracks {trackIds.Length} (IDs: {string.Join(", ", trackIds)})" : string.Empty)
                    : "Bink 2 video (header not recognised)";
                Mode = PreviewMode.Video;
                Info = RowItem.FormatSize((ulong)data.Length);
                if (FindRadVideo() is not null)
                    _ = AutoPlayVideoDebouncedAsync(ct);
                return;

            case ResourceKind.Shader:
                var cache = await Task.Run(() => Ps09Cache.Parse(data), ct);
                ct.ThrowIfCancellationRequested();
                if (cache is not null)
                {
                    _shaderCache = cache;
                    Mode = PreviewMode.Shader;
                    Info = $"Driver {cache.Driver}    {cache.Shaders.Count:N0} shaders    {cache.GraphicsPsos:N0} graphics + {cache.ComputePsos:N0} compute PSOs";
                    await ApplyShaderFilterAsync();
                    return;
                }
                break;

            case ResourceKind.Png:
                _rawRgba = null;
                _rawW = 0;
                _rawH = 0;
                ImageZoom = null;
                using (var ms = new MemoryStream(data))
                    Image = new Bitmap(ms);
                Mode = PreviewMode.Image;
                Info = $"{Image.PixelSize.Width} x {Image.PixelSize.Height}  PNG";
                return;

            case ResourceKind.Xml or ResourceKind.Text:
                Text = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, MaxTextBytes));
                Mode = PreviewMode.Text;
                Info = RowItem.FormatSize((ulong)data.Length);
                return;
        }

        int shown = Math.Min(data.Length, HexBytes);
        var hex = await Task.Run(() => Hex(data), ct);
        ct.ThrowIfCancellationRequested();
        Text = hex;
        Mode = PreviewMode.Text;
        Info = $"Binary Hex Dump (first {shown:N0} of {data.Length:N0} bytes)";
    }

    private static (string Summary, string Body) DescribePlacement(RageForge.Core.World.MapPlacement mp, IReadOnlyDictionary<uint, string>? names)
    {
        string N(uint h) => names is not null && names.TryGetValue(h, out var n) ? n : $"0x{h:x8}";
        int resolved = names is null ? 0 : mp.Entities.Count(x => names.ContainsKey(x.Archetype));
        string summary = mp.IsInterior
            ? $"Interior    {mp.Entities.Count:N0} objects ({resolved:N0} with a known model)    {mp.Rooms.Count} rooms    {mp.PortalCount} portals    {mp.EntitySets.Count} entity sets"
            : $"Map placement    {mp.Entities.Count:N0} objects ({resolved:N0} with a known model)";

        var sb = new StringBuilder();
        sb.AppendLine(summary.Replace("    ", "\n"));
        sb.AppendLine();
        if (mp.IsInterior)
        {
            sb.AppendLine("Rooms:        " + string.Join("  ", mp.Rooms.Select(r => $"0x{r.Name:x8}")));
            sb.AppendLine("Entity sets:  " + string.Join("  ", mp.EntitySets.Select(s => $"0x{s.Name:x8}")));
            sb.AppendLine();
        }
        sb.AppendLine($"{"#",5}  {"Model",-48} {"Position (x, y, z)",-30} {"Rotation (x, y, z, w)",-30} Scale");
        int i = 0;
        foreach (var e in mp.Entities)
        {
            sb.Append($"{i++,5}  {N(e.Archetype),-48} ");
            sb.Append($"{e.Position.X,9:F2} {e.Position.Y,9:F2} {e.Position.Z,9:F2}   ");
            sb.Append($"{e.Rotation.X,6:F2} {e.Rotation.Y,6:F2} {e.Rotation.Z,6:F2} {e.Rotation.W,6:F2}   ");
            sb.AppendLine($"{e.ScaleXY:F2}/{e.ScaleZ:F2}");
        }
        return (summary, sb.ToString());
    }

    private static string Hex(byte[] data)
    {
        int n = Math.Min(data.Length, HexBytes);
        var sb = new StringBuilder(n * 4 + 64);
        for (int i = 0; i < n; i += 16)
        {
            int len = Math.Min(16, n - i);
            sb.Append(i.ToString("X8")).Append("  ");
            for (int k = 0; k < 16; k++)
            {
                if (k == 8) sb.Append(' ');
                sb.Append(k < len ? $"{data[i + k]:X2} " : "   ");
            }
            sb.Append(" |");
            for (int k = 0; k < len; k++)
            {
                byte c = data[i + k];
                sb.Append(c is >= 0x20 and < 0x7f ? (char)c : '.');
            }
            sb.AppendLine("|");
        }
        if (data.Length > n)
            sb.AppendLine($"... {data.Length - n:N0} more bytes");
        return sb.ToString();
    }

    partial void OnShaderFilterChanged(string value) => _ = ApplyShaderFilterAsync();

    private async Task ApplyShaderFilterAsync()
    {
        _shaderCts?.Cancel();
        _shaderCts?.Dispose();
        var cts = _shaderCts = new CancellationTokenSource();
        var cache = _shaderCache;
        if (cache is null) return;
        var f = ShaderFilter.Trim();
        List<ShaderEntry> hits;
        try
        {
            if (f.Length > 0)
                await Task.Delay(150, cts.Token);
            hits = await Task.Run(() =>
            {
                IEnumerable<ShaderEntry> items = cache.Shaders;
                if (f.Length > 0)
                    items = items.Where(s => s.Display.Contains(f, StringComparison.OrdinalIgnoreCase) || s.PsoHash.ToString("x16").Contains(f, StringComparison.OrdinalIgnoreCase));
                return items.Take(MaxListed).ToList();
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested) return;
        Shaders = new ObservableCollection<ShaderEntry>(hits);
        SelectedShader = Shaders.FirstOrDefault();
    }

    partial void OnSelectedShaderChanged(ShaderEntry? value) => _ = UpdateShaderTextAsync();

    partial void OnShowHlslChanged(bool value) => _ = UpdateShaderTextAsync();

    private async Task UpdateShaderTextAsync()
    {
        var cache = _shaderCache;
        var s = SelectedShader;
        if (cache is null || s is null)
        {
            ShaderText = string.Empty;
            return;
        }
        bool hlsl = ShowHlsl;
        var text = await Task.Run(() => hlsl ? Rdna2Disassembler.PseudoHlsl(s, cache.Code(s)) : Rdna2Disassembler.Listing(s, cache.Code(s)));
        if (s == SelectedShader && hlsl == ShowHlsl)
            ShaderText = text;
    }

    [RelayCommand(CanExecute = nameof(CanNavigatePrev))]
    private void PreviousItem() => NavigateBy(-1);

    [RelayCommand(CanExecute = nameof(CanNavigateNext))]
    private void NextItem() => NavigateBy(1);

    public void NavigateBy(int delta)
    {
        if (_disposed || _siblings.Count <= 1) return;
        int next = _siblingIndex + delta;
        if (next < 0 || next >= _siblings.Count) return;

        _cts.Cancel();
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        _shaderCts?.Cancel();
        _shaderCts?.Dispose();
        _shaderCts = null;

        _player.Stop();
        IsPlaying = false;
        CleanupVideoSession();

        _data = null;
        _texture = null;
        _rawRgba = null;
        _rawW = 0;
        _rawH = 0;
        ResetChannels();
        _shaderCache = null;
        _meshList = null;
        _frame = null;
        _yaw = 0.6f;
        _pitch = 0.5f;
        _zoom = 1f;
        UseSoftware = false;

        Meshes = null;
        Scene = null;
        Image = null;
        ImageZoom = null;
        Text = string.Empty;
        ShaderText = string.Empty;
        ShaderFilter = string.Empty;
        Tracks.Clear();
        SelectedTrack = null;
        DictTextures.Clear();
        SelectedDictTexture = null;
        OnPropertyChanged(nameof(HasDictionary));
        Shaders = [];
        SelectedShader = null;
        ShowHlsl = false;
        Status = string.Empty;
        Info = "Loading...";
        Mode = PreviewMode.None;

        _siblingIndex = next;
        _row = _siblings[next];
        UpdateFavoriteState();
        OnPropertyChanged(nameof(CanNavigatePrev));
        OnPropertyChanged(nameof(CanNavigateNext));
        OnPropertyChanged(nameof(PositionText));
        PreviousItemCommand.NotifyCanExecuteChanged();
        NextItemCommand.NotifyCanExecuteChanged();

        _ = LoadAsync();
    }

    [RelayCommand]
    private void PlayAudio()
    {
        if (SelectedTrack is not { } t) return;
        try
        {
            _player.Play(t.Audio);
            IsPlaying = true;
        }
        catch (Exception ex)
        {
            Status = $"Playback failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void StopAudio()
    {
        _player.Stop();
        IsPlaying = false;
    }

    public void ToggleAudioPlayStop()
    {
        if (IsPlaying) StopAudio();
        else PlayAudio();
    }

    public bool StepSubItem(int delta)
    {
        if (IsAudio && Tracks.Count > 1)
        {
            int cur = SelectedTrack is null ? 0 : Tracks.IndexOf(SelectedTrack);
            int next = Math.Clamp(cur + delta, 0, Tracks.Count - 1);
            if (next != cur)
            {
                bool wasPlaying = IsPlaying;
                SelectedTrack = Tracks[next];
                if (wasPlaying) PlayAudio();
            }
            return true;
        }
        if (IsImage && HasDictionary && DictTextures.Count > 1)
        {
            int cur = SelectedDictTexture is null ? 0 : DictTextures.IndexOf(SelectedDictTexture);
            int next = Math.Clamp(cur + delta, 0, DictTextures.Count - 1);
            if (next != cur)
                SelectedDictTexture = DictTextures[next];
            return true;
        }
        return false;
    }

    private static string? FindBinkPlayer()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "binkplay.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "RADVideo", "binkplay.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RADVideo", "binkplay.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindRadVideo() => ToolPaths.FindRadVideo();

    private static string? FindFfmpeg() => ToolPaths.FindFfmpeg();

    private async Task AutoPlayVideoDebouncedAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(200, ct);
            if (!ct.IsCancellationRequested && !_disposed && Mode == PreviewMode.Video)
                await PlayVideoAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    private async Task PlayVideoAsync()
    {
        if (_data is null || _row.Entry is not { } e) return;
        if (IsVideoPlaying)
        {
            PauseVideo();
            return;
        }
        if (FindRadVideo() is not { } rad)
        {
            Status = "radvideo64.exe not found next to CrabForge.";
            return;
        }

        double resumeAt = VideoPosition > 0 && VideoPosition < VideoDuration - 0.2 ? VideoPosition : 0;
        await StartVideoPlaybackAsync(rad, e, startSeconds: resumeAt);
    }

    [RelayCommand]
    public void PauseVideo()
    {
        _videoPlayCts?.Cancel();
        _videoPlayCts?.Dispose();
        _videoPlayCts = null;
        _player.Stop();
        IsVideoPlaying = false;
    }

    [RelayCommand]
    public void StopVideo()
    {
        PauseVideo();
        VideoPosition = 0;
        if (VideoDuration > 0)
            VideoTimeText = $"{FormatClock(0)} / {FormatClock(VideoDuration)}";
    }

    public void PreviewScrubFrame(double targetSeconds)
    {
        targetSeconds = Math.Clamp(targetSeconds, 0, Math.Max(0, VideoDuration));
        VideoPosition = targetSeconds;
        VideoTimeText = $"{FormatClock(VideoPosition)} / {FormatClock(VideoDuration)}";
        if (_videoWorkDir is not { } dir || _videoFrameDigits <= 0) return;

        int frameIdx = Math.Max(0, (int)(targetSeconds * _videoFps));
        if (_videoTotalFrames > 0)
            frameIdx = Math.Min(_videoTotalFrames - 1, frameIdx);

        bool decoderDone = _videoDecoderProc?.HasExited == true;
        string curPath = FramePath(dir, frameIdx, _videoFrameDigits);
        string nextPath = FramePath(dir, frameIdx + 1, _videoFrameDigits);
        if (File.Exists(curPath) && (decoderDone || File.Exists(nextPath)))
        {
            try
            {
                using var fs = new FileStream(curPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                VideoFrame = new Bitmap(fs);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException)
            {
            }
        }
    }

    public async Task SeekVideoAsync(double targetSeconds)
    {
        if (_data is null || _row.Entry is not { } e || FindRadVideo() is not { } rad) return;
        targetSeconds = Math.Clamp(targetSeconds, 0, Math.Max(0, VideoDuration - 0.05));
        await StartVideoPlaybackAsync(rad, e, targetSeconds);
    }

    private async Task StartVideoPlaybackAsync(string rad, IndexEntry e, double startSeconds)
    {
        PauseVideo();
        var playCts = _videoPlayCts = new CancellationTokenSource();
        var ct = playCts.Token;

        try
        {
            var info = Bk2Info.Parse(_data!, (ulong)_data!.Length);
            _videoFps = info is { Fps: > 0 } bk ? bk.Fps : 30.0;
            _videoTotalFrames = info is { Frames: > 0 } bkf ? (int)bkf.Frames : 0;
            VideoDuration = info is { Seconds: > 0 } bks ? bks.Seconds : 1.0;

            if (_videoWorkDir is null || !Directory.Exists(_videoWorkDir))
            {
                var bk2Path = Path.Combine(Path.GetTempPath(), "RageForge", e.Name + ".bk2");
                Directory.CreateDirectory(Path.GetDirectoryName(bk2Path)!);
                if (!File.Exists(bk2Path) || new FileInfo(bk2Path).Length != _data.Length)
                {
                    Status = "Preparing video...";
                    await File.WriteAllBytesAsync(bk2Path, _data, ct);
                }

                var workDir = Path.Combine(Path.GetTempPath(), "RageForge", "vidplay_" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(workDir);
                _videoWorkDir = workDir;
                _videoWavBytes = null;
                _videoFrameDigits = 0;
                _videoFrameBase = 0;

                var tracks = Bk2Info.ReadAudioTrackIds(_data);
                if (tracks.Length > 0)
                {
                    Status = "Decoding audio...";
                    var wavPath = Path.Combine(workDir, "audio.wav");
                    await RunToolAsync(rad, $"BinkConv \"{ToolPaths.ToolArgPath(rad, bk2Path)}\" \"{ToolPaths.ToolArgPath(rad, wavPath)}\" /NoVideo /InputTrack{tracks.Min()} /O /#", ct);
                    ct.ThrowIfCancellationRequested();
                    if (File.Exists(wavPath) && new FileInfo(wavPath).Length > 44)
                        _videoWavBytes = await File.ReadAllBytesAsync(wavPath, ct);
                }

                _videoDecodeCts?.Cancel();
                _videoDecodeCts?.Dispose();
                var decodeCts = _videoDecodeCts = new CancellationTokenSource();
                string scaleArg = info is { Width: > 1280 } ? " /Scale1280,720" : string.Empty;
                var frameOut = Path.Combine(workDir, "frame.jpg");
                var proc = new Process
                {
                    StartInfo = ToolPaths.Hidden(ToolPaths.CreateStartInfo(rad, $"BinkConv \"{ToolPaths.ToolArgPath(rad, bk2Path)}\" \"{ToolPaths.ToolArgPath(rad, frameOut)}\" /NoAudio{scaleArg} /O /#"))
                };
                proc.Start();
                _videoDecoderProc = proc;
                _ = HideProcessWindowsAsync(proc, decodeCts.Token);
                _ = proc.WaitForExitAsync(decodeCts.Token);
            }

            var dir = _videoWorkDir!;
            Status = "Buffering frames...";
            int startFrame = Math.Max(0, (int)(startSeconds * _videoFps));
            int neededFrame = _videoTotalFrames > 0 ? Math.Min(_videoTotalFrames - 1, startFrame + 15) : startFrame + 5;

            for (int wait = 0; wait < 200; wait++)
            {
                ct.ThrowIfCancellationRequested();
                if (_videoFrameDigits == 0)
                {
                    var sample = Directory.EnumerateFiles(dir, "frame*.jpg").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
                    if (sample is not null)
                    {
                        var numStr = Path.GetFileNameWithoutExtension(sample)["frame".Length..];
                        _videoFrameDigits = Math.Max(1, numStr.Length);
                        _videoFrameBase = int.TryParse(numStr, out var firstIdx) ? firstIdx : 0;
                    }
                }
                if (_videoFrameDigits > 0)
                {
                    string checkPath = FramePath(dir, neededFrame, _videoFrameDigits);
                    if (File.Exists(checkPath) || (_videoDecoderProc?.HasExited == true))
                        break;
                }
                await Task.Delay(25, ct);
            }

            if (_videoFrameDigits == 0)
            {
                Status = "Could not decode video frames.";
                return;
            }

            IsVideoPlaying = true;
            Status = string.Empty;
            if (_videoWavBytes is { } wav)
                _player.PlayWavBytes(wav, TimeSpan.FromSeconds(startSeconds));

            var sw = Stopwatch.StartNew();
            double clockOffset = startSeconds;
            int lastShown = -1;
            while (!ct.IsCancellationRequested && !_disposed)
            {
                double elapsed;
                if (_videoWavBytes is not null && _player.PlaybackPositionSeconds is { } audioSec)
                {
                    elapsed = audioSec;
                    clockOffset = audioSec - sw.Elapsed.TotalSeconds;
                }
                else
                {
                    elapsed = clockOffset + sw.Elapsed.TotalSeconds;
                }

                VideoPosition = Math.Clamp(elapsed, 0, VideoDuration);
                VideoTimeText = $"{FormatClock(VideoPosition)} / {FormatClock(VideoDuration)}";

                int frameIdx = Math.Max(0, (int)(elapsed * _videoFps));
                if (_videoTotalFrames > 0 && frameIdx >= _videoTotalFrames)
                    break;

                if (frameIdx != lastShown)
                {
                    bool decoderDone = _videoDecoderProc?.HasExited == true;
                    string curPath = FramePath(dir, frameIdx, _videoFrameDigits);
                    string nextPath = FramePath(dir, frameIdx + 1, _videoFrameDigits);
                    if (File.Exists(curPath) && (decoderDone || File.Exists(nextPath)))
                    {
                        try
                        {
                            var bmp = await Task.Run(() =>
                            {
                                using var fs = new FileStream(curPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                                return new Bitmap(fs);
                            }, ct);
                            if (!ct.IsCancellationRequested && !_disposed)
                            {
                                VideoFrame = bmp;
                                lastShown = frameIdx;
                            }
                        }
                        catch (Exception ex) when (ex is IOException or ArgumentException)
                        {
                        }
                    }
                    else if (decoderDone && !File.Exists(curPath))
                    {
                        break;
                    }
                }

                await Task.Delay(8, ct);
            }

            if (!ct.IsCancellationRequested)
            {
                _player.Stop();
                IsVideoPlaying = false;
                VideoPosition = VideoDuration;
                VideoTimeText = $"{FormatClock(VideoDuration)} / {FormatClock(VideoDuration)}";
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Status = $"Playback failed: {ex.Message}";
            IsVideoPlaying = false;
            _player.Stop();
        }
    }

    private int _videoFrameBase;

    private string FramePath(string dir, int index, int digits) =>
        Path.Combine(dir, "frame" + (index + _videoFrameBase).ToString($"D{digits}", System.Globalization.CultureInfo.InvariantCulture) + ".jpg");

    private static string FormatClock(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    private void CleanupVideoSession()
    {
        StopVideo();
        _videoDecodeCts?.Cancel();
        _videoDecodeCts?.Dispose();
        _videoDecodeCts = null;

        var proc = _videoDecoderProc;
        _videoDecoderProc = null;
        try
        {
            if (proc is { HasExited: false })
                proc.Kill(entireProcessTree: true);
        }
        catch { }
        proc?.Dispose();

        _videoWavBytes = null;
        _videoFrameDigits = 0;
        VideoFrame = null;
        VideoPosition = 0;
        VideoTimeText = string.Empty;

        var dir = _videoWorkDir;
        _videoWorkDir = null;
        if (dir is not null)
        {
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 10; i++)
                {
                    try
                    {
                        if (Directory.Exists(dir))
                            Directory.Delete(dir, recursive: true);
                        break;
                    }
                    catch
                    {
                        await Task.Delay(200);
                    }
                }
            });
        }
    }

    public string SuggestedExportName()
    {
        string ext = Mode switch
        {
            PreviewMode.Model => "glb",
            PreviewMode.Audio => "wav",
            PreviewMode.Video => FindRadVideo() is not null && FindFfmpeg() is not null ? "mp4" : "bk2",
            PreviewMode.Shader => ShowHlsl ? "hlsl" : "s",
            PreviewMode.Image => "png",
            _ => _row.Entry?.Kind switch { ResourceKind.Xml => "xml", ResourceKind.Text => "txt", _ => "bin" },
        };
        string stem = Mode == PreviewMode.Shader && SelectedShader is { } s ? $"shader_{s.Index:D5}"
            : SelectedDictTexture is { } dt ? dt.Name
            : _row.Entry?.Name ?? _row.Name;
        foreach (var c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        return $"{stem}.{ext}";
    }

    public async Task ExportAsync(string path)
    {
        try
        {
            switch (Mode)
            {
                case PreviewMode.Model when _meshList is { } meshes:
                    await Task.Run(() => GltfExport.WriteGlb(meshes, path));
                    break;
                case PreviewMode.Model when Scene is not null:
                    Status = "Use CLI 'export' to export map placements or interiors.";
                    return;
                case PreviewMode.Video when Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mov":
                    await ExportVideoConvertedAsync(path);
                    break;
                case PreviewMode.Audio when SelectedTrack is { } t:
                    await Task.Run(() =>
                    {
                        using var fs = File.Create(path);
                        AwcDecoder.WriteWav(fs, t.Audio);
                    });
                    break;
                case PreviewMode.Shader:
                    await File.WriteAllTextAsync(path, ShaderText);
                    break;
                case PreviewMode.Image when _texture is { } tx:
                    await Task.Run(() => Png.Write(path, tx.Rgba, tx.Width, tx.Height));
                    break;
                default:
                    if (_data is null)
                    {
                        Status = "Nothing to export.";
                        return;
                    }
                    await File.WriteAllBytesAsync(path, _data);
                    break;
            }
            Status = $"Exported to {path}";
        }
        catch (Exception ex)
        {
            Status = $"Export failed: {ex.Message}";
        }
    }

    private async Task ExportVideoConvertedAsync(string outputPath)
    {
        if (_data is null || _row.Entry is not { } e)
            throw new InvalidOperationException("No video data loaded.");
        var rad = FindRadVideo() ?? throw new FileNotFoundException("radvideo64.exe not found next to CrabForge or in RADVideo.");
        var ffmpeg = FindFfmpeg() ?? throw new FileNotFoundException("ffmpeg not found in PATH or next to CrabForge.");

        var bk2Path = Path.Combine(Path.GetTempPath(), "RageForge", e.Name + ".bk2");
        Directory.CreateDirectory(Path.GetDirectoryName(bk2Path)!);
        if (!File.Exists(bk2Path) || new FileInfo(bk2Path).Length != _data.Length)
            await File.WriteAllBytesAsync(bk2Path, _data);

        var workDir = Path.Combine(Path.GetTempPath(), "RageForge", "conv_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(workDir);
        try
        {
            var info = Bk2Info.Parse(_data, (ulong)_data.Length);
            double fps = info is { Fps: > 0 } bk ? bk.Fps : 30.0;
            var tracks = Bk2Info.ReadAudioTrackIds(_data);

            var wavPath = Path.Combine(workDir, "audio.wav");
            bool hasAudio = false;
            if (tracks.Length > 0)
            {
                Status = "Exporting video: decoding audio...";
                await RunToolAsync(rad, $"BinkConv \"{ToolPaths.ToolArgPath(rad, bk2Path)}\" \"{ToolPaths.ToolArgPath(rad, wavPath)}\" /NoVideo /InputTrack{tracks.Min()} /O /#");
                hasAudio = File.Exists(wavPath) && new FileInfo(wavPath).Length > 44;
            }

            Status = "Exporting video: decoding frames...";
            var frameOut = Path.Combine(workDir, "frame.jpg");
            await RunToolAsync(rad, $"BinkConv \"{ToolPaths.ToolArgPath(rad, bk2Path)}\" \"{ToolPaths.ToolArgPath(rad, frameOut)}\" /NoAudio /O /#");

            var firstFrame = Directory.GetFiles(workDir, "frame*.jpg").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault()
                ?? throw new InvalidOperationException("radvideo64.exe did not output any video frames.");
            int digits = Path.GetFileNameWithoutExtension(firstFrame).Length - "frame".Length;
            string pattern = digits > 1 ? $"frame%0{digits}d.jpg" : "frame%d.jpg";
            string framePattern = Path.Combine(workDir, pattern);

            Status = $"Exporting video: encoding {Path.GetExtension(outputPath).TrimStart('.').ToUpperInvariant()}...";
            string fpsStr = fps.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            bool isMp4 = Path.GetExtension(outputPath).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
            var ffArgs = new StringBuilder();
            ffArgs.Append($"-y -framerate {fpsStr} -start_number 0 -i \"{framePattern}\" ");
            if (hasAudio)
                ffArgs.Append($"-i \"{wavPath}\" ");
            ffArgs.Append("-vf \"pad=ceil(iw/2)*2:ceil(ih/2)*2\" -c:v libx264 -crf 18 -preset medium -pix_fmt yuv420p ");
            if (hasAudio)
                ffArgs.Append("-c:a aac -b:a 192k -shortest ");
            if (isMp4)
                ffArgs.Append("-movflags +faststart ");
            ffArgs.Append($"\"{outputPath}\"");

            var (code, err) = await RunToolAsync(ffmpeg, ffArgs.ToString());
            if (code != 0)
                throw new InvalidOperationException($"ffmpeg exited with code {code}: {err.Split('\n').LastOrDefault(l => !string.IsNullOrWhiteSpace(l))}");
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private static async Task<(int ExitCode, string Stderr)> RunToolAsync(string exe, string args, CancellationToken ct = default)
    {
        using var proc = new Process
        {
            StartInfo = ToolPaths.Hidden(ToolPaths.CreateStartInfo(exe, args), redirectStderr: true)
        };
        proc.Start();
        using var killReg = ct.Register(() =>
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
        });
        using var hideCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = HideProcessWindowsAsync(proc, hideCts.Token);
        var errTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync(ct);
        hideCts.Cancel();
        var err = await errTask;
        return (proc.ExitCode, err);
    }

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    private static async Task HideProcessWindowsAsync(Process proc, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        int pid;
        try { pid = proc.Id; } catch { return; }
        nint prevFg = GetForegroundWindow();

        for (int i = 0; i < 200 && !ct.IsCancellationRequested; i++)
        {
            bool exited;
            try { exited = proc.HasExited; } catch { return; }
            if (exited) return;

            bool stoleFocus = false;
            EnumWindows((hWnd, _) =>
            {
                GetWindowThreadProcessId(hWnd, out uint wPid);
                if (wPid == (uint)pid)
                {
                    if (GetForegroundWindow() == hWnd)
                        stoleFocus = true;
                    ShowWindow(hWnd, 0);
                }
                return true;
            }, 0);

            if (stoleFocus && prevFg != 0)
                SetForegroundWindow(prevFg);

            try { await Task.Delay(15, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void ShowModel(IndexEntry e, List<DecodedMesh> meshes)
    {
        _modelEntry = e;
        _allMeshes = meshes;
        _originalTextures = meshes.Select(m => m.Texture).ToList();
        _meshSlotHashes = meshes.Select(m =>
            m.TextureHashes.Concat(m.TextureParams.Select(p => p.Hash))
                .Where(h => h != 0)
                .Distinct()
                .ToArray()).ToList();
        _meshSlotIndex.Clear();

        _suppressMeshFilter = true;
        try
        {
            MeshLayers.Clear();
            for (int i = 0; i < meshes.Count; i++)
            {
                var m = meshes[i];
                int tris = m.Indices.Count / 3;
                string shaderLabel = m.Shader != 0 ? $"0x{m.Shader:X8}" : "default";
                MeshLayers.Add(new MeshLayerItem(
                    i,
                    tris,
                    shaderLabel,
                    _meshSlotHashes[i].Length,
                    m.Texture is not null,
                    ApplyMeshFilter));
            }
        }
        finally
        {
            _suppressMeshFilter = false;
        }

        OnPropertyChanged(nameof(MeshPanelButtonText));
        Mode = PreviewMode.Model;
        ApplyMeshFilter();
    }

    private void ApplyMeshFilter()
    {
        if (_suppressMeshFilter || _allMeshes is null || _modelEntry is not { } e)
            return;

        var visible = new List<DecodedMesh>(_allMeshes.Count);
        for (int i = 0; i < _allMeshes.Count; i++)
        {
            if (i < MeshLayers.Count && !MeshLayers[i].IsVisible)
                continue;
            var m = _allMeshes[i];
            if (TexturedMeshesOnly && m.Texture is null)
                continue;
            visible.Add(m);
        }

        _meshList = visible;
        Meshes = visible;
        RequestRender();

        long verts = visible.Sum(m => (long)m.Positions.Count);
        long tris = visible.Sum(m => (long)m.Indices.Count / 3);
        int textured = visible.Count(m => m.Texture is not null);
        string meshCountText = visible.Count == _allMeshes.Count
            ? $"{visible.Count} meshes ({textured} textured)"
            : $"{visible.Count}/{_allMeshes.Count} meshes ({textured} textured)";
        Info = $"{Categorizer.Label(e.Category)}    {meshCountText}    {verts:N0} vertices    {tris:N0} triangles";
    }

    public void Rotate(float dYaw, float dPitch)
    {
        _yaw += dYaw;
        _pitch = Math.Clamp(_pitch + dPitch, -1.5f, 1.5f);
        RequestRender();
    }

    public void Zoom(float factor)
    {
        _zoom = Math.Clamp(_zoom * factor, 0.1f, 20f);
        RequestRender();
    }

    public void ResetView()
    {
        _yaw = 0.6f;
        _pitch = 0.5f;
        _zoom = 1f;
        RequestRender();
    }

    public void SetViewport(int width, int height)
    {
        width = Math.Max(16, width);
        height = Math.Max(16, height);
        if (width == _viewW && height == _viewH) return;
        _viewW = width;
        _viewH = height;
        RequestRender();
    }

    private async void RequestRender()
    {
        if (_meshList is null || !UseSoftware) return;
        if (_rendering)
        {
            _renderPending = true;
            return;
        }

        _rendering = true;
        try
        {
            do
            {
                _renderPending = false;
                var meshes = _meshList;
                if (meshes is null) break;
                int w = _viewW, h = _viewH;
                float yaw = _yaw, pitch = _pitch, zoom = _zoom;
                var frame = _frame;
                var rgba = await Task.Run(() => SoftwareRenderer.Render(meshes, w, h, yaw, pitch, zoom, frame));
                _frame = rgba;
                if (meshes == _meshList && !_disposed)
                    Image = BitmapFactory.FromRgba(rgba, w, h);
            }
            while (_renderPending);
        }
        catch (Exception ex)
        {
            Status = $"Render failed: {ex.Message}";
        }
        finally
        {
            _rendering = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_favorites is not null)
            _favorites.Changed -= OnFavoritesChanged;
        CleanupVideoSession();
        _player.Dispose();
        _cts.Cancel();
        _shaderCts?.Cancel();
        _shaderCts?.Dispose();
        _meshList = null;
        Meshes = null;
        Scene = null;
        Image = null;
    }
}
