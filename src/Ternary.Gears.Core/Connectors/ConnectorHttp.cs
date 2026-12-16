using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ternary.Gears.Connectors;

/// <summary>How a connector's HTTP client behaves.</summary>
public sealed record ConnectorHttpOptions
{
    /// <summary>The service's base address; requests may then be relative.</summary>
    public Uri? BaseAddress { get; init; }

    /// <summary>How many times a request is tried in all (1 for no retries).</summary>
    public int MaxAttempts { get; init; } = 4;

    /// <summary>The first wait between tries when the service doesn't say (<c>Retry-After</c>); it doubles each time.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>The longest wait between tries, even when the service asks for more.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>At most this many requests a second, spread out evenly; null for no limit.</summary>
    public double? RequestsPerSecond { get; init; }

    /// <summary>How long one try may take.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(100);
}

/// <summary>
/// The HTTP layer every REST connector shares: it signs each try in (so a refreshed token is
/// used), retries what's safe to retry, keeps to a rate limit, and logs each request (never its
/// headers, body or query, which can hold secrets).
/// </summary>
/// <remarks>
/// <para>
/// A try is retried when the service says it's busy or unavailable (429, 503, with its
/// <c>Retry-After</c>), or, for requests that change nothing or can be repeated (GET, HEAD,
/// OPTIONS, PUT, DELETE), when it times out, can't connect, or answers 408, 500, 502 or 504. A
/// request's content is buffered first so it can be sent again.
/// </para>
/// <para>
/// Connectors built on a service's own SDK (S3, Microsoft Graph) use the SDK's client instead;
/// the credential, options and capability layers are the same.
/// </para>
/// </remarks>
public static class ConnectorHttp
{
    /// <summary>A client with the pipeline: logging, the rate limit, retries, then signing in, over <paramref name="inner"/>.</summary>
    /// <param name="authenticate">Signs a try in; null for none.</param>
    /// <param name="options">How it behaves; null for the defaults.</param>
    /// <param name="logger">Where requests are logged (at Debug, failures at Warning).</param>
    /// <param name="inner">What sends the requests (left open when the client is disposed); null for a new <see cref="SocketsHttpHandler"/>.</param>
    public static HttpClient Create(Func<HttpRequestMessage, CancellationToken, ValueTask>? authenticate, ConnectorHttpOptions? options = null,
        ILogger? logger = null, HttpMessageHandler? inner = null)
    {
        options ??= new();
        // A handler the caller gives stays theirs: disposing the client leaves it open.
        HttpMessageHandler handler = inner is null ? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }
            : new LeaveOpenHandler { InnerHandler = inner };
        if (authenticate != null)
            handler = new SignInHandler(authenticate) { InnerHandler = handler };
        handler = new RetryHandler(options, logger ?? NullLogger.Instance) { InnerHandler = handler };
        if (options.RequestsPerSecond is { } rate && rate > 0)
            handler = new RateHandler(rate) { InnerHandler = handler };
        return new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = options.BaseAddress,
            // Each try has its own timeout (RetryHandler); the client's covers every try and wait.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>A client whose tries are signed in with credentials, through <paramref name="authentication"/>.</summary>
    public static HttpClient Create<TCredentials>(ICredentialAuthentication<TCredentials> authentication, TCredentials credentials,
        ConnectorHttpOptions? options = null, ILogger? logger = null, HttpMessageHandler? inner = null) where TCredentials : class
        => Create((request, token) => authentication.ApplyAsync(request, credentials, token), options, logger, inner);

    /// <summary>What a request is logged as: its method, and its address without the query.</summary>
    public static string Describe(HttpRequestMessage request)
    {
        var uri = request.RequestUri;
        var address = uri is null ? "" : uri.IsAbsoluteUri ? uri.GetLeftPart(UriPartial.Path) : uri.OriginalString.Split('?')[0];
        return $"{request.Method} {address}";
    }

