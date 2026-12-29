using System.Net.Http.Headers;

namespace MangaToolkit;

/// <summary>Creates the HttpClients the app uses, all sending the same User-Agent.</summary>
internal static class HttpFactory
{
    public static HttpClient Create(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MangaToolkit", AppVersion.Current));
        return client;
    }
}
