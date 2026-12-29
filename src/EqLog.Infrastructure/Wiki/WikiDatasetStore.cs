using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using EqLog.Application.Wiki;
using EqLog.Core;
using EqLog.Infrastructure.Persistence;

namespace EqLog.Infrastructure.Wiki;

/// <summary>
/// Keeps a local copy of the public EQLWiki dataset published on the Maergoth/EQL-EOZ <c>dataset</c> branch.
/// The raw manifest is checked at most hourly; a changed version's gzip pack is downloaded, verified against the
/// manifest's size and SHA-256, and reduced to a compact index. The last valid copy stays in use until a new one passes.
/// </summary>
public sealed partial class WikiDatasetStore : IWikiDataset, IAsyncDisposable
{
    public const string DefaultBaseUrl = "https://raw.githubusercontent.com/Maergoth/EQL-EOZ/dataset/";
    public const string PackName = "eqlwiki-eye-of-zomm-data.json.gz";
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(1);
    private const long MaxPackBytes = 64L * 1024 * 1024;
    private const int MaxIconBytes = 512 * 1024;
    private const int MaxMobZones = 3;
    private const string StateFile = "state.json";
    private const string IndexFile = "index.json";
    private const string IconsFolder = "icons";
    private static readonly JsonSerializerOptions PackJson = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _folder;
    private readonly string _baseUrl;
    private readonly TimeSpan _interval;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private volatile Snapshot? _snapshot;
    private DatasetState? _state;
    private Task _loop = Task.CompletedTask;
    private bool _disposed;

