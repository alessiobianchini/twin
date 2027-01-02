var builder = DistributedApplication.CreateBuilder(args);

// Shared key the channels send to the Brain. Set it once with:
//   dotnet user-secrets set "Parameters:twin-api-key" "<a long random value>" --project src/Twin.AppHost
var apiKey = builder.AddParameter("twin-api-key", secret: true);

// pgvector image: the extension is used from M2 (memory); the schema starts in M0.
var postgres = builder.AddPostgres("postgres")
    .WithImage("pgvector/pgvector")
    .WithImageTag("pg17")
    .WithDataVolume();
var database = postgres.AddDatabase("twindb");
var productivityDatabase = postgres.AddDatabase("productivitydb");

// Productivity MCP server (email, calendar, tasks). Needs a 32-byte base64 key that encrypts the OAuth tokens.
var tokenEncryptionKey = builder.AddParameter("token-encryption-key", secret: true);

var productivity = builder.AddDotnetProject("productivity", "../Mcp/Twin.Mcp.Productivity/Twin.Mcp.Productivity.csproj")
    .WithReference(productivityDatabase)
    .WaitFor(productivityDatabase)
    .WithEnvironment("Productivity__ApiKey", apiKey)
    .WithEnvironment("Productivity__TokenEncryptionKey", tokenEncryptionKey);

// Account providers are optional: each is wired only when its client id is configured (see README).
if (!string.IsNullOrWhiteSpace(builder.Configuration["Parameters:microsoft-client-id"]))
{
    productivity.WithEnvironment("Productivity__Microsoft__ClientId", builder.AddParameter("microsoft-client-id"));
}

if (!string.IsNullOrWhiteSpace(builder.Configuration["Parameters:google-client-id"]))
{
    productivity
        .WithEnvironment("Productivity__Google__ClientId", builder.AddParameter("google-client-id"))
        .WithEnvironment("Productivity__Google__ClientSecret", builder.AddParameter("google-client-secret", secret: true));
}

// One CalDAV account (iCloud by default). The app-specific password is a secret parameter, never in the chat.
// The URL is optional and falls back to iCloud; more accounts can be added straight in the service's configuration.
if (!string.IsNullOrWhiteSpace(builder.Configuration["Parameters:caldav-username"]))
{
    productivity
        .WithEnvironment("Productivity__CalDav__0__Name", builder.AddParameter("caldav-name"))
        .WithEnvironment("Productivity__CalDav__0__Username", builder.AddParameter("caldav-username"))
        .WithEnvironment("Productivity__CalDav__0__Password", builder.AddParameter("caldav-password", secret: true));

    if (!string.IsNullOrWhiteSpace(builder.Configuration["Parameters:caldav-url"]))
    {
        productivity.WithEnvironment("Productivity__CalDav__0__Url", builder.AddParameter("caldav-url"));
    }
}

// Local ONNX models (ADR-0002): embeddings for the memory. Without a model folder it starts and answers 503.
// The Brain calls Inference with its own key when Parameters:inference-api-key is set, so the channel credential
// does not open the Inference service. Without it the shared key is used and the Brain logs a warning.
var dedicatedInferenceKey = !string.IsNullOrWhiteSpace(builder.Configuration["Parameters:inference-api-key"]);
var inferenceKey = dedicatedInferenceKey ? builder.AddParameter("inference-api-key", secret: true) : apiKey;
var inference = builder.AddDotnetProject("inference", "../Twin.Inference/Twin.Inference.csproj")
    .WithEnvironment("Inference__ApiKey", inferenceKey);

var embeddingsEnabled = !string.IsNullOrWhiteSpace(builder.Configuration["Parameters:embedding-model-path"]);
var embeddingModel = builder.Configuration["Parameters:embedding-model"] is { Length: > 0 } name ? name : "bge-m3";
var isE5 = embeddingModel.StartsWith("multilingual-e5", StringComparison.OrdinalIgnoreCase);
if (embeddingsEnabled)
{
    inference
        .WithEnvironment("Inference__Embedding__ModelPath", builder.AddParameter("embedding-model-path"))
        .WithEnvironment("Inference__Embedding__ModelName", embeddingModel)
        .WithEnvironment("Inference__Embedding__Pooling", isE5 ? "Mean" : "Cls");
}

// The Brain does not wait for MCP servers: when one is down, only its tools are missing.
var brain = builder.AddDotnetProject("brain", "../Twin.Brain/Twin.Brain.csproj")
    .WithReference(database)
    .WaitFor(database)
    .WithReference(productivity)
    .WithEnvironment("Mcp__Servers__productivity", "https+http://productivity/mcp")
    .WithEnvironment("Twin__ApiKey", apiKey);

