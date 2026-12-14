using System.Net;
using Polly;
using Polly.Retry;
using EqLog.Core;
using EqLog.Application.Wiki;

namespace EqLog.Infrastructure.Wiki;

/// <summary>Bounded HTTP concurrency with shared start pacing, server cooldowns and priority scheduling.</summary>
internal sealed class WikiRequestScheduler : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly PriorityQueue<Request, (int Priority, long Sequence)> _pending = new();
    private readonly SemaphoreSlim _ready = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly HttpClient _http;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _maximumWait;
    private readonly Task _worker;
    private readonly SemaphoreSlim _slots;
    private readonly HashSet<Task> _inFlight = [];
    private DateTime _nextRequestUtc = DateTime.MinValue;
    private readonly ResiliencePipeline<HttpResponseMessage> _retry;
    private long _sequence;
    private int _servedSinceFairness;
    private bool _disposed;
    private readonly Dictionary<long, Activity> _activities = [];
    private readonly Queue<WikiActivityEvent> _recent = [];
    private long _activitySequence;

    public WikiActivitySnapshot Snapshot()
    {
        lock (_gate)
        {
            return new(_activities.Values.OrderBy(a => a.State == "Sending" ? 0 : 1)
                .ThenBy(a => a.Context.Priority).ThenBy(a => a.Id)
                .Select(a => new WikiRequestActivity(a.Id, a.Context.Name, a.Url, a.Context.Priority,
                    a.State, a.Attempt, a.StartedUtc)).ToArray(), _recent.Reverse().ToArray(), []);
        }
    }

    public void RecordFailure(string name, Exception error)
    {
        RecordEvent(name, error.Message, true);
    }

    public void RecordCompletion(string name, bool cacheHit)
    {
        RecordEvent(name, cacheHit ? "Cache hit - no HTTP request needed" : "Lookup completed", false);
    }

    private void RecordEvent(string name, string message, bool error)
    {
        lock (_gate)
        {
            _recent.Enqueue(new(DateTime.UtcNow, name, message, error));
            while (_recent.Count > 30)
            {
                _recent.Dequeue();
            }
        }
    }

    internal int PendingCount
    {
        get
        {
            lock (_gate)
            {
                return _pending.Count;
            }
        }
    }

    public WikiRequestScheduler(HttpClient http, TimeSpan interval, TimeSpan maximumWait,
        TimeSpan? retryDelay = null, int maximumConcurrency = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maximumWait, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumConcurrency, 1);
        _slots = new(maximumConcurrency, maximumConcurrency);
        _http = http;
        _interval = interval;
        _maximumWait = maximumWait;
        _retry = new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = 3,
                Delay = retryDelay ?? TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                MaxDelay = TimeSpan.FromSeconds(30),
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<OperationCanceledException>(error => error.InnerException is TimeoutException)
                    .HandleResult(response => response.StatusCode == HttpStatusCode.RequestTimeout ||
                        response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500),
                DelayGenerator = args =>
                {
                    var retryAfter = args.Outcome.Result?.Headers.RetryAfter;
                    TimeSpan? delay = retryAfter?.Delta;
                    if (retryAfter?.Date is { } date)
                    {
                        delay = date - DateTimeOffset.UtcNow;
                    }
                    return new ValueTask<TimeSpan?>(delay is { } value && value < TimeSpan.Zero
                        ? TimeSpan.Zero : delay);
                },
                OnRetry = args =>
                {
                    args.Outcome.Result?.Dispose();
                    return default;
                },
            })
            .Build();
        _worker = Task.Run(RunAsync);
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, WikiRequestContext context,
        CancellationToken token)
    {
        var activity = new Activity(Interlocked.Increment(ref _activitySequence), context,
            message.RequestUri?.ToString() ?? "");
        lock (_gate)
        {
            if (_disposed)
            {
                // Shutting down: never complete, so cancellation does not unwind through every caller layer.
                context.Abandon();
            }
            else
            {
                _activities.Add(activity.Id, activity);
            }
        }
        if (context.IsAbandoned)
        {
            return await new TaskCompletionSource<HttpResponseMessage>().Task.ConfigureAwait(false);
        }
        try
        {
            // Backoff happens outside the HTTP lane; every retry reenters the priority queue.
            // Shutdown is not linked here: the lane abandons queued and in-flight work instead of canceling it.
            var response = await _retry.ExecuteAsync(ct => new ValueTask<HttpResponseMessage>(
                SendAttemptAsync(message, context, activity, ct)), token).ConfigureAwait(false);
            RecordEvent(context.Name, $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} " +
                $"(attempt {activity.Attempt}/4)", !response.IsSuccessStatusCode);
            return response;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            RecordEvent(context.Name, "Canceled", false);
            throw;
        }
        catch (Exception ex)
        {
            RecordFailure(context.Name, ex);
            throw;
        }
        finally
        {
            lock (_gate)
            {
                _activities.Remove(activity.Id);
            }
        }
    }

    private async Task<HttpResponseMessage> SendAttemptAsync(HttpRequestMessage message, WikiRequestContext context,
        Activity activity, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = new Request(message, context, activity, token, Interlocked.Increment(ref _sequence));
        lock (_gate)
        {
            if (_disposed)
            {
                // Shutting down: never complete, so cancellation does not unwind through every caller layer.
                context.Abandon();
            }
            else
            {
                activity.State = "Queued / pacing";
                activity.Attempt++;
                _pending.Enqueue(request, ((int)context.Priority, request.Sequence));
                _ready.Release();
            }
        }
        using var registration = token.Register(() =>
        {
            if (!context.IsAbandoned)
            {
                request.Completion.TrySetCanceled(token);
            }
        });
        return await request.Completion.Task.ConfigureAwait(false);
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                await ((Task)_ready.WaitAsync(_stop.Token)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _stop.Token.ThrowIfCancellationRequested();
                await _slots.WaitAsync(_stop.Token).ConfigureAwait(false);
                bool dispatched = false;
                try
                {
                    while (!dispatched)
                    {
                        _stop.Token.ThrowIfCancellationRequested();
                        TimeSpan delay;
                        lock (_gate)
                        {
                            DateTime now = DateTime.UtcNow;
                            delay = _nextRequestUtc - now;
                            if (delay <= TimeSpan.Zero)
                            {
                                // Reevaluate promotions and fairness only when a send can actually start.
                                var queued = _pending.UnorderedItems.Select(i => i.Element).ToArray();
                                _pending.Clear();
                                Request? fair = _servedSinceFairness >= 8
                                    ? queued.Where(r => !r.Token.IsCancellationRequested &&
                                        r.Context.Priority > WikiPriority.RealTime && now - r.Enqueued >= _maximumWait)
                                        .MinBy(r => r.Sequence)
                                    : null;
                                foreach (var item in queued)
                                {
                                    int priority = item == fair ? -1 : (int)item.Context.Priority;
                                    _pending.Enqueue(item, (priority, item.Sequence));
                                }
                                var request = _pending.Dequeue();
                                if (request.Token.IsCancellationRequested)
                                {
                                    request.Completion.TrySetCanceled(request.Token);
                                    break;
                                }
                                request.Activity.State = "Sending";
                                _servedSinceFairness = request == fair ? 0 : Math.Min(8, _servedSinceFairness + 1);
                                _nextRequestUtc = now + _interval;
                                _inFlight.RemoveWhere(task => task.IsCompleted);
                                _inFlight.Add(SendRequestAsync(request));
                                dispatched = true;
                            }
                        }
                        if (!dispatched)
                        {
                            await Task.Delay(delay < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : delay,
                                _stop.Token).ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    if (!dispatched)
                    {
                        _slots.Release();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_gate)
            {
                while (_pending.TryDequeue(out var pending, out _))
                {
                    pending.Context.Abandon();
                }
            }
        }
    }

    private async Task SendRequestAsync(Request request)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, request.Token);
        try
        {
            using var outgoing = new HttpRequestMessage(request.Message.Method, request.Message.RequestUri);
            foreach (var header in request.Message.Headers)
            {
                outgoing.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            var response = await _http.SendAsync(outgoing, HttpCompletionOption.ResponseContentRead,
                linked.Token).ConfigureAwait(false);
            ApplyServerCooldown(response, request.Activity.Attempt);
            bool retry = response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
                (int)response.StatusCode >= 500;
            if (retry && request.Activity.Attempt < 4)
            {
                lock (_gate)
                {
                    request.Activity.State = $"Retry backoff: HTTP {(int)response.StatusCode}";
                }
                RecordEvent(request.Context.Name, $"HTTP {(int)response.StatusCode}; retrying " +
                    $"(attempt {request.Activity.Attempt}/4)", true);
            }
            if (!request.Completion.TrySetResult(response))
            {
                response.Dispose();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            request.Context.Abandon();
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            request.Completion.TrySetCanceled(linked.Token);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                request.Activity.State = "Retry backoff / failed";
            }
            RecordFailure(request.Context.Name, ex);
            request.Completion.TrySetException(ex);
        }
        finally
        {
            _slots.Release();
        }
    }

    private void ApplyServerCooldown(HttpResponseMessage response, int attempt)
    {
        DateTime now = DateTime.UtcNow;
        var retryAfter = response.Headers.RetryAfter;
        TimeSpan? delay = retryAfter?.Date is { } date
            ? date.UtcDateTime - now : retryAfter?.Delta;
        if (response.StatusCode == HttpStatusCode.TooManyRequests && delay is null)
        {
            delay = TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
        }
        if (delay is not { } cooldown || cooldown <= TimeSpan.Zero)
        {
            return;
        }
        lock (_gate)
        {
            DateTime resume = now + cooldown;
            if (resume > _nextRequestUtc)
            {
                _nextRequestUtc = resume;
            }
        }
        RecordEvent("Wiki scheduler", $"Server cooldown until {now + cooldown:O}", false);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }
        await _stop.CancelAsync().ConfigureAwait(false);
        await _worker.ConfigureAwait(false);
        await Task.WhenAll(_inFlight).ConfigureAwait(false);
        _slots.Dispose();
        _ready.Dispose();
        _stop.Dispose();
    }

    private sealed class Activity(long id, WikiRequestContext context, string url)
    {
        public long Id { get; } = id;
        public WikiRequestContext Context { get; } = context;
        public string Url { get; } = url;
        public DateTime StartedUtc { get; } = DateTime.UtcNow;
        public string State { get; set; } = "Queued";
        public int Attempt
        {
            get; set;
        }
    }

    private sealed class Request(HttpRequestMessage message, WikiRequestContext context, Activity activity, CancellationToken token, long sequence)
    {
        public Activity Activity { get; } = activity;
        public HttpRequestMessage Message { get; } = message;
        public WikiRequestContext Context { get; } = context;
        public CancellationToken Token { get; } = token;
        public long Sequence { get; } = sequence;
        public DateTime Enqueued { get; } = DateTime.UtcNow;
        public TaskCompletionSource<HttpResponseMessage> Completion
        {
            get;
        } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
