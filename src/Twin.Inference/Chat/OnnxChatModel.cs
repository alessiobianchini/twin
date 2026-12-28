using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntimeGenAI;

namespace Twin.Inference.Chat;

/// <summary>A generative model exported with onnxruntime-genai (phi, qwen, llama...), run in-process.</summary>
public sealed class OnnxChatModel : IDisposable
{
    private readonly Model _model;
    private readonly Tokenizer _tokenizer;
    private readonly InferenceOptions.ChatOptions _options;

    // One generation at a time: a small model already uses every core, and KV caches are large.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OnnxChatModel(IOptions<InferenceOptions> options)
    {
        _options = options.Value.Chat;
        _model = new Model(_options.ModelPath);
        _tokenizer = new Tokenizer(_model);
    }

    public string Name => _options.ModelName;

    public int MaxTokens => _options.MaxTokens;

    public async Task<ChatResult> CompleteAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Generate(request, cancellationToken), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private ChatResult Generate(ChatRequest request, CancellationToken cancellationToken)
    {
        // The model's own chat template (from genai_config / tokenizer_config) builds the prompt.
        var messages = JsonSerializer.Serialize(request.Messages.Select(m => new { role = m.Role, content = m.Content }));
        var prompt = _tokenizer.ApplyChatTemplate("", messages, "", add_generation_prompt: true);
        using var promptTokens = _tokenizer.Encode(prompt);
        var promptLength = promptTokens[0].Length;

        // Prompt plus answer must fit the model's window: a longer prompt gets less room, never an error from the runtime.
        var maxLength = Math.Min(promptLength + request.MaxTokens, _options.ContextLength);
        if (maxLength <= promptLength)
        {
            throw new ChatPromptTooLongException(promptLength, _options.ContextLength);
        }

        using var parameters = new GeneratorParams(_model);
        parameters.SetSearchOption("max_length", maxLength);
        if (request.Temperature is { } temperature && temperature > 0)
        {
            parameters.SetSearchOption("do_sample", true);
            parameters.SetSearchOption("temperature", temperature);
        }
        else
        {
            parameters.SetSearchOption("do_sample", false);
        }

        using var generator = new Generator(_model, parameters);
        generator.AppendTokenSequences(promptTokens);
        using var stream = _tokenizer.CreateStream();

        var text = new StringBuilder();
        var generated = 0;
        while (!generator.IsDone())
        {
            cancellationToken.ThrowIfCancellationRequested();
            generator.GenerateNextToken();
            text.Append(stream.Decode(generator.GetSequence(0)[^1]));
            generated++;
        }

        // Done before max_length means an end-of-sequence token: a natural stop. Otherwise the answer was cut.
        var finish = generated >= maxLength - promptLength ? "length" : "stop";
        return new ChatResult(text.ToString().Trim(), finish, promptLength, generated);
    }

    public void Dispose()
    {
        _tokenizer.Dispose();
        _model.Dispose();
        _gate.Dispose();
    }
}

public sealed class ChatPromptTooLongException(int promptTokens, int contextLength)
    : Exception($"The prompt has {promptTokens} tokens and the model context is {contextLength}.");