// Memory recall needs embeddings; without a model the Brain saves facts without vectors and does not recall them.
if (embeddingsEnabled)
{
    brain
        .WithReference(inference)
        .WithEnvironment("Memory__EmbeddingEndpoint", "https+http://inference/v1")
        .WithEnvironment("Memory__EmbeddingModel", embeddingModel);
    if (dedicatedInferenceKey)
    {
        brain.WithEnvironment("Memory__EmbeddingApiKey", inferenceKey);
    }

    if (isE5)
    {
        // e5 needs these prefixes and scores unrelated texts around 0.75-0.81 (measured on e5-small).
        brain
            .WithEnvironment("Memory__QueryPrefix", "query: ")
            .WithEnvironment("Memory__PassagePrefix", "passage: ")
            .WithEnvironment("Memory__MinSimilarity", "0.84");
    }
}

// Local chat model (ADR-0002): answers without tools when Claude is unavailable. Off unless a provider is configured:
//   dotnet user-secrets set "Parameters:local-model-provider" "Ollama" --project src/Twin.AppHost
// "Ollama" runs the ollama/ollama container (pull the model once, see README); "OpenAICompatible" uses an endpoint you run;
// "Onnx" runs the model in Twin.Inference from an onnxruntime-genai folder (Parameters:chat-model-path), no container.
var localModelProvider = builder.Configuration["Parameters:local-model-provider"];
var localModelName = builder.Configuration["Parameters:local-model"];

if (string.Equals(builder.Configuration["Parameters:extract-facts"], "true", StringComparison.OrdinalIgnoreCase))
{
    // Needs a local model below: the Brain refuses to start otherwise.
    brain.WithEnvironment("Memory__ExtractFacts", "true");
}

switch (localModelProvider)
{
    case null or "" or "None":
        break;

    case "Ollama":
        var ollama = builder.AddContainer("ollama", "ollama/ollama")
            .WithHttpEndpoint(targetPort: 11434, name: "http")
            .WithVolume("twin-ollama", "/root/.ollama");
        if (string.Equals(builder.Configuration["Parameters:ollama-gpu"], "true", StringComparison.OrdinalIgnoreCase))
        {
            ollama.WithContainerRuntimeArgs("--gpus=all");
        }

        // The Brain does not wait for it: without the model the chat just has no fallback.
        brain
            .WithReference(ollama.GetEndpoint("http"))
            .WithEnvironment("Twin__LocalModel__Provider", "Ollama")
            .WithEnvironment("Twin__LocalModel__Endpoint", "https+http://ollama/v1")
            .WithEnvironment("Twin__LocalModel__Model", string.IsNullOrWhiteSpace(localModelName) ? "qwen2.5:7b" : localModelName);
        break;

    case "OpenAICompatible":
        brain
            .WithEnvironment("Twin__LocalModel__Provider", "OpenAICompatible")
            .WithEnvironment("Twin__LocalModel__Endpoint", builder.AddParameter("local-model-endpoint"))
            .WithEnvironment("Twin__LocalModel__Model", builder.AddParameter("local-model"));
        if (!string.IsNullOrWhiteSpace(builder.Configuration["Parameters:local-model-api-key"]))
        {
            brain.WithEnvironment("Twin__LocalModel__ApiKey", builder.AddParameter("local-model-api-key", secret: true));
        }

        break;

    case "Onnx":
        inference.WithEnvironment("Inference__Chat__ModelPath", builder.AddParameter("chat-model-path"));
        if (!string.IsNullOrWhiteSpace(localModelName))
        {
            inference.WithEnvironment("Inference__Chat__ModelName", localModelName);
        }

        if (!string.IsNullOrWhiteSpace(builder.Configuration["Parameters:chat-context-length"]))
        {
            inference.WithEnvironment("Inference__Chat__ContextLength", builder.AddParameter("chat-context-length"));
        }

        // The Inference service speaks the OpenAI protocol, so the Brain treats it as any compatible endpoint.
        brain
            .WithReference(inference)
            .WithEnvironment("Twin__LocalModel__Provider", "OpenAICompatible")
            .WithEnvironment("Twin__LocalModel__Endpoint", "https+http://inference/v1")
            .WithEnvironment("Twin__LocalModel__Model", string.IsNullOrWhiteSpace(localModelName) ? "local-chat" : localModelName)
            .WithEnvironment("Twin__LocalModel__ApiKey", apiKey);
        break;

    default:
        throw new InvalidOperationException($"Parameters:local-model-provider must be None, Ollama, OpenAICompatible or Onnx, not '{localModelProvider}'.");
}

// Telegram channel (long polling: no inbound port). Token from @BotFather; chat ids comma-separated.
var telegramToken = builder.AddParameter("telegram-bot-token", secret: true);
var telegramChats = builder.AddParameter("telegram-allowed-chat-ids");

builder.AddDotnetProject("telegram", "../Channels/Twin.Telegram/Twin.Telegram.csproj")
    .WithReference(brain)
    .WaitFor(brain)
    .WithEnvironment("Telegram__BotToken", telegramToken)
    .WithEnvironment("Telegram__AllowedChatIds", telegramChats)
    .WithEnvironment("Telegram__BrainApiKey", apiKey);

builder.Build().Run();
