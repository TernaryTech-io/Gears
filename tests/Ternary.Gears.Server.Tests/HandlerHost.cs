using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A fake service (an <see cref="HttpMessageHandler"/>, such as a connector's fake Drive or Graph)
/// on a port of its own: requests are passed to it as they come, so an installed connector in the
/// server and the Worker reaches it over HTTP.
/// </summary>
public sealed class HandlerHost<THandler> : IAsyncDisposable where THandler : HttpMessageHandler
{
    private readonly WebApplication _app;
    private readonly HttpMessageInvoker _invoker;

    /// <summary>The fake.</summary>
    public THandler Handler { get; }

    /// <summary>The host's address, once started, without a slash at the end.</summary>
    public string Address { get; private set; } = "";

    /// <summary>A host for <paramref name="handler"/>, which it disposes.</summary>
    public HandlerHost(THandler handler)
    {
        Handler = handler;
        _invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.Run(ForwardAsync);
    }

    private async Task ForwardAsync(HttpContext context)
    {
        var incoming = context.Request;
        using var body = new MemoryStream();
        await incoming.Body.CopyToAsync(body, context.RequestAborted);
        using var request = new HttpRequestMessage(new HttpMethod(incoming.Method), new Uri($"{Address}{incoming.Path}{incoming.QueryString}"));
        // Any request may have a body (Box's preflight check is an OPTIONS with one).
        if (body.Length > 0 || incoming.Method is "POST" or "PUT" or "PATCH")
            request.Content = new ByteArrayContent(body.ToArray());
        foreach (var (name, values) in incoming.Headers)
            if (!request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values) && request.Content != null)
                request.Content.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
        using var response = await _invoker.SendAsync(request, context.RequestAborted);
        context.Response.StatusCode = (int)response.StatusCode;
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
            if (!name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                context.Response.Headers[name] = values.ToArray();
        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    /// <summary>Starts listening, on a free port.</summary>
    public async Task StartAsync()
    {
        await _app.StartAsync();
        Address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _invoker.Dispose();
        Handler.Dispose();
    }
}
