using System.Net;
using System.Security.Cryptography;
using Lightspeed.Core;
using Lightspeed.Embeddings;
using Xunit;
using Xunit.Abstractions;

namespace Lightspeed.Tests;

/// <summary>The shell's embedding service: fetching a model checked
/// against its pinned size and hash, and the real models where this
/// machine has them in its profile (like RcloneTests, a machine without
/// them returns at once). Nothing here downloads.</summary>
public sealed class EmbeddingServiceTests(ITestOutputHelper output)
{
    private sealed class Serve(byte[] body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }

    private static ModelFile FileFor(byte[] body, long? size = null) =>
        new("model.onnx", "https://example.test/model.onnx", size ?? body.Length,
            Convert.ToHexStringLower(SHA256.HashData(body)));

    private static string Temp() => Path.Combine(Path.GetTempPath(), "lightspeed-model-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task AFetchLandsOnlyWhenItMatches()
    {
        var folder = Temp();
        Directory.CreateDirectory(folder);
        try
        {
            var body = new byte[100_000];
            new Random(1).NextBytes(body);
            var path = Path.Combine(folder, "model.onnx");

            await OnnxEmbeddingService.Fetch(new HttpClient(new Serve(body)), FileFor(body), path, default);
            Assert.Equal(body, File.ReadAllBytes(path));

            var other = Path.Combine(folder, "other.onnx");
            var wrong = FileFor(body) with { Sha256 = new string('0', 64) };
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                OnnxEmbeddingService.Fetch(new HttpClient(new Serve(body)), wrong, other, default));
            Assert.False(File.Exists(other));
            Assert.False(File.Exists(other + ".part"));

            // A larger answer is stopped at the size the catalogue names.
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                OnnxEmbeddingService.Fetch(new HttpClient(new Serve(body)), FileFor(body, size: 10), other, default));
            Assert.False(File.Exists(other));

            await Assert.ThrowsAsync<HttpRequestException>(() =>
                OnnxEmbeddingService.Fetch(new HttpClient(new Serve([], HttpStatusCode.NotFound)), FileFor(body), other, default));
            Assert.False(File.Exists(other));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TheDefaultIsBgeSmallUnlessTheSettingSaysOtherwise()
    {
        var folder = Temp();
        try
        {
            var settings = new SettingsService(new SettingsStore(folder));
            using var service = new OnnxEmbeddingService(Path.Combine(folder, "models"), settings, new HttpClient(new Serve([])));
            Assert.Equal("bge-small-en-v1.5", service.DefaultModel);
            EmbeddingSettings.From(settings).Model = "all-MiniLM-L6-v2";
            Assert.Equal("all-MiniLM-L6-v2", service.DefaultModel);
            EmbeddingSettings.From(settings).Model = "gone";
            Assert.Equal("bge-small-en-v1.5", service.DefaultModel);
            Assert.Equal(EmbeddingState.Missing, service.State("bge-small-en-v1.5"));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The service over this machine's own models, offline:
    /// any fetch it tried would fail. Null when the model is not here.</summary>
    private static OnnxEmbeddingService? Real(string model, string folder)
    {
        var weights = Path.Combine(Profile.User.Models, model, "model.onnx");
        if (!File.Exists(weights))
            return null;
        var service = new OnnxEmbeddingService(Profile.User.Models,
            new SettingsService(new SettingsStore(folder)), new HttpClient(new Serve([], HttpStatusCode.NotFound)));
        var until = Environment.TickCount64 + 60_000;
        while (service.State(model) is not (EmbeddingState.Ready or EmbeddingState.Failed) && Environment.TickCount64 < until)
            Thread.Sleep(50);
        Assert.Equal(EmbeddingState.Ready, service.State(model));
        return service;
    }

    private static float Cos(float[] a, float[] b) => a.Zip(b).Sum(p => p.First * p.Second);

    [Theory]
    [InlineData("bge-small-en-v1.5")]
    [InlineData("all-MiniLM-L6-v2")]
    public void ARealModelFindsMeaning(string model)
    {
        var folder = Temp();
        try
        {
            using var service = Real(model, folder);
            if (service is null)
                return;
            var lecture = service.Embed(model, "physics lecture")!;
            Assert.Equal(384, lecture.Length);
            Assert.InRange(MathF.Sqrt(lecture.Sum(x => x * x)), 0.999f, 1.001f);
            var near = Cos(lecture, service.Embed(model, "mechanics class")!);
            var far = Cos(lecture, service.Embed(model, "buy milk")!);
            output.WriteLine($"{model}: near {near:0.000}, far {far:0.000}");
            Assert.True(near > far + 0.05, $"near {near}, far {far}");
            Assert.True(service.Similarity(model, near) > service.Similarity(model, far));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The tuning table for the baselines in the catalogue: the
    /// mean and spread of cosines between short unrelated texts, and the
    /// timing of one embedding. Asserts that each catalogue baseline is
    /// within reach of what is measured.</summary>
    [Theory]
    [InlineData("bge-small-en-v1.5")]
    [InlineData("all-MiniLM-L6-v2")]
    public void BaselinesMatchWhatIsMeasured(string model)
    {
        string[] texts =
        [
            "physics lecture", "buy milk", "dentist appointment", "rent", "thermodynamics exam",
            "call mum", "fix the bike", "tax return", "birthday present for Sam", "read chapter 4",
            "water the plants", "book flights", "CS201 coursework", "pay the gas bill", "gym",
            "learn French verbs", "car insurance", "piano practice", "email the landlord", "recycling day",
        ];
        var folder = Temp();
        try
        {
            using var service = Real(model, folder);
            if (service is null)
                return;
            var vectors = texts.Select(t => service.Embed(model, t)!).ToArray();
            var cosines = new List<float>();
            for (var i = 0; i < vectors.Length; i++)
                for (var j = i + 1; j < vectors.Length; j++)
                    cosines.Add(Cos(vectors[i], vectors[j]));
            var mean = cosines.Average();
            var sd = Math.Sqrt(cosines.Average(c => (c - mean) * (c - mean)));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 50; i++)
                service.Embed(model, texts[i % texts.Length]);
            var ms = watch.Elapsed.TotalMilliseconds / 50;
            output.WriteLine($"{model}: unrelated mean {mean:0.000}, sd {sd:0.000}, min {cosines.Min():0.000}, max {cosines.Max():0.000}; {ms:0.0} ms an embedding");
            var baseline = Catalogue.Find(model)!.Model.Baseline;
            Assert.InRange(baseline, mean - 0.1f, mean + 0.1f);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The tuning table for <c>Ranker.Noise</c>: each prefix of
    /// a few words as it is typed, and the three texts it sits nearest,
    /// after the baseline. Half a word is noise; the floor sits above
    /// most of it and below whole words' true matches.</summary>
    [Theory]
    [InlineData("bge-small-en-v1.5")]
    [InlineData("all-MiniLM-L6-v2")]
    public void FragmentsTable(string model)
    {
        string[] texts =
        [
            "physics lecture", "buy milk", "dentist appointment", "rent", "thermodynamics exam",
            "call mum", "fix the bike", "tax return", "birthday present for Sam", "read chapter 4",
            "water the plants", "book flights", "CS201 coursework", "pay the gas bill", "gym",
            "learn French verbs", "car insurance", "piano practice", "email the landlord", "recycling day",
        ];
        var folder = Temp();
        try
        {
            using var service = Real(model, folder);
            if (service is null)
                return;
            var vectors = texts.Select(t => service.Embed(model, t)!).ToArray();
            foreach (var word in new[] { "mechanics", "groceries", "doctor", "music", "travel", "money" })
                for (var n = 1; n <= word.Length; n++)
                {
                    var q = service.Embed(model, word[..n])!;
                    var sims = texts.Select((t, i) => (t, s: service.Similarity(model, Cos(q, vectors[i]))))
                        .OrderByDescending(x => x.s).Take(3);
                    output.WriteLine($"{word[..n],-10} " + string.Join("; ", sims.Select(x => $"{x.t} {x.s:0.00}")));
                }
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}
