using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Twin.Inference.Embeddings;

/// <summary>An XLM-RoBERTa embedding model (bge-m3, multilingual-e5) run on CPU with ONNX Runtime.</summary>
public sealed class OnnxEmbeddingModel : IDisposable
{
    private readonly InferenceSession _session;
    private readonly SentencePieceTokenizer _tokenizer;
    private readonly InferenceOptions.EmbeddingOptions _options;
    private readonly bool _needsTokenTypeIds;

    // One batch at a time: a bge-m3 batch can take hundreds of MB, and the CPU is the limit anyway.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OnnxEmbeddingModel(IOptions<InferenceOptions> options)
    {
        _options = options.Value.Embedding;
        using (var tokenizer = File.OpenRead(Path.Combine(_options.ModelPath, _options.TokenizerFile)))
        {
            _tokenizer = SentencePieceTokenizer.Create(tokenizer, addBeginningOfSentence: false, addEndOfSentence: false);
        }

        _session = new InferenceSession(Path.Combine(_options.ModelPath, _options.OnnxFile));
        _needsTokenTypeIds = _session.InputNames.Contains("token_type_ids");
    }

    public string Name => _options.ModelName;

    public async Task<(float[][] Vectors, int Tokens)> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var sequences = texts
            .Select(t => XlmRobertaIds.Encode(_tokenizer.EncodeToIds(t, addBeginningOfSentence: false, addEndOfSentence: false), _options.MaxTokens))
            .ToList();
        var (ids, mask, length) = EmbeddingBatch.Pad(sequences);
        int[] shape = [texts.Count, length];

        List<NamedOnnxValue> inputs =
        [
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, shape)),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(mask, shape)),
        ];
        if (_needsTokenTypeIds)
        {
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(new long[ids.Length], shape)));
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var results = _session.Run(inputs);
            var output = results[0].AsTensor<float>();
            var dims = output.Dimensions;
            var data = output.ToArray();
            var vectors = dims.Length switch
            {
                // [batch, sequence, hidden]: pool the tokens.
                3 => EmbeddingPooling.Pool(data, dims[0], dims[1], dims[2], mask, _options.Pooling),
                // [batch, hidden]: the model already pooled; only normalize.
                2 => EmbeddingPooling.Pool(data, dims[0], 1, dims[1], Enumerable.Repeat(1L, dims[0]).ToArray(), PoolingMode.Cls),
                _ => throw new InvalidOperationException($"Unexpected embedding output rank {dims.Length}."),
            };
            return (vectors, sequences.Sum(s => s.Length));
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _session.Dispose();
        _gate.Dispose();
    }
}
