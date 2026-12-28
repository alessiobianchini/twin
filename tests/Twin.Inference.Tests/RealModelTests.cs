using System.Text.Json;
using Twin.Inference.Embeddings;
using Microsoft.Extensions.Options;
using Microsoft.ML.Tokenizers;

namespace Twin.Inference.Tests;

/// <summary>
/// Runs only when TWIN_TEST_EMBEDDING_MODEL points to a model folder (model.onnx, sentencepiece.bpe.model,
/// tokenizer.json), e.g. the ONNX export of intfloat/multilingual-e5-small. TWIN_TEST_EMBEDDING_POOLING: Cls or Mean.
/// </summary>
public sealed class RealModelFactAttribute : FactAttribute
{
    public RealModelFactAttribute()
    {
        if (string.IsNullOrEmpty(RealModelTests.ModelPath))
        {
            Skip = "Set TWIN_TEST_EMBEDDING_MODEL to a model folder to run.";
        }
    }
}

public class RealModelTests
{
    public static string? ModelPath => Environment.GetEnvironmentVariable("TWIN_TEST_EMBEDDING_MODEL");

    private static PoolingMode Pooling =>
        Enum.TryParse<PoolingMode>(Environment.GetEnvironmentVariable("TWIN_TEST_EMBEDDING_POOLING"), out var mode) ? mode : PoolingMode.Mean;

    private static readonly string[] Texts =
    [
        "Domani alle 9 ho la riunione con Marco.",
        "Perché l'università è chiusa? È festa!",
        "Il mio IBAN finisce con 4821 e la targa è AB123CD.",
        "query: what time is the dentist appointment",
    ];

    [RealModelFact]
    public void Special_token_ids_match_the_model_vocabulary()
    {
        var vocabulary = ReadVocabulary();

        Assert.Equal("<s>", vocabulary[(int)XlmRobertaIds.Bos]);
        Assert.Equal("<pad>", vocabulary[(int)XlmRobertaIds.Pad]);
        Assert.Equal("</s>", vocabulary[(int)XlmRobertaIds.Eos]);
        Assert.Equal("<unk>", vocabulary[(int)XlmRobertaIds.Unknown]);
    }

    [RealModelFact]
    public void Token_ids_rebuild_the_original_text()
    {
        var vocabulary = ReadVocabulary();
        using var stream = File.OpenRead(Path.Combine(ModelPath!, "sentencepiece.bpe.model"));
        var tokenizer = SentencePieceTokenizer.Create(stream, addBeginningOfSentence: false, addEndOfSentence: false);

        foreach (var text in Texts)
        {
            var ids = XlmRobertaIds.Encode(tokenizer.EncodeToIds(text, addBeginningOfSentence: false, addEndOfSentence: false), 512);
            var pieces = ids[1..^1].Select(id => vocabulary[(int)id]);

            // A wrong offset would map every piece to its neighbour in the vocabulary and the text would not come back.
            Assert.Equal(text, string.Concat(pieces).Replace('▁', ' ').TrimStart());
            Assert.DoesNotContain(XlmRobertaIds.Unknown, ids);
        }
    }

    [RealModelFact]
    public async Task Related_texts_are_closer_than_unrelated_ones()
    {
        using var model = new OnnxEmbeddingModel(Options.Create(new InferenceOptions
        {
            Embedding = new() { ModelPath = ModelPath!, Pooling = Pooling },
        }));

        var (vectors, _) = await model.EmbedAsync(
        [
            "query: a che ora è il dentista?",
            "passage: Appuntamento dal dentista giovedì alle 15:30.",
            "passage: Dentist appointment on Thursday at 3:30 pm.",
            "passage: La ricetta della carbonara prevede guanciale e pecorino.",
        ], CancellationToken.None);

        Assert.All(vectors, v => Assert.Equal(1f, MathF.Sqrt(v.Sum(x => x * x)), 3));
        var italian = Dot(vectors[0], vectors[1]);
        var english = Dot(vectors[0], vectors[2]);
        var unrelated = Dot(vectors[0], vectors[3]);
        Assert.True(italian > unrelated + 0.05f, $"italian {italian}, unrelated {unrelated}");
        Assert.True(english > unrelated + 0.05f, $"english {english}, unrelated {unrelated}");
    }

    private static float Dot(float[] a, float[] b) => a.Zip(b, (x, y) => x * y).Sum();

    /// <summary>Model vocabulary from tokenizer.json (Unigram): the index in the list is the model's token id.</summary>
    private static string[] ReadVocabulary()
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ModelPath!, "tokenizer.json")));
        return [.. json.RootElement.GetProperty("model").GetProperty("vocab").EnumerateArray().Select(entry => entry[0].GetString()!)];
    }
}
