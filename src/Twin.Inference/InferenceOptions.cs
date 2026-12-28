using Twin.Inference.Embeddings;

namespace Twin.Inference;

public sealed class InferenceOptions
{
    public const string Section = "Inference";

    /// <summary>Shared key, sent by OpenAI-compatible clients as "Authorization: Bearer". Secret.</summary>
    public string ApiKey { get; set; } = "";

    public EmbeddingOptions Embedding { get; set; } = new();

    public ChatOptions Chat { get; set; } = new();

    public sealed class EmbeddingOptions
    {
        /// <summary>Folder with the ONNX model and its SentencePiece tokenizer. Empty: embeddings disabled.</summary>
        public string ModelPath { get; set; } = "";

        /// <summary>Name reported in responses.</summary>
        public string ModelName { get; set; } = "bge-m3";

        public string OnnxFile { get; set; } = "model.onnx";

        public string TokenizerFile { get; set; } = "sentencepiece.bpe.model";

        /// <summary>Cls for bge-m3, Mean for multilingual-e5.</summary>
        public PoolingMode Pooling { get; set; } = PoolingMode.Cls;

        /// <summary>Longer texts are truncated. bge-m3 accepts 8192, but memory and CPU time grow with the square of the length.</summary>
        public int MaxTokens { get; set; } = 512;
    }

    public sealed class ChatOptions
    {
        /// <summary>Folder of an onnxruntime-genai model (genai_config.json, model.onnx, tokenizer). Empty: chat disabled.</summary>
        public string ModelPath { get; set; } = "";

        /// <summary>Name reported in responses.</summary>
        public string ModelName { get; set; } = "local-chat";

        /// <summary>Upper bound on generated tokens per request, whatever the client asks.</summary>
        public int MaxTokens { get; set; } = 512;

        /// <summary>Prompt plus answer must fit this window. Set it to the model's context length.</summary>
        public int ContextLength { get; set; } = 4096;
    }
}
