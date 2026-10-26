using Lightspeed.Core;

namespace Lightspeed.Embeddings;

/// <summary>How a model turns its per-token outputs into one vector:
/// the first token's (bge is trained so the [CLS] token speaks for the
/// text) or the mean over the real tokens (MiniLM).</summary>
public enum Pooling
{
    First,
    Mean,
}

/// <summary>One file of a model: where it comes from, and the size and
/// SHA-256 it must have when it lands. The address names a commit, not
/// a branch, so what is fetched is what was checked.</summary>
public sealed record ModelFile(string Name, string Url, long Size, string Sha256);

/// <summary>A model the shell knows how to fetch and run.</summary>
public sealed record ModelSource(EmbeddingModel Model, Pooling Pooling, ModelFile Weights, ModelFile Vocabulary)
{
    public long Size => Weights.Size + Vocabulary.Size;
}

/// <summary>
/// The models on offer, the default first. Both are int8 exports of
/// the original weights (Xenova's on Hugging Face), a quarter the size
/// of the full-precision ones for no difference a ranking notices, and
/// they share BERT's uncased vocabulary. bge-small is the default (the
/// knowledge base's projects/organizer.md, decision 27): on benchmarks
/// about ten points better than MiniLM at retrieval and about three at
/// sentence similarity, for twice the inference, still a few
/// milliseconds for a short text.
///
/// A baseline is the mean cosine between short unrelated texts, as
/// <c>EmbeddingServiceTests.BaselinesMatchWhatIsMeasured</c> measures it
/// over twenty everyday concepts (26 October 2026): bge 0.53 with a
/// spread of 0.05, MiniLM 0.14 with 0.09. Below it a pair is unrelated.
/// </summary>
public static class Catalogue
{
    private const string Vocab = "07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3";

    public static readonly ModelSource BgeSmall = new(
        new EmbeddingModel("bge-small-en-v1.5", "bge small", 384, Baseline: 0.53f),
        Pooling.First,
        new ModelFile("model.onnx",
            "https://huggingface.co/Xenova/bge-small-en-v1.5/resolve/ea104dacec62c0de699686887e3f920caeb4f3e3/onnx/model_quantized.onnx",
            34014426, "6c9c6101a956d62dfb5e7190c538226c0c5bb9cb27b651234b6df063ee7dbfe4"),
        new ModelFile("vocab.txt",
            "https://huggingface.co/Xenova/bge-small-en-v1.5/resolve/ea104dacec62c0de699686887e3f920caeb4f3e3/vocab.txt",
            231508, Vocab));

    public static readonly ModelSource MiniLm = new(
        new EmbeddingModel("all-MiniLM-L6-v2", "MiniLM", 384, Baseline: 0.14f),
        Pooling.Mean,
        new ModelFile("model.onnx",
            "https://huggingface.co/Xenova/all-MiniLM-L6-v2/resolve/751bff37182d3f1213fa05d7196b954e230abad9/onnx/model_quantized.onnx",
            22972370, "afdb6f1a0e45b715d0bb9b11772f032c399babd23bfc31fed1c170afc848bdb1"),
        new ModelFile("vocab.txt",
            "https://huggingface.co/Xenova/all-MiniLM-L6-v2/resolve/751bff37182d3f1213fa05d7196b954e230abad9/vocab.txt",
            231508, Vocab));

    public static readonly IReadOnlyList<ModelSource> All = [BgeSmall, MiniLm];

    public static ModelSource? Find(string id) => All.FirstOrDefault(m => m.Model.Id == id);
}