    private sealed class SignInHandler(Func<HttpRequestMessage, CancellationToken, ValueTask> authenticate) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await authenticate(request, cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class RateHandler(double perSecond) : DelegatingHandler
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly TimeSpan _interval = TimeSpan.FromSeconds(1 / perSecond);
        private long _next = Stopwatch.GetTimestamp();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), _next);
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, cancellationToken);
                _next = Stopwatch.GetTimestamp() + (long)(_interval.TotalSeconds * Stopwatch.Frequency);
            }
            finally
            {
                _gate.Release();
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class RetryHandler(ConnectorHttpOptions options, ILogger logger) : DelegatingHandler
    {
        private static readonly HashSet<HttpMethod> Repeatable = [HttpMethod.Get, HttpMethod.Head, HttpMethod.Options, HttpMethod.Put, HttpMethod.Delete];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var attempts = Math.Max(1, options.MaxAttempts);
            if (attempts > 1 && request.Content != null)
                await request.Content.LoadIntoBufferAsync(cancellationToken);
            var repeatable = Repeatable.Contains(request.Method);
            var described = Describe(request);
            // Retries are copied from the request as it was before it was signed in (signing in
            // changes it: a header, a query value), so each try is signed in once.
            var template = attempts > 1 ? await CloneAsync(request, cancellationToken) : request;
            var current = request;
            for (var attempt = 1; ; attempt++)
            {
                var sw = Stopwatch.StartNew();
                HttpResponseMessage? response = null;
                Exception? failure = null;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(options.Timeout);
                    try
                    {
                        response = await base.SendAsync(current, timeout.Token);
                    }
                    catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
                    {
                        failure = e;
                    }
                }
                var last = attempt >= attempts;
                if (response != null)
                {
                    logger.LogDebug("{Request} answered {Status} in {ElapsedMs} ms (try {Attempt}).", described, (int)response.StatusCode, sw.ElapsedMilliseconds, attempt);
                    var retry = Retryable(response.StatusCode, repeatable);
                    if (!retry || last)
                    {
                        if (retry)
                            logger.LogWarning("{Request} still answered {Status} after {Attempts} tries.", described, (int)response.StatusCode, attempt);
                        return response;
                    }
                    var delay = DelayFor(response, attempt);
                    response.Dispose();
                    await Task.Delay(delay, cancellationToken);
                }
                else
                {
                    if (!repeatable || last)
                    {
                        logger.LogWarning(failure, "{Request} failed after {Attempts} tries: {Message}", described, attempt, failure!.Message);
                        if (failure is OperationCanceledException)
                            throw new TimeoutException($"{described} took longer than {options.Timeout.TotalSeconds:0} seconds.", failure);
                        throw failure;
                    }
                    logger.LogDebug("{Request} failed (try {Attempt}): {Message}", described, attempt, failure!.Message);
                    await Task.Delay(Backoff(attempt), cancellationToken);
                }
                if (!ReferenceEquals(current, request))
                    current.Dispose();
                current = await CloneAsync(template, cancellationToken);
            }
        }

        /// <summary>Busy or unavailable can always be tried again; other server errors only for requests that can be repeated.</summary>
        private static bool Retryable(HttpStatusCode status, bool repeatable) => status switch
        {
            HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable => true,
            HttpStatusCode.RequestTimeout or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout => repeatable,
            _ => false
        };

        private TimeSpan DelayFor(HttpResponseMessage response, int attempt)
        {
            var asked = response.Headers.RetryAfter switch
            {
                { Delta: { } delta } => delta,
                { Date: { } date } => date - DateTimeOffset.UtcNow,
                _ => (TimeSpan?)null
            };
            if (asked is { } wait)
                return wait < TimeSpan.Zero ? TimeSpan.Zero : wait > options.MaxRetryDelay ? options.MaxRetryDelay : wait;
            return Backoff(attempt);
        }

        private TimeSpan Backoff(int attempt)
        {
            var wait = options.RetryDelay * Math.Pow(2, attempt - 1) * (0.8 + Random.Shared.NextDouble() * 0.4);
            return wait > options.MaxRetryDelay ? options.MaxRetryDelay : wait;
        }

        /// <summary>A new message like the first (it can only be sent once), with its buffered content.</summary>
        private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage request, CancellationToken token)
        {
            var clone = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version, VersionPolicy = request.VersionPolicy };
            foreach (var (name, values) in request.Headers)
                clone.Headers.TryAddWithoutValidation(name, values);
            foreach (var option in request.Options)
                clone.Options.TryAdd(option.Key, option.Value);
            if (request.Content != null)
            {
                var bytes = await request.Content.ReadAsByteArrayAsync(token);
                clone.Content = new ByteArrayContent(bytes);
                foreach (var (name, values) in request.Content.Headers)
                    clone.Content.Headers.TryAddWithoutValidation(name, values);
            }
            return clone;
        }
    }
}

/// <summary>Passes requests to a handler it doesn't own: disposing it leaves that one open.</summary>
internal sealed class LeaveOpenHandler : DelegatingHandler
{
    protected override void Dispose(bool disposing)
    {
        // DelegatingHandler's own disposal would dispose the inner handler.
    }
}
