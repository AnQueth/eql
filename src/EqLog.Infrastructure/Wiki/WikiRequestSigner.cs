using System.Net;
using System.Security.Cryptography;
using System.Text;
using EqLog.Application.Wiki;

namespace EqLog.Infrastructure.Wiki;

/// <summary>A wiki request refused locally or by EQLWiki's access policy; retrying will not help.</summary>
public sealed class WikiAccessException(string message) : HttpRequestException(message);

/// <summary>
/// Signs EQLWiki Action API reads with EQLWiki's v2 app-request scheme: a per-installation P-256 key, a fixed app name
/// and a player-chosen name. No shared key is embedded. Other URLs, such as image uploads, pass through unsigned.
/// </summary>
public sealed class WikiRequestSigner : DelegatingHandler
{
    public const string AppName = "eqlog-overlay";
    private const string DeviceHeader = "X-EQL-Device";
    private const string StatusHeader = "X-EQL-Device-Status";
    private const string IpHeader = "X-EQL-Device-IP";
    private static readonly Uri ApiUri = new("https://eqlwiki.com/api.php");
    private static readonly string ContextUrl = ApiUri + "?action=query&meta=userinfo&format=json";
    private static readonly string EmptyBodyHash = Convert.ToHexStringLower(SHA256.HashData([]));
    private static readonly HashSet<string> RetryStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ip-changed", "stale-link", "replayed"
    };

    private readonly ECDsa _key;
    private readonly string _publicKey;
    private readonly Func<string?> _lookupName;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _contextGate = new(1, 1);
    private string? _ip;
    private TimeSpan _clockOffset;
    private volatile bool _blocked;

    public WikiRequestSigner(ECDsa key, Func<string?> lookupName, HttpMessageHandler inner, TimeProvider? time = null)
        : base(inner)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(lookupName);
        _key = key;
        _publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        _lookupName = lookupName;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised when EQLWiki reports a device status other than <c>accepted</c>.</summary>
    public event Action<string>? StatusReported;

    /// <summary>Why live lookups cannot be sent now, or null when they can.</summary>
    public string? AccessProblem
    {
        get
        {
            if (_blocked)
            {
                return "EQLWiki has blocked automated lookups from this app (eql-app-blocked). Saved and dataset results remain available.";
            }
            if (WikiLookupName.Normalize(_lookupName()) is null)
            {
                return "Live EQLWiki lookups need a lookup name. Set one in Wiki > Wiki lookups; dataset and saved results remain available.";
            }
            return null;
        }
    }

    /// <summary>Loads the DPAPI-style protected installation key, creating and saving a new one when absent or unreadable.</summary>
    public static ECDsa LoadOrCreateKey(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            if (File.Exists(path))
            {
                key.ImportPkcs8PrivateKey(unprotect(File.ReadAllBytes(path)), out _);
                return key;
            }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            // An unreadable key (for example after a Windows profile move) is replaced; it only identifies this install.
            key.Dispose();
            key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, protect(key.ExportPkcs8PrivateKey()));
        File.Move(temp, path, overwrite: true);
        return key;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!IsApiRequest(request.RequestUri))
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        if (AccessProblem is { } problem)
        {
            throw new WikiAccessException(problem);
        }
        string name = WikiLookupName.Normalize(_lookupName())!;
        byte[] body = request.Content is null ? [] :
            await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var response = await SignAndSendAsync(request, name, body, cancellationToken).ConfigureAwait(false);
        string? status = Status(response);
        if (ShouldRetry(status, response))
        {
            // One retry with a fresh context/clock and nonce, as EQLWiki documents for these statuses.
            _ip = null;
            UpdateClock(response);
            response.Dispose();
            using var retry = Clone(request, body);
            response = await SignAndSendAsync(retry, name, body, cancellationToken).ConfigureAwait(false);
            status = Status(response);
        }
        if (status is not null && !string.Equals(status, "accepted", StringComparison.OrdinalIgnoreCase))
        {
            StatusReported?.Invoke(status);
        }
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            await response.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (text.Contains("eql-app-blocked", StringComparison.Ordinal))
            {
                _blocked = true;
            }
        }
        return response;
    }

    private async Task<HttpResponseMessage> SignAndSendAsync(HttpRequestMessage request, string name, byte[] body,
        CancellationToken token)
    {
        string ip = await GetIpAsync(token).ConfigureAwait(false);
        request.Headers.Remove(DeviceHeader);
        request.Headers.TryAddWithoutValidation(DeviceHeader, Sign(request, name, ip, body));
        return await base.SendAsync(request, token).ConfigureAwait(false);
    }

    internal string Sign(HttpRequestMessage request, string name, string ip, byte[] body)
    {
        string user64 = Base64Url(Encoding.UTF8.GetBytes(name));
        string ip64 = Base64Url(Encoding.UTF8.GetBytes(ip));
        const string link = "-";
        long time = (_time.GetUtcNow() + _clockOffset).ToUnixTimeSeconds();
        string nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        string url = request.RequestUri!.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
        string bodyHash = body.Length == 0 ? EmptyBodyHash : Convert.ToHexStringLower(SHA256.HashData(body));
        string message = string.Join('\n', "EQL-APP-2", AppName, user64, ip64, link,
            time.ToString(System.Globalization.CultureInfo.InvariantCulture), nonce,
            request.Method.Method.ToUpperInvariant(), url, bodyHash);
        byte[] signature = _key.SignData(Encoding.UTF8.GetBytes(message), HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);
        return string.Join('.', "v2", AppName, user64, ip64, link, _publicKey,
            time.ToString(System.Globalization.CultureInfo.InvariantCulture), nonce, Convert.ToBase64String(signature));
    }

    private async Task<string> GetIpAsync(CancellationToken token)
    {
        string? ip = _ip;
        if (ip is not null)
        {
            return ip;
        }
        await _contextGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_ip is not null)
            {
                return _ip;
            }
            using var context = new HttpRequestMessage(HttpMethod.Get, ContextUrl);
            context.Headers.TryAddWithoutValidation(DeviceHeader, "context." + AppName + "." + _publicKey);
            using var response = await base.SendAsync(context, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (text.Contains("eql-app-blocked", StringComparison.Ordinal))
                {
                    _blocked = true;
                    throw new WikiAccessException(AccessProblem!);
                }
            }
            response.EnsureSuccessStatusCode();
            UpdateClock(response);
            if (!response.Headers.TryGetValues(IpHeader, out var values) ||
                values.FirstOrDefault() is not { Length: > 0 } address)
            {
                throw new HttpRequestException("EQLWiki did not confirm this connection's address for signed lookups.");
            }
            _ip = address;
            return address;
        }
        finally
        {
            _contextGate.Release();
        }
    }

    private void UpdateClock(HttpResponseMessage response)
    {
        if (response.Headers.Date is { } date)
        {
            _clockOffset = date - _time.GetUtcNow();
        }
    }

    private bool ShouldRetry(string? status, HttpResponseMessage response)
    {
        if (status is null)
        {
            return false;
        }
        if (RetryStatuses.Contains(status))
        {
            return true;
        }
        // An invalid signature is only worth retrying when it was caused by clock drift.
        return string.Equals(status, "invalid", StringComparison.OrdinalIgnoreCase) && response.Headers.Date is { } date &&
            (date - (_time.GetUtcNow() + _clockOffset)).Duration() > TimeSpan.FromSeconds(60);
    }

    private static string? Status(HttpResponseMessage response)
    {
        return response.Headers.TryGetValues(StatusHeader, out var values) ? values.FirstOrDefault() : null;
    }

    private static bool IsApiRequest(Uri? uri)
    {
        return uri is not null && uri.Scheme == Uri.UriSchemeHttps &&
            string.Equals(uri.Host, ApiUri.Host, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(uri.AbsolutePath, ApiUri.AbsolutePath, StringComparison.Ordinal);
    }

    private static HttpRequestMessage Clone(HttpRequestMessage request, byte[] body)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);
        foreach (var header in request.Headers)
        {
            if (!string.Equals(header.Key, DeviceHeader, StringComparison.OrdinalIgnoreCase))
            {
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }
        if (request.Content is not null)
        {
            clone.Content = new ByteArrayContent(body);
            foreach (var header in request.Content.Headers)
            {
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }
        return clone;
    }

    private static string Base64Url(byte[] data)
    {
        return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _key.Dispose();
            _contextGate.Dispose();
        }
        base.Dispose(disposing);
    }
}
