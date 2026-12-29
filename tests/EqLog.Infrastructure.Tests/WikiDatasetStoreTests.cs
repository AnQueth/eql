using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using EqLog.Infrastructure.Wiki;

namespace EqLog.Infrastructure.Tests;

public sealed class WikiDatasetStoreTests : IDisposable
{
    private const string Base = "https://test/dataset/";
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "eqlog-dataset-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task RefreshInstallsIndexAndSkipsDownloadWhenVersionIsUnchanged()
    {
        var github = new FakeGitHub();
        github.Publish("v1", BuildPack());
        await using var store = Create(github);

        Assert.True(await store.RefreshAsync());
        string? icon = store.FindItemIcon("Cloth Cap +2");
        Assert.NotNull(icon);
        Assert.Equal(Png, await File.ReadAllBytesAsync(icon));
        Assert.NotNull(store.FindItemIcon("cloth cap (wiki)"));
        Assert.Null(store.FindItemIcon("Unknown Item"));
        var skeleton = store.FindMob("a skeleton")!;
        Assert.Equal("1 - 18", skeleton.Level);
        Assert.Equal("Warrior", skeleton.Class);
        Assert.Equal("Befallen, Lavastorm", skeleton.Stats!.Location);
        Assert.Equal("Old Sebilis (-2133, -679.5)", store.FindMob("Trak")!.Stats!.Location);

        Assert.False(await store.RefreshAsync());
        Assert.Equal(1, github.PackDownloads);

        await using var reloaded = Create(new FakeGitHub());
        await reloaded.LoadAsync();
        Assert.Equal(icon, reloaded.FindItemIcon("Cloth Cap"));
        Assert.Equal("65", reloaded.FindMob("Trakanon")!.Level);
    }

    [Fact]
    public async Task PackFailingManifestHashKeepsPreviousSnapshot()
    {
        var github = new FakeGitHub();
        github.Publish("v1", BuildPack());
        await using var store = Create(github);
        await store.RefreshAsync();
        string? icon = store.FindItemIcon("Cloth Cap");

        github.Publish("v2", BuildPack(), corruptHash: true);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.RefreshAsync());

        Assert.Equal("v1", store.Version);
        Assert.Equal(icon, store.FindItemIcon("Cloth Cap"));
        Assert.True(File.Exists(icon));
        Assert.Single(Directory.GetDirectories(_folder));
    }

    [Fact]
    public async Task NewVersionReplacesSnapshotAndRemovesOldFolder()
    {
        var github = new FakeGitHub();
        github.Publish("v1", BuildPack());
        await using var store = Create(github);
        await store.RefreshAsync();
        string old = Path.GetDirectoryName(Path.GetDirectoryName(store.FindItemIcon("Cloth Cap")!)!)!;

        github.Publish("v2", BuildPack());
        Assert.True(await store.RefreshAsync());

        Assert.Equal("v2", store.Version);
        Assert.False(Directory.Exists(old));
        Assert.NotNull(store.FindItemIcon("Cloth Cap"));
    }

    private WikiDatasetStore Create(FakeGitHub github)
    {
        return new(new HttpClient(github), _folder, ownsHttp: true, baseUrl: Base);
    }

    private static byte[] BuildPack()
    {
        var pack = new
        {
            meta = new { schemaVersion = 3 },
            zones = new[] { new { name = "Ignored" } },
            items = new object[]
            {
                new { name = "Cloth Cap", wikiTitle = "Cloth Cap (wiki)", iconId = 639 },
                new { name = "No Icon", wikiTitle = "No Icon", iconId = (int?)null },
            },
            npcs = new object[]
            {
                new { name = "A skeleton", zone = "Befallen", levelMin = 1, levelMax = 5, @class = "Warrior", race = "Undead" },
                new { name = "A skeleton", zone = "Lavastorm", levelMin = 12, levelMax = 18, @class = "Warrior", race = "Undead" },
                new
                {
                    name = "Trakanon", wikiTitle = "Trakanon", aliases = new[] { "Trak" }, zone = "Old Sebilis",
                    levelMin = 65, levelMax = 65, @class = "Necromancer", race = "Dragon", loc = new[] { -2133, -679.5 }
                },
            },
            icons = new Dictionary<string, string>
            {
                ["639"] = "data:image/png;base64," + Convert.ToBase64String(Png),
                ["../evil"] = "data:image/png;base64," + Convert.ToBase64String(Png),
            },
        };
        using var gz = new MemoryStream();
        using (var zip = new GZipStream(gz, CompressionLevel.Fastest, leaveOpen: true))
        {
            JsonSerializer.Serialize(zip, pack);
        }
        return gz.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class FakeGitHub : HttpMessageHandler
    {
        private string _manifest = "";
        private byte[] _pack = [];

        public int PackDownloads
        {
            get; private set;
        }

        public void Publish(string version, byte[] pack, bool corruptHash = false)
        {
            _pack = pack;
            _manifest = JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                version,
                pack = WikiDatasetStore.PackName,
                encoding = "gzip",
                sha256 = corruptHash ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(pack)),
                bytes = pack.Length,
            });
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            if (url == Base + "manifest.json")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_manifest) });
            }
            if (url == Base + WikiDatasetStore.PackName)
            {
                PackDownloads++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_pack) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