    public WikiDatasetStore(HttpClient http, string folder, bool ownsHttp = false, TimeSpan? interval = null,
        string baseUrl = DefaultBaseUrl, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        _http = http;
        _ownsHttp = ownsHttp;
        _folder = Path.GetFullPath(folder);
        _baseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        _interval = interval ?? DefaultInterval;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised on the background loop when a check or download fails; the previous snapshot stays in use.</summary>
    public event Action<Exception>? RefreshFailed;

    /// <summary>Raised after a new dataset version is installed.</summary>
    public event Action<string>? Updated;

    /// <summary>The installed dataset version, or null before one is available.</summary>
    public string? Version
    {
        get
        {
            return _snapshot?.Version;
        }
    }

    public string? FindItemIcon(string item)
    {
        var snapshot = _snapshot;
        if (snapshot is null || string.IsNullOrWhiteSpace(item))
        {
            return null;
        }
        if (!snapshot.Index.ItemIcons.TryGetValue(ItemNames.Normalize(item), out string? iconId))
        {
            return null;
        }
        string path = Path.Combine(snapshot.Folder, IconsFolder, iconId + ".png");
        if (File.Exists(path))
        {
            return path;
        }
        return null;
    }

    public MobWikiInfo? FindMob(string mob)
    {
        var snapshot = _snapshot;
        if (snapshot is null || string.IsNullOrWhiteSpace(mob))
        {
            return null;
        }
        if (!snapshot.Index.Mobs.TryGetValue(mob.Trim(), out var entry))
        {
            return null;
        }
        return new(entry.Title, QuestLookup.PageUrl(entry.Title), _time.GetUtcNow().UtcDateTime, true,
            entry.Level, entry.Class, null, new Dictionary<ResistanceType, string>(),
            Stats: new MobWikiStats(entry.Race, null, null, null, null, null, null, null, null, null, entry.Location),
            Quests: [], IconFile: "");
    }

    /// <summary>Loads the installed snapshot, then checks the manifest whenever the interval has elapsed.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_loop.IsCompleted)
        {
            return;
        }
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>Reads the installed index from disk; a missing or damaged install is replaced by the next check.</summary>
    public async Task LoadAsync(CancellationToken token = default)
    {
        try
        {
            _state = await AtomicFile.ReadJsonAsync<DatasetState>(Path.Combine(_folder, StateFile), ct: token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            _state = null;
        }
        if (_state is null || !IsVersion(_state.Version))
        {
            _state = null;
            return;
        }
        string folder = Path.Combine(_folder, _state.Version);
        try
        {
            var index = await AtomicFile.ReadJsonAsync<DatasetIndex>(Path.Combine(folder, IndexFile), ct: token)
                .ConfigureAwait(false);
            if (index?.ItemIcons is not null && index.Mobs is not null)
            {
                _snapshot = new(_state.Version, folder, index.WithIgnoreCase());
                return;
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
        }
        // Force a fresh download on the next check.
        _state = null;
    }

    /// <summary>Checks the manifest and installs its pack when the version differs from the local snapshot.</summary>
    /// <returns>True when a new snapshot was installed.</returns>
    public async Task<bool> RefreshAsync(CancellationToken token = default)
    {
        await _refreshGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var manifest = await ReadManifestAsync(token).ConfigureAwait(false);
            string version = manifest.Version!;
            DateTime now = _time.GetUtcNow().UtcDateTime;
            if (_snapshot is not null && string.Equals(_snapshot.Version, version, StringComparison.Ordinal))
            {
                await SaveStateAsync(new(version, now), token).ConfigureAwait(false);
                return false;
            }
            var snapshot = await InstallAsync(manifest, token).ConfigureAwait(false);
            await SaveStateAsync(new(version, now), token).ConfigureAwait(false);
            _snapshot = snapshot;
            DeleteStaleFolders(snapshot.Folder);
            Updated?.Invoke(version);
            return true;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        try
        {
            await LoadAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RefreshFailed?.Invoke(ex);
        }
        DateTime? failedUtc = null;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(NextCheckDelay(failedUtc), _time, token).ConfigureAwait(false);
                await RefreshAsync(token).ConfigureAwait(false);
                failedUtc = null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failedUtc = _time.GetUtcNow().UtcDateTime;
                RefreshFailed?.Invoke(ex);
            }
        }
    }

    private TimeSpan NextCheckDelay(DateTime? failedUtc)
    {
        DateTime now = _time.GetUtcNow().UtcDateTime;
        DateTime last = failedUtc ?? _state?.CheckedUtc ?? DateTime.MinValue;
        if (failedUtc is null && _snapshot is null)
        {
            return TimeSpan.Zero;
        }
        DateTime due = last == DateTime.MinValue ? now : last + _interval;
        return due <= now ? TimeSpan.Zero : due - now;
    }

    private async Task<DatasetManifest> ReadManifestAsync(CancellationToken token)
    {
        using var response = await _http.GetAsync(_baseUrl + "manifest.json", HttpCompletionOption.ResponseHeadersRead,
            token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var manifest = await JsonSerializer.DeserializeAsync<DatasetManifest>(stream, PackJson, token).ConfigureAwait(false);
        if (manifest is null || manifest.SchemaVersion != 1 || !IsVersion(manifest.Version) ||
            !string.Equals(manifest.Pack, PackName, StringComparison.Ordinal) ||
            !string.Equals(manifest.Encoding, "gzip", StringComparison.OrdinalIgnoreCase) ||
            manifest.Sha256 is null || !Sha256Text().IsMatch(manifest.Sha256) ||
            manifest.Bytes is <= 0 or > MaxPackBytes)
        {
            throw new InvalidDataException("The EQLWiki dataset manifest is not supported.");
        }
        return manifest;
    }

    private async Task<Snapshot> InstallAsync(DatasetManifest manifest, CancellationToken token)
    {
        Directory.CreateDirectory(_folder);
        string staging = Path.Combine(_folder, "staging-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            string packPath = Path.Combine(staging, PackName);
            await DownloadPackAsync(manifest, packPath, token).ConfigureAwait(false);
            var index = await BuildIndexAsync(packPath, staging, token).ConfigureAwait(false);
            string target = Path.Combine(_folder, manifest.Version!);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
            Directory.Move(staging, target);
            return new(manifest.Version!, target, index);
        }
        finally
        {
            TryDeleteFolder(staging);
        }
    }

    private async Task DownloadPackAsync(DatasetManifest manifest, string path, CancellationToken token)
    {
        using var response = await _http.GetAsync(_baseUrl + PackName, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } length && length != manifest.Bytes)
        {
            throw new InvalidDataException("The EQLWiki dataset size does not match its manifest.");
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
            FileOptions.Asynchronous))
        {
            byte[] buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > manifest.Bytes)
                {
                    throw new InvalidDataException("The EQLWiki dataset is larger than its manifest.");
                }
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
            if (total != manifest.Bytes)
            {
                throw new InvalidDataException("The EQLWiki dataset size does not match its manifest.");
            }
        }
        if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), manifest.Sha256,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The EQLWiki dataset hash does not match its manifest.");
        }
    }

    private static async Task<DatasetIndex> BuildIndexAsync(string packPath, string folder, CancellationToken token)
    {
        DatasetPack? pack;
        await using (var file = AtomicFile.OpenRead(packPath))
        await using (var json = new GZipStream(file, CompressionMode.Decompress))
        {
            pack = await JsonSerializer.DeserializeAsync<DatasetPack>(json, PackJson, token).ConfigureAwait(false);
        }
        if (pack?.Items is null || pack.Icons is null || pack.Npcs is null)
        {
            throw new InvalidDataException("The EQLWiki dataset has no items, icons or NPCs.");
        }
        string icons = Path.Combine(folder, IconsFolder);
        Directory.CreateDirectory(icons);
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, dataUrl) in pack.Icons)
        {
            token.ThrowIfCancellationRequested();
            byte[]? data = DecodeIcon(id, dataUrl);
            if (data is null)
            {
                continue;
            }
            await File.WriteAllBytesAsync(Path.Combine(icons, id + ".png"), data, token).ConfigureAwait(false);
            written.Add(id);
        }
        var itemIcons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in pack.Items)
        {
            string? iconId = IconId(item.IconId);
            if (iconId is null || !written.Contains(iconId))
            {
                continue;
            }
            foreach (string? name in new[] { item.Name, item.WikiTitle })
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    itemIcons.TryAdd(ItemNames.Normalize(name), iconId);
                }
            }
        }
        var index = new DatasetIndex(itemIcons, BuildMobs(pack.Npcs));
        await AtomicFile.WriteJsonAsync(Path.Combine(folder, IndexFile), index, ct: token).ConfigureAwait(false);
        return index;
    }

    /// <summary>Merges same-named NPCs (common across zones) into one summary keyed by name, title and alias.</summary>
    private static Dictionary<string, DatasetMob> BuildMobs(List<DatasetNpc> npcs)
    {
        var groups = new Dictionary<string, List<DatasetNpc>>(StringComparer.OrdinalIgnoreCase);
        foreach (var npc in npcs)
        {
            if (string.IsNullOrWhiteSpace(npc.Name))
            {
                continue;
            }
            string key = npc.Name.Trim();
            if (!groups.TryGetValue(key, out var group))
            {
                group = [];
                groups[key] = group;
            }
            group.Add(npc);
        }
        var mobs = new Dictionary<string, DatasetMob>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, group) in groups)
        {
            mobs[name] = Summarize(name, group);
        }
        foreach (var (name, group) in groups)
        {
            foreach (var npc in group)
            {
                foreach (string? alias in (npc.Aliases ?? []).Append(npc.WikiTitle))
                {
                    if (!string.IsNullOrWhiteSpace(alias))
                    {
                        mobs.TryAdd(alias.Trim(), mobs[name]);
                    }
                }
            }
        }
        return mobs;
    }

    private static DatasetMob Summarize(string name, List<DatasetNpc> group)
    {
        int[] levels = group.SelectMany(npc => new[] { npc.LevelMin, npc.LevelMax })
            .Where(level => level is > 0).Select(level => level!.Value).ToArray();
        string? level = null;
        if (levels.Length > 0)
        {
            int min = levels.Min();
            int max = levels.Max();
            level = min == max ? min.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{min} - {max}";
        }
        string? title = group.Select(npc => npc.WikiTitle).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        string[] zones = group.Select(npc => npc.Zone).Where(zone => !string.IsNullOrWhiteSpace(zone))
            .Select(zone => zone!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string? location = null;
        if (zones.Length == 1)
        {
            var loc = group.Select(npc => npc.Loc).FirstOrDefault(value => value is { Count: >= 2 });
            location = loc is null ? zones[0] : zones[0] + " (" +
                string.Join(", ", loc.Select(value => value.ToString(System.Globalization.CultureInfo.InvariantCulture))) + ")";
        }
        else if (zones.Length > 1)
        {
            location = string.Join(", ", zones.Take(MaxMobZones)) +
                (zones.Length > MaxMobZones ? $" and {zones.Length - MaxMobZones} more" : "");
        }
        return new(title ?? name, level, Single(group.Select(npc => npc.Class)), Single(group.Select(npc => npc.Race)),
            location);
    }

    private static string? Single(IEnumerable<string?> values)
    {
        string[] distinct = values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return distinct.Length == 1 ? distinct[0] : null;
    }

    private static byte[]? DecodeIcon(string id, string? dataUrl)
    {
        const string prefix = "data:image/png;base64,";
        if (!IconIdText().IsMatch(id) || dataUrl is null ||
            !dataUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            (dataUrl.Length - prefix.Length) / 4 * 3 > MaxIconBytes)
        {
            return null;
        }
        try
        {
            byte[] data = Convert.FromBase64String(dataUrl[prefix.Length..]);
            return WikiImages.LooksLikeImage(data) ? data : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? IconId(JsonElement value)
    {
        string? id = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString(),
            _ => null
        };
        return id is not null && IconIdText().IsMatch(id) ? id : null;
    }

    private Task SaveStateAsync(DatasetState state, CancellationToken token)
    {
        _state = state;
        return AtomicFile.WriteJsonAsync(Path.Combine(_folder, StateFile), state, ct: token);
    }

    private void DeleteStaleFolders(string current)
    {
        foreach (string folder in Directory.EnumerateDirectories(_folder))
        {
            if (!string.Equals(folder, current, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFolder(folder);
            }
        }
    }

    private static bool IsVersion(string? value)
    {
        return value is not null && VersionText().IsMatch(value) && !value.StartsWith("staging-", StringComparison.Ordinal);
    }

    private static void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An icon may still be open in the UI; a later refresh removes it.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex VersionText();

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Text();

    [GeneratedRegex("^[0-9]{1,9}$")]
    private static partial Regex IconIdText();

    private sealed record Snapshot(string Version, string Folder, DatasetIndex Index);

    private sealed record DatasetState(string Version, DateTime CheckedUtc);

    private sealed record DatasetManifest(int SchemaVersion, string? Version, string? Pack, string? Encoding,
        string? Sha256, long Bytes);

    private sealed record DatasetMob(string Title, string? Level, string? Class, string? Race, string? Location);

    private sealed record DatasetIndex(Dictionary<string, string> ItemIcons, Dictionary<string, DatasetMob> Mobs)
    {
        public DatasetIndex WithIgnoreCase()
        {
            return new(new(ItemIcons, StringComparer.OrdinalIgnoreCase), new(Mobs, StringComparer.OrdinalIgnoreCase));
        }
    }

    private sealed class DatasetPack
    {
        [JsonPropertyName("items")]
        public List<DatasetItem>? Items
        {
            get; set;
        }

        [JsonPropertyName("npcs")]
        public List<DatasetNpc>? Npcs
        {
            get; set;
        }

        [JsonPropertyName("icons")]
        public Dictionary<string, string?>? Icons
        {
            get; set;
        }
    }

    private sealed class DatasetItem
    {
        [JsonPropertyName("name")]
        public string? Name
        {
            get; set;
        }

        [JsonPropertyName("wikiTitle")]
        public string? WikiTitle
        {
            get; set;
        }

        [JsonPropertyName("iconId")]
        public JsonElement IconId
        {
            get; set;
        }
    }

    private sealed class DatasetNpc
    {
        [JsonPropertyName("name")]
        public string? Name
        {
            get; set;
        }

        [JsonPropertyName("wikiTitle")]
        public string? WikiTitle
        {
            get; set;
        }

        [JsonPropertyName("aliases")]
        public List<string>? Aliases
        {
            get; set;
        }

        [JsonPropertyName("zone")]
        public string? Zone
        {
            get; set;
        }

        [JsonPropertyName("levelMin")]
        public int? LevelMin
        {
            get; set;
        }

        [JsonPropertyName("levelMax")]
        public int? LevelMax
        {
            get; set;
        }

        [JsonPropertyName("class")]
        public string? Class
        {
            get; set;
        }

        [JsonPropertyName("race")]
        public string? Race
        {
            get; set;
        }

        [JsonPropertyName("loc")]
        public List<double>? Loc
        {
            get; set;
        }
    }
}
