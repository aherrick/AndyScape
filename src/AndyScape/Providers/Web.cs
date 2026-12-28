using System.Net;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace AndyScape.Providers;

/// <summary>A source couldn't answer, and why, in words for the user. It is left alone for a while, for at least as long as it asked.</summary>
public sealed class SourceException(string message, TimeSpan? retryAfter = null, Exception? inner = null) : Exception(message, inner)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>The app's one HTTP client, reading JSON, feeds and pages with it, and JSON that may have parts missing.</summary>
public static class Web
{
    /// <summary>
    /// How AndyScape introduces itself to the photo sources. Wikimedia asks for a contact here, a web page or an email:
    /// with one it allows 200 requests a minute instead of 10. Add one before sharing the app widely.
    /// </summary>
    public const string UserAgent = "DesktopPhotoRotation/1.0 (Windows desktop app)";

    public static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, MaxAutomaticRedirections = 5 })
        {
            Timeout = TimeSpan.FromSeconds(20),

            // For lists. Photos are read bit by bit, with a limit of their own.
            MaxResponseContentBufferSize = 32 * 1024 * 1024,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    public static Task<JsonElement> GetJsonAsync(this HttpClient client, string url, CancellationToken cancellationToken) =>
        client.GetAsync(url, async stream =>
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return document.RootElement.Clone();
        }, cancellationToken);

    public static Task<XDocument> GetXmlAsync(this HttpClient client, string url, CancellationToken cancellationToken) =>
        client.GetAsync(url, async stream =>
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Ignore });
            return await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
        }, cancellationToken);

    public static Task<string> GetTextAsync(this HttpClient client, string url, CancellationToken cancellationToken) =>
        client.GetAsync(url, async stream =>
        {
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(cancellationToken);
        }, cancellationToken);

    private static async Task<T> GetAsync<T>(this HttpClient client, string url, Func<Stream, Task<T>> read, CancellationToken cancellationToken)
    {
        var host = new Uri(url).Host;
        try
        {
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new SourceException((int)response.StatusCode switch
                {
                    401 or 403 => $"{host} doesn’t let AndyScape in",
                    404 or 410 => $"{host} has nothing at this address",
                    429 or 503 => $"{host} is busy",
                    var status => $"{host} answered with error {status}",
                }, RetryAfter(response));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await read(stream);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or XmlException or IOException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new SourceException(e switch
            {
                OperationCanceledException => $"{host} took too long",
                XmlException => $"{host} has no feed at this address",
                JsonException => $"{host} sent something unexpected",
                _ => $"Couldn’t reach {host}",
            }, inner: e);
        }
    }

    public static TimeSpan? RetryAfter(HttpResponseMessage response) =>
        response.Headers.RetryAfter is not { } retry ? null : retry.Delta ?? retry.Date - DateTimeOffset.UtcNow;

    public static JsonElement? Get(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    public static JsonElement? Get(this JsonElement? element, string name) => element?.Get(name);

    public static string? Text(this JsonElement element) => ((JsonElement?)element).Text();

    public static string? Text(this JsonElement? element) =>
        element is { ValueKind: JsonValueKind.String } value && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    public static string? Text(this JsonElement element, string name) => element.Get(name).Text();

    public static double Number(this JsonElement? element) => element is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : 0;

    public static double Number(this JsonElement element, string name) => element.Get(name).Number();

    public static IEnumerable<JsonElement> Items(this JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : [];

    public static IEnumerable<JsonElement> Items(this JsonElement element, string name) => element.Get(name).Items();
}
