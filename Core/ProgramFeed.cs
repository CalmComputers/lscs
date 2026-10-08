using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>Where programs come from and who is asking: the server
/// Lightspeed lists and downloads programs from, and the account's API
/// key. Shell state, edited from Settings, reserved like the other
/// shell-owned documents.</summary>
public sealed class ServerSettings
{
    /// <summary>Its name in the settings store.</summary>
    public const string Key = "server";

    public const string DefaultUrl = "https://rmichie.com";

    public string Url { get; set; } = DefaultUrl;

    /// <summary>The account's key, <c>CCI-...</c>, from the Account
    /// section of any page on the site. Blank means not signed in.</summary>
    public string ApiKey { get; set; } = "";

    public static ServerSettings From(SettingsService settings) =>
        settings.Get(Key, ServerJsonContext.Default.ServerSettings);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ServerSettings))]
public sealed partial class ServerJsonContext : JsonSerializerContext
{
}

/// <summary>One published program with its latest release, as the
/// server lists it.</summary>
public sealed record FeedProgram(
    string Key, string Name, string Description, string Publisher, string Version,
    long Size, string Sha256, DateTimeOffset Uploaded, string DownloadUrl);

/// <summary>The latest published Lightspeed build.</summary>
public sealed record FeedShell(
    string Version, long Size, string Sha256, DateTimeOffset Uploaded, string DownloadUrl);

/// <summary>The server's wire shapes: snake_case, as Django Ninja
/// writes them.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(List<FeedProgram>))]
[JsonSerializable(typeof(FeedShell))]
public sealed partial class FeedJsonContext : JsonSerializerContext
{
}

/// <summary>Why the server could not answer, in the words the user
/// hears: the key is missing or refused, the host is unreachable, the
/// download did not match its checksum.</summary>
public sealed class ProgramFeedException : Exception
{
    public ProgramFeedException(string message) : base(message)
    {
    }

    public ProgramFeedException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>The server boundary: what is published, and the bytes of
/// one package. The HTTP implementation is below; tests substitute
/// their own. Every call throws <see cref="ProgramFeedException"/>
/// for anything the user should hear, and
/// <see cref="OperationCanceledException"/> when cancelled.</summary>
public interface IProgramFeed
{
    /// <summary>Every published program with its latest release.</summary>
    Task<IReadOnlyList<FeedProgram>> ProgramsAsync(CancellationToken cancellation);

    /// <summary>The latest published Lightspeed build, or null when
    /// none is.</summary>
    Task<FeedShell?> ShellAsync(CancellationToken cancellation);

    /// <summary>Fetch one file to <paramref name="destination"/>,
    /// verified against <paramref name="sha256"/> on the way down. A
    /// file that fails the check never lands.</summary>
    Task DownloadAsync(
        string url, string destination, string sha256, CancellationToken cancellation);
}

/// <summary>
/// rmichie.com's API over HTTPS: <c>/api/v1/programs</c>,
/// <c>/api/v1/shell</c>, and the downloads they link to, every request
/// carrying <c>Authorization: Bearer CCI-...</c>. Reads the server and
/// key from the shared <see cref="ServerSettings"/> document on each
/// call, so a key pasted into Settings works on the next request with
/// nothing rebuilt. Parsed with the source-generated context - no
/// reflection.
/// </summary>
public sealed class ProgramFeedClient : IProgramFeed
{
    private const string ApiPrefix = "/api/v1";

    private readonly ServerSettings _settings;
    private readonly HttpClient _client;

    /// <summary>Over the real network, or over a handler a test
    /// supplies.</summary>
    public ProgramFeedClient(ServerSettings settings, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        _client = handler is null ? new HttpClient() : new HttpClient(handler);
        // Listings answer at once; downloads are bounded per read, not
        // per request, so a slow link never trips a whole-request clock.
        _client.Timeout = Timeout.InfiniteTimeSpan;
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Lightspeed/1.0 (screen-reader shell)");
    }

    private Uri BaseUri
    {
        get
        {
            var text = _settings.Url.Trim();
            if (text.Length == 0)
                text = ServerSettings.DefaultUrl;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new ProgramFeedException($"{text} is not a server address");
            // The key goes in every request, so plain http would send
            // it in the clear. Loopback is the one exception: a server
            // under test on this machine, where there is no wire.
            if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
                throw new ProgramFeedException($"{text} is not secure; the address must start with https");
            return uri;
        }
    }

