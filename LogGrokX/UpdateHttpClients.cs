using System;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace LogGrokX;

public sealed class UpdateHttpClients : IDisposable
{
    private readonly HttpMessageHandler _handler;

    public UpdateHttpClients() : this(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = true,
        DefaultProxyCredentials = CredentialCache.DefaultCredentials,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    { }

    internal UpdateHttpClients(HttpMessageHandler handler)
    {
        _handler = handler;
        Metadata = Create(TimeSpan.FromSeconds(10));
        Assets = Create(Timeout.InfiniteTimeSpan);
        // Only buffered responses (SHA256SUMS.txt) use this limit. The installer streams with ResponseHeadersRead.
        Assets.MaxResponseContentBufferSize = 128 * 1024;
    }

    internal HttpClient Metadata { get; }
    internal HttpClient Assets { get; }

    private HttpClient Create(TimeSpan timeout)
    {
        var client = new HttpClient(_handler, disposeHandler: false) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LogGrokX");
        return client;
    }

    public void Dispose()
    {
        Assets.Dispose();
        Metadata.Dispose();
        _handler.Dispose();
    }
}
