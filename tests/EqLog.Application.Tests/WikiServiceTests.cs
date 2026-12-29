using EqLog.Application.Wiki;
using EqLog.Core;

namespace EqLog.Application.Tests;

public sealed class WikiServiceTests
{
    [Fact]
    public async Task CacheWriteFailureIsVisibleAndCachedResultRetriesWithoutAnotherFetch()
    {
        var transport = new Transport();
        var caches = new Caches { Fail = true };
        await using var service = new WikiService(transport, new(), caches);
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.CacheWriteFailed += (_, error) => reported.TrySetResult(error);
        var first = await service.GetQuestAsync("Item", WikiPriority.Interactive, false, default);
        Assert.IsType<IOException>(await reported.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.NotNull(service.GetCacheError("quest:Item"));
        Assert.Contains(service.GetActivity().Recent, result => result.IsError);
        caches.Fail = false;
        var second = await service.GetQuestAsync("Item", WikiPriority.Interactive, false, default);
        Assert.Same(first, second);
        Assert.Null(service.GetCacheError("quest:Item"));
        Assert.Equal(1, transport.Fetches);
        Assert.Equal(2, caches.Writes);
    }

    [Fact]
    public async Task FailedForcedRefreshPreservesLastGoodResult()
    {
        var transport = new Transport();
        await using var service = new WikiService(transport, new(), new Caches());
        var first = await service.GetQuestAsync("Item", WikiPriority.Interactive, false, default);
        transport.Fail = true;
        await Assert.ThrowsAsync<WikiTransportException>(() => service.GetQuestAsync("Item", WikiPriority.Interactive, true, default));
        Assert.Same(first, await service.GetQuestAsync("Item", WikiPriority.Interactive, false, default));
        Assert.Equal(2, transport.Fetches);
    }

    [Fact]
    public async Task TradeskillCacheFailureRetriesWithoutRefetchAndForceFailureKeepsLastGoodPage()
    {
        var transport = new Transport();
        var caches = new Caches { Fail = true };
        await using var service = new WikiService(transport, new(), caches);
        string key = TradeskillQueries.CacheKey(TradeskillPageKind.Skill, "Alchemy");

        var first = await service.GetTradeskillAsync(TradeskillPageKind.Skill, "Alchemy", WikiPriority.Interactive, false, default);
        Assert.NotNull(service.GetCacheError(key));
        caches.Fail = false;
        Assert.Same(first, await service.GetTradeskillAsync(TradeskillPageKind.Skill, "Alchemy", WikiPriority.Interactive, false, default));
        Assert.Equal(1, transport.Fetches);
        Assert.Equal(2, caches.Writes);
        Assert.Null(service.GetCacheError(key));
        transport.Fail = true;
        await Assert.ThrowsAsync<WikiTransportException>(() =>
            service.GetTradeskillAsync(TradeskillPageKind.Skill, "Alchemy", WikiPriority.Interactive, true, default));
        Assert.Same(first, await service.GetTradeskillAsync(TradeskillPageKind.Skill, "Alchemy", WikiPriority.Interactive, false, default));
    }

    [Fact]
    public async Task TradeskillKindsHaveSeparateCachesAndExpiredDataRefreshes()
    {
        var transport = new Transport();
        await using var service = new WikiService(transport, new(), new Caches());
        service.SeedTradeskill(new(TradeskillPageKind.Recipe, "Test_Item", DateTime.UtcNow.AddDays(-2), [], []));

        await service.GetTradeskillAsync(TradeskillPageKind.Recipe, "Test Item", WikiPriority.Interactive, false, default);
        await service.GetTradeskillAsync(TradeskillPageKind.Merchants, "Test_Item", WikiPriority.Interactive, false, default);
        await service.GetTradeskillAsync(TradeskillPageKind.Recipe, "Test_Item", WikiPriority.Interactive, false, default);

        Assert.Equal(2, transport.Fetches);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task TradeskillCatalogRefreshesOldParserDataEvenWhenRecentlyCached(bool currentVersion, int expectedFetches)
    {
        var transport = new Transport();
        await using var service = new WikiService(transport, new(), new Caches());
        service.SeedTradeskill(new(TradeskillPageKind.Skill, "Tailoring", DateTime.UtcNow, [], [])
        {
            CatalogVersion = currentVersion ? Tradeskills.CatalogVersion : 0,
        });

        var first = await service.GetTradeskillAsync(TradeskillPageKind.Skill, "Tailoring", WikiPriority.Interactive, false, default);
        var second = await service.GetTradeskillAsync(TradeskillPageKind.Skill, "Tailoring", WikiPriority.Interactive, false, default);

        Assert.Equal(expectedFetches, transport.Fetches);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task ItemIconDownloadsOnceFromHashedPathThenUsesCache()
    {
        var transport = new Transport { ItemIcon = "Item_590.png", Image = [0x89, 0x50, 0x4E, 0x47] };
        var caches = new Caches();
        await using var service = new WikiService(transport, new(), caches);
        var key = new WikiIconKey(WikiIconKind.Item, "Cloth Cap");

        string? first = await service.GetIconAsync(key, WikiPriority.Background, default);
        string? second = await service.GetIconAsync(new WikiIconKey(WikiIconKind.Item, "Cloth Cap +4"), WikiPriority.Background, default);

        Assert.Equal("icons/item-Item_590.png", first);
        Assert.Equal(first, second);
        Assert.Equal(["https://eqlwiki.com/images/1/13/Item_590.png"], transport.ImageUrls);
        Assert.Equal(1, transport.ItemFetches);
    }

    [Fact]
    public async Task MissingIconImageIsNotRequestedAgain()
    {
        var transport = new Transport { ItemIcon = "Item_590.png" };
        await using var service = new WikiService(transport, new(), new Caches());
        var key = new WikiIconKey(WikiIconKind.Item, "Cloth Cap");

        Assert.Null(await service.GetIconAsync(key, WikiPriority.Background, default));
        Assert.Null(await service.GetIconAsync(key, WikiPriority.Background, default));

        Assert.Single(transport.ImageUrls);
    }

    [Fact]
    public async Task FailedIconLookupWaitsSixHoursAcrossRestartsButAccessProblemsDoNot()
    {
        var transport = new Transport { MobAccessProblem = true };
        var caches = new Caches();
        var key = new WikiIconKey(WikiIconKind.Mob, "A greater sphinx");
        await using (var service = new WikiService(transport, new(), caches))
        {
            await Assert.ThrowsAsync<WikiTransportException>(() => service.GetIconAsync(key, WikiPriority.Background, default));
            Assert.Empty(caches.Misses);
            transport.MobAccessProblem = false;
            await Assert.ThrowsAsync<WikiTransportException>(() => service.GetIconAsync(key, WikiPriority.Background, default));
        }
        Assert.Equal(2, transport.Fetches);

        await using (var restarted = new WikiService(transport, new(), caches))
        {
            Assert.Null(await restarted.GetIconAsync(key, WikiPriority.Background, default));
            Assert.Equal(2, transport.Fetches);
            caches.Misses[caches.Misses.Keys.Single()] = DateTime.UtcNow - WikiService.IconRetryDelay;
            await Assert.ThrowsAsync<WikiTransportException>(() => restarted.GetIconAsync(key, WikiPriority.Background, default));
        }
        Assert.Equal(3, transport.Fetches);
    }

    [Fact]
    public async Task ItemCachedBeforeIconsRefetchesPageOnceForIcon()
    {
        var transport = new Transport { ItemIcon = "", Image = [1] };
        await using var service = new WikiService(transport, new(), new Caches());
        service.SeedItemEffects(new("Cloth Cap", "", DateTime.UtcNow, true, [], ""));
        var key = new WikiIconKey(WikiIconKind.Item, "Cloth Cap");

        Assert.Null(await service.GetIconAsync(key, WikiPriority.Background, default));
        Assert.Null(await service.GetIconAsync(key, WikiPriority.Background, default));

        Assert.Equal(1, transport.ItemFetches);
        Assert.Empty(transport.ImageUrls);
    }

    [Fact]
    public async Task DatasetItemIconIsUsedWithoutWikiRequests()
    {
        var transport = new Transport { ItemIcon = "Item_590.png", Image = [1] };
        await using var service = new WikiService(transport, new(), new Caches(), new Dataset());

        Assert.Equal("dataset/Cloth Cap.png",
            await service.GetIconAsync(new(WikiIconKind.Item, "Cloth Cap +1"), WikiPriority.Background, default));
        Assert.Equal("icons/item-Item_590.png",
            await service.GetIconAsync(new(WikiIconKind.Item, "Other Item"), WikiPriority.Background, default));

        Assert.Equal(1, transport.ItemFetches);
        Assert.Single(transport.ImageUrls);
    }

    [Fact]
    public async Task UnavailableMobLookupFallsBackToDatasetWithoutSavingIt()
    {
        var transport = new Transport();
        var mobs = new MobResistanceStore();
        await using var service = new WikiService(transport, mobs, new Caches(), new Dataset());

        var info = await service.GetMobAsync("Trakanon", WikiPriority.Interactive, false, default);

        Assert.Equal("65", info.Level);
        Assert.Null(mobs.Get("", "Trakanon").Wiki);
        await Assert.ThrowsAsync<WikiTransportException>(() =>
            service.GetMobAsync("Unknown mob", WikiPriority.Interactive, false, default));
    }

    private sealed class Dataset : IWikiDataset
    {
        public string? FindItemIcon(string item)
        {
            return item == "Cloth Cap" ? "dataset/Cloth Cap.png" : null;
        }

        public MobWikiInfo? FindMob(string mob)
        {
            return mob == "Trakanon"
                ? new(mob, "", DateTime.UtcNow, true, "65", "Necromancer", null, new Dictionary<ResistanceType, string>())
                : null;
        }
    }

    private sealed class Caches : IWikiCacheRepository
    {
        public IReadOnlyList<string> LoadWarnings { get; } = [];
        public bool Fail
        {
            get; set;
        }
        public int Writes
        {
            get; private set;
        }
        public Task SaveQuestAsync(QuestLookupResult result, CancellationToken cancellationToken = default)
        {
            Writes++;
            return Fail ? Task.FromException(new IOException("Cache write failed.")) : Task.CompletedTask;
        }
        public Task<IReadOnlyList<QuestLookupResult>> LoadQuestsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<QuestLookupResult>>([]);
        }
        public Task<IReadOnlyList<ItemEffectInfo>> LoadItemEffectsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ItemEffectInfo>>([]);
        }
        public Task<SkyQuestCatalog?> LoadSkyAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<SkyQuestCatalog?>(null);
        }
        public Task SaveMobMetadataAsync(MobResistanceStore mobs, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
        public Task SaveItemEffectsAsync(ItemEffectInfo result, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
        public Task SaveSkyAsync(SkyQuestCatalog catalog, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<TradeskillWikiPage>> LoadTradeskillsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<TradeskillWikiPage>>([]);
        }
        public Task SaveTradeskillAsync(TradeskillWikiPage result, CancellationToken cancellationToken = default)
        {
            Writes++;
            return Fail ? Task.FromException(new IOException("Cache write failed.")) : Task.CompletedTask;
        }
        public Task FlushAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
        public Task ResetAsync(MobResistanceStore mobs, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
        public Dictionary<string, byte[]> Icons { get; } = [];
        public string? FindIcon(string cacheName)
        {
            if (Icons.ContainsKey(cacheName))
            {
                return "icons/" + cacheName;
            }
            return null;
        }
        public Task<string> SaveIconAsync(string cacheName, byte[] data, CancellationToken cancellationToken = default)
        {
            Icons[cacheName] = data;
            return Task.FromResult("icons/" + cacheName);
        }
        public Dictionary<string, DateTime> Misses { get; } = [];
        public DateTime? FindIconMiss(string missName)
        {
            return Misses.TryGetValue(missName, out var when) ? when : null;
        }
        public Task SaveIconMissAsync(string missName, CancellationToken cancellationToken = default)
        {
            Misses[missName] = DateTime.UtcNow;
            return Task.CompletedTask;
        }
    }

    private sealed class Transport : IWikiTransport
    {
        private readonly List<WikiActivityEvent> _events = [];
        public List<string> ImageUrls { get; } = [];
        public byte[]? Image
        {
            get; set;
        }
        public string? ItemIcon
        {
            get; set;
        }
        public int ItemFetches
        {
            get; private set;
        }
        public Task<byte[]?> FindImageAsync(string url, WikiRequestContext context, CancellationToken cancellationToken)
        {
            ImageUrls.Add(url);
            return Task.FromResult(Image);
        }
        public int Fetches
        {
            get; private set;
        }
        public bool Fail
        {
            get; set;
        }
        public int PendingCount
        {
            get
            {
                return 0;
            }
        }
        public Task<QuestLookupResult> FindQuestAsync(string item, WikiRequestContext context, CancellationToken cancellationToken)
        {
            Fetches++;
            return Fail ? Task.FromException<QuestLookupResult>(new WikiTransportException("Offline", new Exception("Offline"))) :
                Task.FromResult(new QuestLookupResult(item, DateTime.UtcNow, []));
        }
        public void RecordFailure(string name, Exception error)
        {
            _events.Add(new(DateTime.UtcNow, name, error.Message, true));
        }
        public void RecordCompletion(string name, bool cacheHit)
        {
            _events.Add(new(DateTime.UtcNow, name, "Completed", false));
        }
        public WikiActivitySnapshot Snapshot()
        {
            return new([], _events.ToArray(), []);
        }
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
        public bool MobAccessProblem
        {
            get; set;
        }
        public Task<MobWikiInfo> FindMobAsync(string mob, WikiRequestContext context, CancellationToken cancellationToken)
        {
            Fetches++;
            return Task.FromException<MobWikiInfo>(new WikiTransportException("Lookup name required",
                new Exception("Lookup name required"), MobAccessProblem));
        }
        public Task<SpellResistanceInfo> FindSpellAsync(string spell, WikiRequestContext context, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
        public Task<ItemEffectInfo> FindItemEffectsAsync(string item, WikiRequestContext context, CancellationToken cancellationToken)
        {
            ItemFetches++;
            return Task.FromResult(new ItemEffectInfo(item, "", DateTime.UtcNow, true, [], "", ItemIcon));
        }
        public Task<SkyQuestCatalog> FindSkyAsync(WikiRequestContext context, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
        public Task<TradeskillWikiPage> FindTradeskillAsync(TradeskillPageKind kind, string title,
            WikiRequestContext context, CancellationToken cancellationToken)
        {
            Fetches++;
            return Fail ? Task.FromException<TradeskillWikiPage>(new WikiTransportException("Offline", new Exception("Offline"))) :
                Task.FromResult(new TradeskillWikiPage(kind, title, DateTime.UtcNow, [], [])
                {
                    CatalogVersion = Tradeskills.CatalogVersion,
                });
        }
    }
}
