using System.Net;
using EqLog.Application.Wiki;

namespace EqLog.Infrastructure.Wiki;

/// <summary>
/// Shares one scheduled HTTP request among callers asking for the same GET URL while it is queued or in flight.
/// Joining promotes the shared request's priority; it is canceled only when every caller has given up, and
/// shutdown abandonment is forwarded to every joined caller. Completed responses are not cached here.
/// </summary>
internal sealed class SharedWikiRequests(WikiRequestScheduler scheduler)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Shared> _shared = new(StringComparer.Ordinal);

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, WikiRequestContext context,
        CancellationToken token)
    {
        if (request.Method != HttpMethod.Get || request.Content is not null || request.RequestUri is null)
        {
            return await scheduler.SendAsync(request, context, token).ConfigureAwait(false);
        }
        string key = request.RequestUri.AbsoluteUri;
        Shared shared;
        lock (_gate)
        {
            if (!_shared.TryGetValue(key, out shared!) || shared.Cancellation.IsCancellationRequested)
            {
                shared = new(context);
                _shared[key] = shared;
                shared.Task = RunAsync(key, shared, request);
            }
            else
            {
                shared.Join(context);
            }
            shared.Waiters++;
        }
        try
        {
            var buffered = await shared.Task.WaitAsync(token).ConfigureAwait(false);
            return buffered.ToResponse(request);
        }
        finally
        {
            lock (_gate)
            {
                shared.Waiters--;
                if (shared.Waiters == 0 && !shared.Task.IsCompleted)
                {
                    shared.Cancellation.Cancel();
                }
            }
        }
    }

    private async Task<BufferedResponse> RunAsync(string key, Shared shared, HttpRequestMessage original)
    {
        // Yield so the dictionary entry is published before the scheduler can complete synchronously.
        await Task.Yield();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, original.RequestUri);
            foreach (var header in original.Headers)
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            using var response = await scheduler.SendAsync(request, shared.Context, shared.Cancellation.Token)
                .ConfigureAwait(false);
            byte[] body = await response.Content.ReadAsByteArrayAsync(shared.Cancellation.Token).ConfigureAwait(false);
            return new(response, body);
        }
        finally
        {
            lock (_gate)
            {
                if (_shared.GetValueOrDefault(key) == shared)
                {
                    _shared.Remove(key);
                }
            }
        }
    }

    private sealed class Shared
    {
        private readonly List<WikiRequestContext> _callers = [];

        public Shared(WikiRequestContext first)
        {
            // The first caller's context drives scheduling, so later promotions of that operation still apply.
            Context = first;
            _callers.Add(first);
            Context.Abandoned.ContinueWith(_ =>
            {
                WikiRequestContext[] callers;
                lock (_callers)
                {
                    callers = [.. _callers];
                }
                foreach (var caller in callers)
                {
                    caller.Abandon();
                }
            }, TaskScheduler.Default);
        }

        public WikiRequestContext Context { get; }
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<BufferedResponse> Task { get; set; } = null!;
        public int Waiters
        {
            get; set;
        }

        public void Join(WikiRequestContext caller)
        {
            Context.Promote(caller.Priority);
            lock (_callers)
            {
                _callers.Add(caller);
            }
            if (Context.IsAbandoned)
            {
                caller.Abandon();
            }
        }
    }

    private sealed class BufferedResponse(HttpResponseMessage response, byte[] body)
    {
        private readonly HttpStatusCode _status = response.StatusCode;
        private readonly string? _reason = response.ReasonPhrase;
        private readonly KeyValuePair<string, IEnumerable<string>>[] _headers = [.. response.Headers];
        private readonly KeyValuePair<string, IEnumerable<string>>[] _contentHeaders = [.. response.Content.Headers];

        public HttpResponseMessage ToResponse(HttpRequestMessage request)
        {
            var copy = new HttpResponseMessage(_status)
            {
                ReasonPhrase = _reason,
                RequestMessage = request,
                Content = new ByteArrayContent(body),
            };
            foreach (var header in _headers)
            {
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            foreach (var header in _contentHeaders)
            {
                if (!string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    copy.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
            return copy;
        }
    }
}
