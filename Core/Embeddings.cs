using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>The shell's embeddings document: the model a program uses
/// when it names none, chosen on the Settings screen. Null is the
/// service's own default.</summary>
public sealed class EmbeddingSettings
{
    public const string Key = "embeddings";

    public string? Model { get; set; }

    public static EmbeddingSettings From(SettingsService settings) =>
        settings.Get(Key, EmbeddingJsonContext.Default.EmbeddingSettings);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(EmbeddingSettings))]
public sealed partial class EmbeddingJsonContext : JsonSerializerContext
{
}

/// <summary>A sentence-embedding model the shell can run: its id (what
/// settings and stored vectors name it by), how it is spoken, its
/// vector size, and its baseline - the typical cosine of two unrelated
/// texts, which differs a great deal between models (bge's sit near
/// 0.53, MiniLM's near 0.14) and which a caller subtracts before treating a
/// cosine as a similarity (<see cref="IEmbeddingService.Similarity"/>).</summary>
public sealed record EmbeddingModel(string Id, string Name, int Dimensions, float Baseline);

public enum EmbeddingState
{
    /// <summary>Not on this machine; <see cref="IEmbeddingService.Prepare"/>
    /// fetches it.</summary>
    Missing,
    Downloading,
    Loading,
    Ready,

    /// <summary>The download or the load failed;
    /// <see cref="IEmbeddingService.Problem"/> says why.</summary>
    Failed,
}

/// <summary>
/// Sentence embeddings, owned by the shell for the process: a model is
/// downloaded once into the profile and loaded once, whichever program
/// asks, and its native runtime is loaded once rather than once per
/// generation of a program (the repository CLAUDE.md, section 4.7: a
/// collectible load context cannot unload a native library).
///
/// Like <see cref="IAudioService"/>, nothing here takes a delegate:
/// strings go in, arrays come out, and a program's code never runs on
/// the service's threads. Every member is safe to call from any thread.
/// Vectors are normalized, so a dot product is a cosine.
/// </summary>
public interface IEmbeddingService
{
    /// <summary>Every model the service can run, the default first.</summary>
    IReadOnlyList<EmbeddingModel> Models { get; }

    /// <summary>The model a caller uses when it names none: the
    /// "Embedding model" setting.</summary>
    string DefaultModel { get; }

    EmbeddingState State(string model);

    /// <summary>Why the model failed, in words to speak; null unless
    /// <see cref="State"/> is Failed.</summary>
    string? Problem(string model);

    /// <summary>Start fetching and loading the model in the background,
    /// if it is not already ready or on its way. A failed model is
    /// tried again.</summary>
    void Prepare(string model);

    /// <summary>The text's vector, or null while the model is not
    /// ready. Blocks for the inference itself, a few milliseconds for a
    /// short text.</summary>
    float[]? Embed(string model, string text);

    /// <summary>A cosine rescaled so that unrelated text is 0 and the
    /// same text is 1, clamped at 0 below.</summary>
    float Similarity(string model, float cosine);
}

/// <summary>No model at all: callers rank without embeddings. What a
/// shell has until the entry point gives it the real service, and what
/// a headless test has unless it asks for the fake.</summary>
public sealed class NoEmbeddings : IEmbeddingService
{
    public static readonly NoEmbeddings Instance = new();

    public IReadOnlyList<EmbeddingModel> Models { get; } = [];
    public string DefaultModel => "";
    public EmbeddingState State(string model) => EmbeddingState.Failed;
    public string? Problem(string model) => "No embedding model is available";
    public void Prepare(string model)
    {
    }

    public float[]? Embed(string model, string text) => null;
    public float Similarity(string model, float cosine) => Math.Max(0, cosine);
}
