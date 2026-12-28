using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Twin.Inference;
using Twin.Inference.Chat;
using Twin.Inference.Embeddings;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddOptions<InferenceOptions>()
    .Bind(builder.Configuration.GetSection(InferenceOptions.Section))
    .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "Inference:ApiKey is required.")
    .Validate(o => Twin.Contracts.ApiKeyRules.IsStrong(o.ApiKey), "Inference:ApiKey: " + Twin.Contracts.ApiKeyRules.Message)
    .ValidateOnStart();

var embeddingEnabled = !string.IsNullOrWhiteSpace(builder.Configuration[$"{InferenceOptions.Section}:Embedding:ModelPath"]);
if (embeddingEnabled)
{
    builder.Services.AddSingleton<OnnxEmbeddingModel>();
}

var chatEnabled = !string.IsNullOrWhiteSpace(builder.Configuration[$"{InferenceOptions.Section}:Chat:ModelPath"]);
if (chatEnabled)
{
    builder.Services.AddSingleton<OnnxChatModel>();
}

var app = builder.Build();

app.MapDefaultEndpoints();

// Load the model at startup, so a wrong path fails now and the first request is not slow.
if (embeddingEnabled)
{
    var model = app.Services.GetRequiredService<OnnxEmbeddingModel>();
    app.Logger.LogInformation("Embedding model {Model} loaded", model.Name);
}
else
{
    app.Logger.LogWarning("Inference:Embedding:ModelPath is not set: /v1/embeddings answers 503");
}

if (chatEnabled)
{
    var chat = app.Services.GetRequiredService<OnnxChatModel>();
    app.Logger.LogInformation("Chat model {Model} loaded", chat.Name);
}
else
{
    app.Logger.LogWarning("Inference:Chat:ModelPath is not set: /v1/chat/completions answers 503");
}

// OpenAI-compatible clients send the key as a bearer token.
app.UseWhen(context => context.Request.Path.StartsWithSegments("/v1"), branch => branch.Use(async (context, next) =>
{
    var expected = "Bearer " + context.RequestServices.GetRequiredService<IOptions<InferenceOptions>>().Value.ApiKey;
    var provided = context.Request.Headers.Authorization.ToString();
    if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(expected)))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next(context);
}));

// Subset of the OpenAI embeddings API: input, model (echoed), encoding_format float|base64.
app.MapPost("/v1/embeddings", async (JsonElement body, IServiceProvider services, CancellationToken cancellationToken) =>
{
    if (services.GetService<OnnxEmbeddingModel>() is not { } model)
    {
        return Error(StatusCodes.Status503ServiceUnavailable, "No embedding model is configured.");
    }

    if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("input", out var input))
    {
        return Error(StatusCodes.Status400BadRequest, "input is required.");
    }

    if (!EmbeddingInput.TryRead(input, out var texts, out var inputError))
    {
        return Error(StatusCodes.Status400BadRequest, inputError);
    }

    var format = body.TryGetProperty("encoding_format", out var f) ? f.GetString() : "float";
    if (format is not ("float" or "base64"))
    {
        return Error(StatusCodes.Status400BadRequest, "encoding_format must be float or base64.");
    }

    var (vectors, tokens) = await model.EmbedAsync(texts, cancellationToken);

    if (body.TryGetProperty("dimensions", out var dimensions) && dimensions.ValueKind == JsonValueKind.Number &&
        dimensions.GetInt32() != vectors[0].Length)
    {
        return Error(StatusCodes.Status400BadRequest, $"This model returns {vectors[0].Length} dimensions.");
    }

    return Results.Json(new
    {
        @object = "list",
        model = model.Name,
        data = vectors.Select((v, i) => new
        {
            @object = "embedding",
            index = i,
            embedding = format == "base64" ? (object)EmbeddingFormat.ToBase64(v) : v,
        }),
        usage = new { prompt_tokens = tokens, total_tokens = tokens },
    });
});

// Subset of the OpenAI chat completions API: text only, no tools, no streaming (see ChatRequestReader).
app.MapPost("/v1/chat/completions", async (JsonElement body, IServiceProvider services, CancellationToken cancellationToken) =>
{
    if (services.GetService<OnnxChatModel>() is not { } model)
    {
        return Error(StatusCodes.Status503ServiceUnavailable, "No chat model is configured.");
    }

    if (!ChatRequestReader.TryRead(body, model.MaxTokens, out var request, out var error))
    {
        return Error(StatusCodes.Status400BadRequest, error);
    }

    try
    {
        var result = await model.CompleteAsync(request, cancellationToken);
        return Results.Json(ChatResponseWriter.Write(model.Name, result, "chatcmpl-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }
    catch (ChatPromptTooLongException e)
    {
        return Error(StatusCodes.Status400BadRequest, e.Message);
    }
});

app.Run();

static IResult Error(int status, string message) =>
    Results.Json(new { error = new { message, type = "invalid_request_error" } }, statusCode: status);
