using EqLog.Core;

namespace EqLog.Application.Wiki;

/// <summary>Application-owned priority and abandonment identity for one shared enrichment operation.</summary>
public sealed class WikiRequestContext(WikiPriority priority, string name = "Wiki request")
{
    public string Name { get; } = name;
    private int _priority = (int)priority;
    private readonly TaskCompletionSource _abandoned = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Abandoned
    {
        get
        {
            return _abandoned.Task;
        }
    }
    public bool IsAbandoned
    {
        get
        {
            return _abandoned.Task.IsCompleted;
        }
    }
    public WikiPriority Priority
    {
        get
        {
            return (WikiPriority)Volatile.Read(ref _priority);
        }
    }
    public void Abandon()
    {
        _abandoned.TrySetResult();
    }
    public void Promote(WikiPriority priority)
    {
        int previous;
        do
        {
            previous = Volatile.Read(ref _priority);
            if (previous <= (int)priority)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref _priority, (int)priority, previous) != previous);
    }
}

/// <summary>Network failures crossing the transport boundary without an Application dependency on HTTP.</summary>
/// <remarks><paramref name="accessProblem"/> marks failures fixed by settings (lookup name, blocked app) rather than the wiki.</remarks>
public sealed class WikiTransportException(string message, Exception innerException, bool accessProblem = false)
    : Exception(message, innerException)
{
    public bool IsAccessProblem { get; } = accessProblem;
}

public interface IWikiTransport : IAsyncDisposable
{
    WikiActivitySnapshot Snapshot();
    int PendingCount
    {
        get;
    }
    void RecordFailure(string name, Exception error);
    void RecordCompletion(string name, bool cacheHit);
    Task<MobWikiInfo> FindMobAsync(string mob, WikiRequestContext context, CancellationToken cancellationToken);
    Task<SpellResistanceInfo> FindSpellAsync(string spell, WikiRequestContext context, CancellationToken cancellationToken);
    Task<QuestLookupResult> FindQuestAsync(string item, WikiRequestContext context, CancellationToken cancellationToken);
    Task<ItemEffectInfo> FindItemEffectsAsync(string item, WikiRequestContext context, CancellationToken cancellationToken);
    Task<SkyQuestCatalog> FindSkyAsync(WikiRequestContext context, CancellationToken cancellationToken);
    Task<TradeskillWikiPage> FindTradeskillAsync(TradeskillPageKind kind, string title,
        WikiRequestContext context, CancellationToken cancellationToken);

    /// <summary>Downloads an image upload; null when it does not exist, is too large, or is not an image.</summary>
    Task<byte[]?> FindImageAsync(string url, WikiRequestContext context, CancellationToken cancellationToken);
}

/// <summary>Locally downloaded structured wiki data consulted before, or instead of, live wiki lookups.</summary>
public interface IWikiDataset
{
    /// <summary>The local path of an item's icon, or null when the dataset cannot answer and the wiki should be asked.</summary>
    string? FindItemIcon(string item);

    /// <summary>Level, class, race and location from the dataset, used when a live NPC lookup is unavailable.</summary>
    MobWikiInfo? FindMob(string mob);
}

public interface IWikiCacheRepository
{
    IReadOnlyList<string> LoadWarnings
    {
        get;
    }
    Task<IReadOnlyList<QuestLookupResult>> LoadQuestsAsync(CancellationToken cancellationToken = default);
    Task<SkyQuestCatalog?> LoadSkyAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ItemEffectInfo>> LoadItemEffectsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TradeskillWikiPage>> LoadTradeskillsAsync(CancellationToken cancellationToken = default);
    Task SaveMobMetadataAsync(MobResistanceStore mobs, CancellationToken cancellationToken = default);
    Task SaveQuestAsync(QuestLookupResult result, CancellationToken cancellationToken = default);
    Task SaveSkyAsync(SkyQuestCatalog catalog, CancellationToken cancellationToken = default);
    Task SaveItemEffectsAsync(ItemEffectInfo result, CancellationToken cancellationToken = default);
    Task SaveTradeskillAsync(TradeskillWikiPage result, CancellationToken cancellationToken = default);
    Task FlushAsync(CancellationToken cancellationToken = default);
    Task ResetAsync(MobResistanceStore mobs, CancellationToken cancellationToken = default);

    /// <summary>The local path of a downloaded icon, or null when it has not been downloaded.</summary>
    /// <param name="cacheName">A file name made only of safe characters, as built by <see cref="WikiService"/>.</param>
    string? FindIcon(string cacheName);

    /// <summary>Stores a downloaded icon and returns its local path.</summary>
    Task<string> SaveIconAsync(string cacheName, byte[] data, CancellationToken cancellationToken = default);

    /// <summary>When an icon lookup last found no picture or failed, or null when none is recorded.</summary>
    /// <param name="missName">A plain file name built by <see cref="WikiService"/>.</param>
    DateTime? FindIconMiss(string missName);

    /// <summary>Records, across restarts, that an icon lookup found no picture or failed now.</summary>
    Task SaveIconMissAsync(string missName, CancellationToken cancellationToken = default);
}
