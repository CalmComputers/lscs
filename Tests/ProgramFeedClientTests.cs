using System.Net;
using System.Security.Cryptography;
using System.Text;
using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The GitHub client over a fake handler: what it asks for,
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
        Content = new StringContent(body, Encoding.UTF8, "application/octet-stream"),
    };

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(body),
    };

    private const string Package =
        "https://github.com/CalmComputers/lscs/releases/download/programs/wikipedia-1.0.0.lsi";

    private const string Listing = $$"""
        [{"key": "wikipedia", "name": "Wick", "description": "Wikipedia and Wiktionary reader",
          "publisher": "CalmComputers", "version": "1.0.0", "size": 28160,
          "sha256": "abc", "download_url": "{{Package}}"}]
        """;

    private static (ProgramFeedClient Client, Handler Handler) Make()
    {
        var handler = new Handler();
        return (new ProgramFeedClient(handler), handler);
    }

    [Fact]
    public async Task ListsProgramsFromTheReleaseWithNoAccount()
    {
        var (client, handler) = Make();
        handler.Respond = _ => Json(Listing);

        var programs = await client.ProgramsAsync(CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(
            "https://github.com/CalmComputers/lscs/releases/download/programs/programs.json",
            request.RequestUri!.ToString());
        Assert.Null(request.Headers.Authorization);
        Assert.Equal(
            new FeedProgram(
                "wikipedia", "Wick", "Wikipedia and Wiktionary reader", "CalmComputers", "1.0.0",
                28160, "abc", Package),
            Assert.Single(programs));
    }

    [Fact]
    public async Task AnErrorIsItsStatusAndNotGitHubsWebPage()
    {
        var (client, handler) = Make();
        handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("<!DOCTYPE html><html>"),
        };
        var e = await Assert.ThrowsAsync<ProgramFeedException>(
            () => client.ProgramsAsync(CancellationToken.None));
        Assert.Equal("GitHub answered 404", e.Message);
    }

    [Fact]
    public async Task SomethingThatIsNotAListingIsSaid()
    {
        var (client, handler) = Make();
        handler.Respond = _ => Json("<!DOCTYPE html>");
        var e = await Assert.ThrowsAsync<ProgramFeedException>(
            () => client.ProgramsAsync(CancellationToken.None));
        Assert.Equal("GitHub answered something that is not a listing", e.Message);
    }

    [Fact]
    public async Task AnUnreachableHostIsSaidOnce()
    {
        var (client, handler) = Make();
        handler.Respond = _ => throw new HttpRequestException(
            "No such host is known. (github.com:443)");
        var e = await Assert.ThrowsAsync<ProgramFeedException>(
            () => client.ProgramsAsync(CancellationToken.None));
        Assert.Equal("Could not reach GitHub: No such host is known.", e.Message);
    }

    [Fact]
    public async Task ADownloadLandsOnlyWhenItMatchesItsChecksum()
    {
        var (client, handler) = Make();
        var body = Encoding.ASCII.GetBytes("PK package bytes");
        var sha = Convert.ToHexStringLower(SHA256.HashData(body));
        handler.Respond = _ => Bytes(body);
        var destination = Path.Combine(_dir, "sub", "wikipedia-1.0.0.lsi");

        await client.DownloadAsync(Package, destination, sha, CancellationToken.None);
        Assert.Equal(body, await File.ReadAllBytesAsync(destination));

        var e = await Assert.ThrowsAsync<ProgramFeedException>(() => client.DownloadAsync(
            Package, Path.Combine(_dir, "bad.lsi"), "0000", CancellationToken.None));
        Assert.Equal("The download did not match its checksum", e.Message);
        Assert.Empty(Directory.GetFiles(_dir, "bad*"));
    }
}
