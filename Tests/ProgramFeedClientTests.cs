using System.Net;
using System.Security.Cryptography;
using System.Text;
using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The server client over a fake handler: what it sends,
/// what it makes of the answers, and what it says when there is
/// none.</summary>
public sealed class ProgramFeedClientTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-feed-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Respond(request));
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(body),
    };

    private const string Listing = """
        [{"key": "wikipedia", "name": "Wick", "description": "Wikipedia and Wiktionary reader",
          "publisher": "CalmComputers", "version": "1.0.0", "size": 28160,
          "sha256": "abc", "uploaded": "2026-08-23T09:00:00Z",
          "download_url": "https://rmichie.com/api/v1/programs/wikipedia/download"}]
        """;

    private static (ProgramFeedClient Client, Handler Handler) Make(
        string key = "CCI-test", string url = ServerSettings.DefaultUrl)
    {
        var handler = new Handler();
        var settings = new ServerSettings { ApiKey = key, Url = url };
        return (new ProgramFeedClient(settings, handler), handler);
    }

    [Fact]
    public async Task ListsProgramsWithTheBearerKey()
    {
        var (client, handler) = Make();
        handler.Respond = _ => Json(Listing);

        var programs = await client.ProgramsAsync(CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://rmichie.com/api/v1/programs", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("CCI-test", request.Headers.Authorization.Parameter);
        var program = Assert.Single(programs);
        Assert.Equal("wikipedia", program.Key);
        Assert.Equal("Wick", program.Name);
        Assert.Equal("1.0.0", program.Version);
        Assert.Equal(28160, program.Size);
        Assert.Equal("https://rmichie.com/api/v1/programs/wikipedia/download", program.DownloadUrl);
        Assert.Equal(new DateTimeOffset(2026, 8, 23, 9, 0, 0, TimeSpan.Zero), program.Uploaded);
    }

    [Fact]
    public async Task AServerSettingWithATrailingSlashStillReachesTheApi()
    {
        var (client, handler) = Make(url: "http://localhost:8000/");
        handler.Respond = _ => Json("[]");
        await client.ProgramsAsync(CancellationToken.None);
        Assert.Equal("http://localhost:8000/api/v1/programs",
            handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task PlainHttpIsRefusedExceptOnThisMachine()
    {
        var (client, handler) = Make(url: "http://rmichie.com");
        var e = await Assert.ThrowsAsync<ProgramFeedException>(
            () => client.ProgramsAsync(CancellationToken.None));
        Assert.Equal("http://rmichie.com is not secure; the address must start with https", e.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task WithoutAKeyNothingIsSent()
    {
        var (client, handler) = Make(key: "");
        var e = await Assert.ThrowsAsync<ProgramFeedException>(
            () => client.ProgramsAsync(CancellationToken.None));
        Assert.Equal("No API key; set it in Settings", e.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ARefusedKeyIsSaidInTheServersName()
    {
        var (client, handler) = Make();
        handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var e = await Assert.ThrowsAsync<ProgramFeedException>(
            () => client.ProgramsAsync(CancellationToken.None));
        Assert.Equal("rmichie.com refused the API key", e.Message);
    }

    [Fact]
    public async Task AnUnreachableHostIsSaidOnce()
    {
        var (client, handler) = Make();
        handler.Respond = _ => throw new HttpRequestException(
            "No such host is known. (rmichie.com:443)");
        var e = await Assert.ThrowsAsync<ProgramFeedException>(
            () => client.ProgramsAsync(CancellationToken.None));
        Assert.Equal("Could not reach rmichie.com: No such host is known.", e.Message);
    }

    [Fact]
    public async Task NoShellBuildIsNull()
    {
        var (client, handler) = Make();
        handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.Null(await client.ShellAsync(CancellationToken.None));

        handler.Respond = _ => Json("""
            {"version": "0.3.0", "size": 14, "sha256": "def", "uploaded": "2026-08-23T09:00:00Z",
             "download_url": "https://rmichie.com/api/v1/shell/download"}
            """);
        var shell = await client.ShellAsync(CancellationToken.None);
        Assert.Equal("0.3.0", shell!.Version);
        Assert.Equal("https://rmichie.com/api/v1/shell/download", shell.DownloadUrl);
    }

    [Fact]
    public async Task ADownloadLandsOnlyWhenItMatchesItsChecksum()
    {
        var (client, handler) = Make();
        var body = Encoding.ASCII.GetBytes("PK package bytes");
        var sha = Convert.ToHexStringLower(SHA256.HashData(body));
        handler.Respond = _ => Bytes(body);
        var destination = Path.Combine(_dir, "sub", "wikipedia-1.0.0.lsi");

        await client.DownloadAsync(
            "https://rmichie.com/api/v1/programs/wikipedia/download", destination, sha,
            CancellationToken.None);
        Assert.Equal(body, await File.ReadAllBytesAsync(destination));
        Assert.Equal("CCI-test", handler.Requests[0].Headers.Authorization!.Parameter);

        var e = await Assert.ThrowsAsync<ProgramFeedException>(() => client.DownloadAsync(
            "https://rmichie.com/api/v1/programs/wikipedia/download",
            Path.Combine(_dir, "bad.lsi"), "0000", CancellationToken.None));
        Assert.Equal("The download did not match its checksum", e.Message);
        Assert.Empty(Directory.GetFiles(_dir, "bad*"));
    }

    [Fact]
    public async Task TheKeyNeverLeavesTheConfiguredServer()
    {
        var (client, handler) = Make();
        handler.Respond = _ => Bytes(Array.Empty<byte>());
        var sha = Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>()));
        await client.DownloadAsync(
            "https://elsewhere.example/file", Path.Combine(_dir, "x.bin"), sha,
            CancellationToken.None);
        Assert.Null(handler.Requests[0].Headers.Authorization);
    }
}
