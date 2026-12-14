using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Ternary.Gears.Automation;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Connectors.Testing;

/// <summary>
/// A Vault in memory, for a connector's tests: secrets by name, and credentials written as the
/// Vault keeps them (<see cref="CredentialJson"/>).
/// </summary>
public sealed class MemorySecrets : IGearsSecrets
{
    private readonly ConcurrentDictionary<string, string?> _secrets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sets a secret's value (null for a secret with none).</summary>
    public MemorySecrets Set(string name, string? value)
    {
        _secrets[name] = value;
        return this;
    }

    /// <summary>Sets a credential, as the Studio would save it.</summary>
    public MemorySecrets SetCredential<TCredentials>(string name, TCredentials credentials) where TCredentials : class
        => Set(name, CredentialJson.Write(credentials));

    /// <inheritdoc/>
    public string? Reveal(string name)
        => _secrets.TryGetValue(name, out var value) ? value : throw new GearsException(GearsError.NotFound, $"The vault has no secret named {name}.");
}

/// <summary>A request a <see cref="FakeHttpHandler"/> was sent: copied, so it can be checked after it's disposed.</summary>
/// <param name="Method">Its method.</param>
/// <param name="Uri">Its address.</param>
/// <param name="Headers">Its headers (the content's too), each name's values joined with commas.</param>
/// <param name="Body">Its content as text; null when it had none.</param>
public sealed record RecordedRequest(HttpMethod Method, Uri? Uri, IReadOnlyDictionary<string, string> Headers, string? Body);

/// <summary>
/// An HTTP handler for a connector's tests: it answers from a queue of responses (or a
/// function), and records every request it's sent.
/// </summary>
public sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<HttpRequestMessage, HttpResponseMessage>> _answers = new();
    private readonly ConcurrentQueue<RecordedRequest> _requests = new();

    /// <summary>What answers when the queue is empty: 200 with no content unless it's set.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage> Otherwise { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

    /// <summary>The requests sent so far, in order.</summary>
    public IReadOnlyList<RecordedRequest> Requests => [.. _requests];

    /// <summary>Queues an answer.</summary>
    public FakeHttpHandler Answer(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    /// <summary>Queues an answer with a status and, optionally, JSON content and a <c>Retry-After</c>.</summary>
    public FakeHttpHandler Answer(HttpStatusCode status, string? json = null, TimeSpan? retryAfter = null)
        => Answer(_ =>
        {
            var response = new HttpResponseMessage(status);
            if (json != null)
                response.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            if (retryAfter is { } delay)
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(delay);
            return response;
        });

    /// <summary>Queues a failure to connect.</summary>
    public FakeHttpHandler Fail(string message = "Connection refused.")
        => Answer(_ => throw new HttpRequestException(message));

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        _requests.Enqueue(new RecordedRequest(request.Method, request.RequestUri, headers, body));
        var answer = _answers.TryDequeue(out var queued) ? queued : Otherwise;
        var response = answer(request);
        response.RequestMessage ??= request;
        return response;
    }
}

/// <summary>Services for a connector's tests, as Gears gives them to nodes, capabilities and options.</summary>
public static class ConnectorTestKit
{
    /// <summary>
    /// Services with the Vault (<see cref="IGearsSecrets"/>), credentials read from it
    /// (<see cref="IConnectorCredentials"/>), logging, and whatever <paramref name="configure"/> adds.
    /// </summary>
    public static ServiceProvider Services(MemorySecrets secrets, Action<IServiceCollection>? configure = null, ILoggerFactory? loggers = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGearsSecrets>(secrets);
        services.AddSingleton<IConnectorCredentials>(new VaultCredentials(secrets));
        services.AddSingleton(loggers ?? NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Runs a node of type <typeparamref name="TNode"/> over one item, as a pipeline would: the
    /// node is made with <paramref name="services"/> (its constructor takes them), given
    /// <paramref name="settings"/>, and run on a copy of <paramref name="input"/>.
    /// </summary>
    /// <typeparam name="TNode">The node type: one item at a time (<see cref="Node{TSettings}"/>).</typeparam>
    /// <param name="services">Its services: <see cref="Services"/>' with the Vault and credentials, and the run's own.</param>
    /// <param name="settings">Its settings, of its settings class; null for their defaults.</param>
    /// <param name="input">The item's state; null for an empty one.</param>
    /// <param name="token">A token to cancel the run.</param>
    /// <returns>Its result, the item's state after it, and the items it emitted.</returns>
    /// <remarks>An exception the node throws comes out of here, where a pipeline would make it the item's failure.</remarks>
    public static async Task<NodeRun> RunNodeAsync<TNode>(IServiceProvider services, object? settings = null, WorkState? input = null, CancellationToken token = default)
        where TNode : INode
    {
        await using var scope = services.CreateAsyncScope();
        var item = new WorkItem { RunId = Guid.NewGuid(), Pipeline = "test", NodeId = typeof(TNode).Name };
        var state = input?.Clone() ?? new WorkState();
        var log = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger(typeof(TNode)) ?? NullLogger.Instance;
        var context = new NodeContext(item, state, new InMemoryWorkStore(), scope.ServiceProvider, log, token);
        var node = ActivatorUtilities.CreateInstance<TNode>(scope.ServiceProvider);
        if (node is INodeWithSettings withSettings)
            withSettings.Use(settings ?? Activator.CreateInstance(SettingsOf(typeof(TNode)))!);
        var result = await node.RunAsync(context);
        return new NodeRun(result, state, [.. context.Emitted.Select(e => (e.State, e.Output, e.Source))], context.HandedOffTo ?? context.Source);
    }

    private static Type SettingsOf(Type node)
    {
        for (var type = node; type is not null; type = type.BaseType)
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(NodeBase<>))
                return type.GetGenericArguments()[0];
        return typeof(NoSettings);
    }
}
