using System.Text.Json;
using Twin.Inference.Embeddings;

namespace Twin.Inference.Tests;

public class XlmRobertaIdsTests
{
    [Fact]
    public void Pieces_are_shifted_and_wrapped_in_special_tokens() =>
        // SentencePiece 5 and 10 become 6 and 11; <s> = 0, </s> = 2.
        Assert.Equal([0L, 6, 11, 2], XlmRobertaIds.Encode([5, 10], maxTokens: 512));

    [Fact]
    public void SentencePiece_unknown_maps_to_the_model_unknown() =>
        Assert.Equal([0L, 3, 2], XlmRobertaIds.Encode([0], maxTokens: 512));

    [Fact]
    public void Long_input_is_truncated_keeping_the_end_token() =>
        Assert.Equal([0L, 11, 12, 2], XlmRobertaIds.Encode([10, 11, 12, 13, 14], maxTokens: 4));

    [Fact]
    public void Empty_input_is_just_the_special_tokens() =>
        Assert.Equal([0L, 2], XlmRobertaIds.Encode([], maxTokens: 512));
}

public class EmbeddingBatchTests
{
    [Fact]
    public void Shorter_sequences_are_padded_and_masked()
    {
        var (ids, mask, length) = EmbeddingBatch.Pad([[0, 6, 2], [0, 2]]);

        Assert.Equal(3, length);
        Assert.Equal([0L, 6, 2, 0, 2, XlmRobertaIds.Pad], ids);
        Assert.Equal([1L, 1, 1, 1, 1, 0], mask);
    }
}

public class EmbeddingPoolingTests
{
    // batch 2, sequence 2, dimensions 2. Second input has one padding token.
    private static readonly float[] Hidden = [3, 4, 100, 100, 1, 0, 50, 50];
    private static readonly long[] Mask = [1, 1, 1, 0];

    [Fact]
    public void Cls_takes_the_first_token_and_normalizes()
    {
        var vectors = EmbeddingPooling.Pool(Hidden, 2, 2, 2, Mask, PoolingMode.Cls);

        Assert.Equal([0.6f, 0.8f], vectors[0]);
        Assert.Equal([1f, 0f], vectors[1]);
    }

    [Fact]
    public void Mean_ignores_padding_and_normalizes()
    {
        var vectors = EmbeddingPooling.Pool(Hidden, 2, 2, 2, Mask, PoolingMode.Mean);

        // First: mean (51.5, 52) normalized. Second: only (1, 0), the padded token is ignored.
        var norm = MathF.Sqrt(51.5f * 51.5f + 52f * 52f);
        Assert.Equal(51.5f / norm, vectors[0][0], 5);
        Assert.Equal(52f / norm, vectors[0][1], 5);
        Assert.Equal([1f, 0f], vectors[1]);
    }

    [Fact]
    public void Zero_vector_stays_zero_instead_of_NaN()
    {
        var vectors = EmbeddingPooling.Pool([0, 0], 1, 1, 2, [1], PoolingMode.Cls);

        Assert.Equal([0f, 0f], vectors[0]);
    }
}

public class EmbeddingFormatTests
{
    [Fact]
    public void Base64_is_little_endian_float32()
    {
        var base64 = EmbeddingFormat.ToBase64([1f, -2.5f]);

        // 1.0f = 00 00 80 3F, -2.5f = 00 00 20 C0
        Assert.Equal(Convert.ToBase64String([0x00, 0x00, 0x80, 0x3F, 0x00, 0x00, 0x20, 0xC0]), base64);
    }
}

public class EmbeddingInputTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Single_string_is_one_input()
    {
        Assert.True(EmbeddingInput.TryRead(Json("\"ciao\""), out var texts, out _));
        Assert.Equal(["ciao"], texts);
    }

    [Fact]
    public void Array_of_strings_keeps_the_order()
    {
        Assert.True(EmbeddingInput.TryRead(Json("[\"a\", \"b\"]"), out var texts, out _));
        Assert.Equal(["a", "b"], texts);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"\"")]
    [InlineData("[\"a\", \"\"]")]
    [InlineData("[1, 2]")]
    [InlineData("42")]
    public void Invalid_input_is_rejected(string json)
    {
        Assert.False(EmbeddingInput.TryRead(Json(json), out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Too_many_inputs_are_rejected()
    {
        var json = "[" + string.Join(",", Enumerable.Repeat("\"x\"", EmbeddingInput.MaxInputs + 1)) + "]";

        Assert.False(EmbeddingInput.TryRead(Json(json), out _, out var error));
        Assert.Contains(EmbeddingInput.MaxInputs.ToString(), error);
    }
}
