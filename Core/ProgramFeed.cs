using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>Where programs install from besides GitHub. Shell state,
/// edited from Settings, reserved like the other shell-owned documents.
/// The name is from when it also held a server's address and an API
/// key; it is kept so the folder a user already set is still
/// read.</summary>
public sealed class ServerSettings
{
    /// <summary>Its name in the settings store.</summary>
    public const string Key = "server";

    /// <summary>A folder whose packages install by themselves
    /// (<see cref="ProgramWatch"/>), for a developer working on a
    /// program under an installed shell. Blank means none; a Debug
    /// shell watches the repository's own drop folder besides.</summary>
    public string InstallFolder { get; set; } = "";

    public static ServerSettings From(SettingsService settings) =>
        settings.Get(Key, ServerJsonContext.Default.ServerSettings);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ServerSettings))]
public sealed partial class ServerJsonContext : JsonSerializerContext
{
}

/// <summary>One published program at its latest version, as the index
/// lists it.</summary>
public sealed record FeedProgram(
    string Key, string Name, string Description, string Publisher, string Version,
    long Size, string Sha256, string DownloadUrl);

/// <summary>The index's shape on GitHub, <c>programs.json</c>: a list
/// in snake_case. Tools/Pack writes it and the client reads it, both
/// through this.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(List<FeedProgram>))]
public sealed partial class FeedJsonContext : JsonSerializerContext
{
}

/// <summary>Why programs could not be listed or downloaded, in the
/// words the user hears: the host is unreachable, the download did not
/// match its checksum.</summary>
public sealed class ProgramFeedException : Exception
{
    public ProgramFeedException(string message) : base(message)
    {
    }

    public ProgramFeedException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>The network boundary: what is published, and the bytes of
/// one package. The HTTP implementation is below; tests substitute
/// their own. Every call throws <see cref="ProgramFeedException"/>
/// for anything the user should hear, and
/// <see cref="OperationCanceledException"/> when cancelled.</summary>
public interface IProgramFeed
{
    /// <summary>Every published program at its latest version.</summary>
    Task<IReadOnlyList<FeedProgram>> ProgramsAsync(CancellationToken cancellation);

    /// <summary>Fetch one file to <paramref name="destination"/>,
    /// verified against <paramref name="sha256"/> on the way down. A
    /// file that fails the check never lands.</summary>
    Task DownloadAsync(
        string url, string destination, string sha256, CancellationToken cancellation);
}

/// <summary>
/// Programs from GitHub: the standing release tagged <c>programs</c>
/// on Lightspeed's repository, which holds every package and the index
/// that lists them (<c>build/publish.ps1</c> puts them there). The
/// index is a file in the release rather than GitHub's API because the
/// API allows an address sixty requests an hour without a token. No
/// account, no key; what makes a package trusted is its signature,
/// checked at install.
/// </summary>
public sealed class ProgramFeedClient : IProgramFeed
{
    /// <summary>Where the release's files are; a file's name follows.</summary>
    public const string ReleaseUrl = "https://github.com/CalmComputers/lscs/releases/download/programs/";

    public const string IndexUrl = ReleaseUrl + "programs.json";

    private readonly HttpClient _client;

    /// <summary>Over the real network, or over a handler a test
    /// supplies.</summary>
    public ProgramFeedClient(HttpMessageHandler? handler = null)
    {
        _client = handler is null ? new HttpClient() : new HttpClient(handler);
        // Listings answer at once; downloads are bounded per read, not
        // per request, so a slow link never trips a whole-request clock.
        _client.Timeout = Timeout.InfiniteTimeSpan;
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Lightspeed/1.0 (screen-reader shell)");
    }

    /// <summary>What failures call the other end. Downloads redirect to
    /// a storage host nobody would recognise.</summary>
    private const string Host = "GitHub";

    /// <summary>Send, turning the failures a user can act on into
    /// their spoken reasons. The caller owns the response.</summary>
    private async Task<HttpResponseMessage> SendAsync(
        Uri uri, CancellationToken cancellation, TimeSpan timeout)
    {
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        clock.CancelAfter(timeout);
        try
        {
            return await _client.SendAsync(
                new HttpRequestMessage(HttpMethod.Get, uri),
                HttpCompletionOption.ResponseHeadersRead, clock.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new ProgramFeedException($"{Host} did not answer in time");
        }
        catch (HttpRequestException e)
        {
            throw new ProgramFeedException($"Could not reach {Host}: {Reason(e)}", e);
        }
    }

    /// <summary>The socket-level message without the parenthesised
    /// host the runtime appends.</summary>
    private static string Reason(HttpRequestException e)
    {
        var message = e.InnerException?.Message ?? e.Message;
        var paren = message.IndexOf(" (", StringComparison.Ordinal);
        return paren > 0 ? message[..paren] : message;
    }

    private static readonly TimeSpan ListingTimeout = TimeSpan.FromSeconds(15);

    public async Task<IReadOnlyList<FeedProgram>> ProgramsAsync(CancellationToken cancellation)
    {
        using var response = await SendAsync(new Uri(IndexUrl), cancellation, ListingTimeout);
        Expect(response, HttpStatusCode.OK);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        return await Parse(stream, FeedJsonContext.Default.ListFeedProgram, cancellation)
            ?? new List<FeedProgram>();
    }

    /// <summary>The status alone: GitHub's error bodies are web
    /// pages.</summary>
    private static void Expect(HttpResponseMessage response, HttpStatusCode expected)
    {
        if (response.StatusCode != expected)
            throw new ProgramFeedException($"{Host} answered {(int)response.StatusCode}");
    }

    private static async Task<T?> Parse<T>(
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
        Expect(response, HttpStatusCode.OK);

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