    private string Host => BaseUri.Host;

    /// <summary>Where the shell sends the key: the configured server
    /// only, so a listing pointing elsewhere never carries it away.</summary>
    private HttpRequestMessage Request(Uri uri)
    {
        var key = _settings.ApiKey.Trim();
        if (key.Length == 0)
            throw new ProgramFeedException("No API key; set it in Settings");
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (string.Equals(uri.Host, BaseUri.Host, StringComparison.OrdinalIgnoreCase))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    private Uri Endpoint(string path) => new(BaseUri, ApiPrefix + path);

    /// <summary>Send, turning the failures a user can act on into
    /// their spoken reasons. The caller owns the response.</summary>
    private async Task<HttpResponseMessage> SendAsync(
        Uri uri, CancellationToken cancellation, TimeSpan timeout)
    {
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        clock.CancelAfter(timeout);
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(
                Request(uri), HttpCompletionOption.ResponseHeadersRead, clock.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new ProgramFeedException($"{Host} did not answer in time");
        }
        catch (HttpRequestException e)
        {
            throw new ProgramFeedException($"Could not reach {Host}: {Reason(e)}", e);
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            throw new ProgramFeedException($"{Host} refused the API key");
        }
        return response;
    }

    /// <summary>The socket-level message without the parenthesised
    /// host the runtime appends - the host is already in the
    /// sentence.</summary>
    private static string Reason(HttpRequestException e)
    {
        var message = e.InnerException?.Message ?? e.Message;
        var paren = message.IndexOf(" (", StringComparison.Ordinal);
        return paren > 0 ? message[..paren] : message;
    }

    private static readonly TimeSpan ListingTimeout = TimeSpan.FromSeconds(15);

    public async Task<IReadOnlyList<FeedProgram>> ProgramsAsync(CancellationToken cancellation)
    {
        using var response = await SendAsync(Endpoint("/programs"), cancellation, ListingTimeout);
        await Expect(response, HttpStatusCode.OK);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        return await Parse(stream, FeedJsonContext.Default.ListFeedProgram, cancellation)
            ?? new List<FeedProgram>();
    }

    public async Task<FeedShell?> ShellAsync(CancellationToken cancellation)
    {
        using var response = await SendAsync(Endpoint("/shell"), cancellation, ListingTimeout);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        await Expect(response, HttpStatusCode.OK);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        return await Parse(stream, FeedJsonContext.Default.FeedShell, cancellation);
    }

    private async Task Expect(HttpResponseMessage response, HttpStatusCode expected)
    {
        if (response.StatusCode == expected)
            return;
        var body = await response.Content.ReadAsStringAsync();
        throw new ProgramFeedException(
            $"{Host} answered {(int)response.StatusCode}{(body.Length > 0 ? ": " + Trim(body) : "")}");
    }

    private static string Trim(string body)
    {
        body = body.Trim();
        return body.Length > 120 ? body[..120] + "..." : body;
    }

    private async Task<T?> Parse<T>(
        Stream stream, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
        CancellationToken cancellation)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(stream, type, cancellation);
        }
        catch (JsonException e)
        {
            throw new ProgramFeedException($"{Host} answered something that is not a listing", e);
        }
    }

    /// <summary>Each read of the body must make progress within this;
    /// a whole download may take as long as it takes.</summary>
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    public async Task DownloadAsync(
        string url, string destination, string sha256, CancellationToken cancellation)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new ProgramFeedException($"{url} is not a download address");
        using var response = await SendAsync(uri, cancellation, ReadTimeout);
        await Expect(response, HttpStatusCode.OK);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var part = destination + ".part";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var body = await response.Content.ReadAsStreamAsync(cancellation))
            await using (var file = File.Create(part))
            {
                var buffer = new byte[81920];
                while (true)
                {
                    int read;
                    using (var clock = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                    {
                        clock.CancelAfter(ReadTimeout);
                        try
                        {
                            read = await body.ReadAsync(buffer, clock.Token);
                        }
                        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                        {
                            throw new ProgramFeedException($"{Host} stopped sending");
                        }
                        catch (IOException e)
                        {
                            throw new ProgramFeedException($"Lost the connection to {Host}: {e.Message}", e);
                        }
                    }
                    if (read == 0)
                        break;
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellation);
                }
            }
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
                throw new ProgramFeedException("The download did not match its checksum");
            File.Move(part, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(part))
                File.Delete(part);
        }
    }
}
