using System.Net.Http;
using System.Security.Cryptography;
using EqLog.Application.Wiki;
using EqLog.Core;
using EqLog.Infrastructure.Persistence;
using EqLog.Infrastructure.Wiki;

namespace EqLog.Overlay;

internal static class WikiComposition
{
    private const string UserAgent = "EqLogOverlay/1.0 (+https://github.com/AnQueth/eql)";
    private static readonly WikiCacheRepository Caches = new(SettingsComposition.Paths.Folder,
        mobRepository: TrackingComposition.MobRepository);
    public static Task<WikiStartup> LoadAsync()
    {
        return new WikiStartupService(Caches).LoadAsync();
    }

    /// <param name="lookupName">Reads the player's current lookup name; live API lookups stay off while it is empty.</param>
    /// <param name="reportProblem">Receives dataset refresh and signing problems for display.</param>
    public static WikiService CreateService(GameSession session, Func<string?> lookupName, Action<string>? reportProblem = null)
    {
        Caches.ProtectMobWrites(session.MobsWritable);
        var key = WikiRequestSigner.LoadOrCreateKey(
            System.IO.Path.Combine(SettingsComposition.Paths.Folder, "wiki-device-key.bin"),
            data => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser),
            data => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser));
        var signer = new WikiRequestSigner(key, lookupName, new SocketsHttpHandler());
        var http = new HttpClient(signer, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        var transport = new WikiTransport(http, ownsHttp: true, accessProblem: () => signer.AccessProblem);
        signer.StatusReported += status =>
        {
            transport.RecordFailure("EQLWiki signed lookup",
                new InvalidOperationException("EQLWiki reported device status: " + status));
            reportProblem?.Invoke("EQLWiki reported signed-lookup status: " + status);
        };

        var datasetHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        datasetHttp.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        var dataset = new WikiDatasetStore(datasetHttp,
            System.IO.Path.Combine(SettingsComposition.Paths.Folder, "wiki-dataset"), ownsHttp: true);
        dataset.RefreshFailed += error => transport.RecordFailure("Wiki dataset refresh", error);
        dataset.Updated += version => transport.RecordCompletion("Wiki dataset " + version, cacheHit: false);
        dataset.Start();
        return session.CreateWikiService(transport, Caches, dataset);
    }
}
