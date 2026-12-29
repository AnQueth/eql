using System.Net;
using System.Security.Cryptography;
using System.Text;
using EqLog.Infrastructure.Wiki;

namespace EqLog.Infrastructure.Tests;

public sealed class WikiRequestSignerTests
{
    private const string LookupUrl = "https://eqlwiki.com/api.php?action=query&titles=Ice%20Comet%7CFire%20Beetle&format=json";

    [Fact]
    public async Task SignsApiReadsWithVerifiableV2HeaderAndLeavesImagesUnsigned()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var wiki = new FakeWiki();
        using var http = new HttpClient(new WikiRequestSigner(ExportCopy(key), () => "  Player One ", wiki));

        using (await http.GetAsync(LookupUrl))
        {
        }
        using (await http.GetAsync("https://eqlwiki.com/images/a/ab/Item_1.png"))
        {
        }

        Assert.Equal("context." + WikiRequestSigner.AppName + "." + PublicKey(key), wiki.Headers[0]);
        Assert.Null(wiki.Headers[2]);
        string[] parts = wiki.Headers[1]!.Split('.');
        Assert.Equal(9, parts.Length);
        Assert.Equal(["v2", WikiRequestSigner.AppName, Base64Url("Player One"), Base64Url("203.0.113.7"), "-", PublicKey(key)],
            parts[..6]);
        string message = string.Join('\n', "EQL-APP-2", parts[1], parts[2], parts[3], parts[4], parts[6], parts[7], "GET",
            LookupUrl, Convert.ToHexStringLower(SHA256.HashData([])));
        Assert.True(key.VerifyData(Encoding.UTF8.GetBytes(message), Convert.FromBase64String(parts[8]),
            HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public async Task IpChangedRetriesOnceWithFreshContextAndNonce()
    {
        var wiki = new FakeWiki { FirstStatus = "ip-changed" };
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var http = new HttpClient(new WikiRequestSigner(ExportCopy(key), () => "Player", wiki));

        using var response = await http.GetAsync(LookupUrl);

        Assert.Equal(4, wiki.Headers.Count);
        Assert.StartsWith("context.", wiki.Headers[2]);
        Assert.NotEqual(wiki.Headers[1]!.Split('.')[7], wiki.Headers[3]!.Split('.')[7]);
    }

    [Fact]
    public async Task MissingNameAndBlockedAppAreRefusedWithoutRetryableErrors()
    {
        string name = "";
        var wiki = new FakeWiki();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signer = new WikiRequestSigner(ExportCopy(key), () => name, wiki);
        using var http = new HttpClient(signer);

        await Assert.ThrowsAsync<WikiAccessException>(() => http.GetAsync(LookupUrl));
        Assert.Empty(wiki.Headers);

        name = "Player";
        wiki.Block = true;
        using (await http.GetAsync(LookupUrl))
        {
        }
        Assert.Contains("blocked", signer.AccessProblem);
        int sent = wiki.Headers.Count;
        await Assert.ThrowsAsync<WikiAccessException>(() => http.GetAsync(LookupUrl));
        Assert.Equal(sent, wiki.Headers.Count);
    }

    [Fact]
    public void KeyIsPersistedProtectedAndReloaded()
    {
        string path = Path.Combine(Path.GetTempPath(), "eqlog-key-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            static byte[] Flip(byte[] data)
            {
                return data.Select(b => (byte)~b).ToArray();
            }
            using var first = WikiRequestSigner.LoadOrCreateKey(path, Flip, Flip);
            using var second = WikiRequestSigner.LoadOrCreateKey(path, Flip, Flip);
            Assert.Equal(first.ExportSubjectPublicKeyInfo(), second.ExportSubjectPublicKeyInfo());
            Assert.NotEqual(first.ExportPkcs8PrivateKey(), File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static ECDsa ExportCopy(ECDsa key)
    {
        var copy = ECDsa.Create();
        copy.ImportPkcs8PrivateKey(key.ExportPkcs8PrivateKey(), out _);
        return copy;
    }

    private static string PublicKey(ECDsa key)
    {
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    private static string Base64Url(string text)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private sealed class FakeWiki : HttpMessageHandler
    {
        public List<string?> Headers { get; } = [];
        public string? FirstStatus
        {
            get; set;
        }
        public bool Block
        {
            get; set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? header = request.Headers.TryGetValues("X-EQL-Device", out var values) ? values.Single() : null;
            Headers.Add(header);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            if (header?.StartsWith("context.", StringComparison.Ordinal) == true)
            {
                response.Headers.Add("X-EQL-Device-IP", "203.0.113.7");
            }
            else if (Block && header is not null)
            {
                response.StatusCode = HttpStatusCode.Forbidden;
                response.Content = new StringContent("{\"error\":{\"code\":\"eql-app-blocked\"}}");
            }
            else if (header is not null)
            {
                response.Headers.Add("X-EQL-Device-Status", FirstStatus ?? "accepted");
                FirstStatus = null;
            }
            return Task.FromResult(response);
        }
    }
}
