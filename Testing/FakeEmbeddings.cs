using Lightspeed.Core;

namespace Lightspeed.Testing;

/// <summary>
/// Embeddings without a model: a text's vector is its words and letter
/// triples hashed into 64 buckets, normalized. Similar spellings land
/// close, which is enough to test ranking; meaning a model would know
/// is given by <see cref="Synonyms"/>, groups of words that count as
/// one ("physics" and "mechanics"). Deterministic, instant, and ready
/// unless a test says otherwise. Every call is recorded.
/// </summary>
public sealed class FakeEmbeddings : IEmbeddingService
{
    public const string Model = "fake";
    private const int Dimensions = 64;
    private readonly object _gate = new();

    public IReadOnlyList<EmbeddingModel> Models { get; } =
        [new EmbeddingModel(Model, "Fake model", Dimensions, 0f), new EmbeddingModel("other", "Other fake", Dimensions, 0f)];

    public string DefaultModel { get; set; } = Model;

    /// <summary>The state every model reports; set it to Loading to
    /// test ranking before the model is ready.</summary>
    public EmbeddingState Current { get; set; } = EmbeddingState.Ready;

    public List<string[]> Synonyms { get; } = [];

    /// <summary>The texts embedded, in order.</summary>
    public List<string> Embedded { get; } = [];

    public int Prepared { get; private set; }

    public EmbeddingState State(string model) => Current;
    public string? Problem(string model) => Current == EmbeddingState.Failed ? "Fake failure" : null;

    public void Prepare(string model)
    {
        lock (_gate)
            Prepared++;
    }

    public float[]? Embed(string model, string text)
    {
        if (Current != EmbeddingState.Ready)
            return null;
        lock (_gate)
            Embedded.Add(text);
        var v = new float[Dimensions];
        foreach (var word in text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var canonical = Synonyms.FirstOrDefault(g => g.Contains(word))?[0] ?? word;
            v[Bucket("w:" + canonical)] += 3;
            var padded = $" {canonical} ";
            for (var i = 0; i + 3 <= padded.Length; i++)
                v[Bucket(padded.Substring(i, 3))] += 1;
        }
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        if (norm > 0)
            for (var i = 0; i < v.Length; i++)
                v[i] /= norm;
        return v;
    }

    public float Similarity(string model, float cosine) => Math.Clamp(cosine, 0, 1);

    /// <summary>FNV-1a, so the buckets are the same on every run.</summary>
    private static int Bucket(string s)
    {
        var hash = 2166136261u;
        foreach (var c in s)
            hash = (hash ^ c) * 16777619u;
        return (int)(hash % Dimensions);
    }
}
