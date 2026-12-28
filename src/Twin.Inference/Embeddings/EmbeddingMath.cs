using System.Text.Json;

namespace Twin.Inference.Embeddings;

public enum PoolingMode
{
    /// <summary>First token (bge-m3 dense embeddings).</summary>
    Cls,

    /// <summary>Average of the non-padding tokens (multilingual-e5).</summary>
    Mean,
}

/// <summary>
/// Token ids for XLM-RoBERTa models (bge-m3, multilingual-e5). Their vocabulary is the SentencePiece one shifted by
/// one ("fairseq offset"), with its own ids for the special tokens.
/// </summary>
public static class XlmRobertaIds
{
    public const long Bos = 0;
    public const long Pad = 1;
    public const long Eos = 2;
    public const long Unknown = 3;

    /// <summary>&lt;s&gt; + pieces + &lt;/s&gt;, at most <paramref name="maxTokens"/> ids in all.</summary>
    public static long[] Encode(IReadOnlyList<int> sentencePieceIds, int maxTokens)
    {
        var pieces = Math.Min(sentencePieceIds.Count, maxTokens - 2);
        var ids = new long[pieces + 2];
        ids[0] = Bos;
        for (var i = 0; i < pieces; i++)
        {
            var id = sentencePieceIds[i];
            ids[i + 1] = id == 0 ? Unknown : id + 1L;
        }

        ids[^1] = Eos;
        return ids;
    }
}

public static class EmbeddingBatch
{
    /// <summary>Right-pads the sequences to the longest one. Row-major [batch, sequenceLength].</summary>
    public static (long[] InputIds, long[] AttentionMask, int SequenceLength) Pad(IReadOnlyList<long[]> sequences)
    {
        var length = sequences.Max(s => s.Length);
        var ids = new long[sequences.Count * length];
        var mask = new long[sequences.Count * length];
        for (var row = 0; row < sequences.Count; row++)
        {
            for (var column = 0; column < length; column++)
            {
                var inside = column < sequences[row].Length;
                ids[row * length + column] = inside ? sequences[row][column] : XlmRobertaIds.Pad;
                mask[row * length + column] = inside ? 1 : 0;
            }
        }

        return (ids, mask, length);
    }
}

public static class EmbeddingPooling
{
    /// <summary>One L2-normalized vector per input, from hidden states laid out as [batch, sequenceLength, dimensions].</summary>
    public static float[][] Pool(
        ReadOnlySpan<float> hiddenStates, int batch, int sequenceLength, int dimensions, ReadOnlySpan<long> attentionMask, PoolingMode mode)
    {
        var vectors = new float[batch][];
        for (var row = 0; row < batch; row++)
        {
            var vector = new float[dimensions];
            var tokens = mode == PoolingMode.Cls ? 1 : sequenceLength;
            var counted = 0;
            for (var token = 0; token < tokens; token++)
            {
                if (attentionMask[row * sequenceLength + token] == 0)
                {
                    continue;
                }

                var state = hiddenStates.Slice((row * sequenceLength + token) * dimensions, dimensions);
                for (var d = 0; d < dimensions; d++)
                {
                    vector[d] += state[d];
                }

                counted++;
            }

            var norm = 0f;
            for (var d = 0; d < dimensions; d++)
            {
                vector[d] /= Math.Max(counted, 1);
                norm += vector[d] * vector[d];
            }

            norm = MathF.Sqrt(norm);
            if (norm > 0)
            {
                for (var d = 0; d < dimensions; d++)
                {
                    vector[d] /= norm;
                }
            }

            vectors[row] = vector;
        }

        return vectors;
    }
}

public static class EmbeddingFormat
{
    /// <summary>OpenAI "base64" encoding: the float32 values, little-endian. The OpenAI .NET client asks for it by default.</summary>
    public static string ToBase64(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector[i]);
        }

        return Convert.ToBase64String(bytes);
    }
}

/// <summary>The "input" field of an OpenAI-compatible /v1/embeddings request.</summary>
public static class EmbeddingInput
{
    public const int MaxInputs = 64;

    /// <summary>A string or an array of non-empty strings; false with an error message otherwise.</summary>
    public static bool TryRead(JsonElement input, out string[] texts, out string error)
    {
        texts = [];
        error = "";
        string?[] values = input.ValueKind switch
        {
            JsonValueKind.String => [input.GetString()],
            JsonValueKind.Array => [.. input.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null)],
            _ => [],
        };

        if (values.Length == 0)
        {
            error = "input must be a non-empty string or an array of strings.";
            return false;
        }

        if (values.Length > MaxInputs)
        {
            error = $"input accepts at most {MaxInputs} strings.";
            return false;
        }

        if (values.Any(string.IsNullOrEmpty))
        {
            error = "every input must be a non-empty string.";
            return false;
        }

        texts = values!;
        return true;
    }
}
