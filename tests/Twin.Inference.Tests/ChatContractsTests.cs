using System.Text.Json;
using Twin.Inference.Chat;

namespace Twin.Inference.Tests;

public class ChatRequestReaderTests
{
    private static bool Read(string json, out ChatRequest request, out string error, int cap = 1024) =>
        ChatRequestReader.TryRead(JsonDocument.Parse(json).RootElement, cap, out request, out error);

    [Fact]
    public void Reads_messages_with_string_content()
    {
        Assert.True(Read("""{"messages":[{"role":"system","content":"Be brief."},{"role":"user","content":"Ciao"}]}""", out var request, out _));

        Assert.Equal([new ChatMessage("system", "Be brief."), new ChatMessage("user", "Ciao")], request.Messages);
    }

    [Fact]
    public void Joins_text_parts_of_array_content()
    {
        Assert.True(Read("""{"messages":[{"role":"user","content":[{"type":"text","text":"Uno"},{"type":"text","text":"Due"}]}]}""", out var request, out _));

        Assert.Equal("Uno\nDue", request.Messages[0].Content);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"messages":[]}""")]
    [InlineData("""{"messages":"hi"}""")]
    [InlineData("""{"messages":[{"role":"user"}]}""")]
    [InlineData("""{"messages":[{"role":"tool","content":"x"}]}""")]
    [InlineData("""{"messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"x"}}]}]}""")]
    public void Rejects_malformed_or_unsupported_messages(string json)
    {
        Assert.False(Read(json, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Theory]
    [InlineData("""{"messages":[{"role":"user","content":"x"}],"tools":[{"type":"function"}]}""")]
    [InlineData("""{"messages":[{"role":"user","content":"x"}],"functions":[]}""")]
    [InlineData("""{"messages":[{"role":"user","content":"x"}],"tool_choice":"auto"}""")]
    [InlineData("""{"messages":[{"role":"user","content":"x"}],"stream":true}""")]
    public void Rejects_tools_and_streaming(string json)
    {
        Assert.False(Read(json, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Null_tools_and_stream_false_are_accepted() =>
        Assert.True(Read("""{"messages":[{"role":"user","content":"x"}],"tools":null,"stream":false}""", out _, out _));

    [Fact]
    public void Max_tokens_defaults_to_the_cap_and_never_exceeds_it()
    {
        Assert.True(Read("""{"messages":[{"role":"user","content":"x"}]}""", out var none, out _, cap: 300));
        Assert.True(Read("""{"messages":[{"role":"user","content":"x"}],"max_tokens":50}""", out var small, out _, cap: 300));
        Assert.True(Read("""{"messages":[{"role":"user","content":"x"}],"max_completion_tokens":9000}""", out var big, out _, cap: 300));

        Assert.Equal(300, none.MaxTokens);
        Assert.Equal(50, small.MaxTokens);
        Assert.Equal(300, big.MaxTokens);
    }

    [Theory]
    [InlineData("""{"messages":[{"role":"user","content":"x"}],"max_tokens":0}""")]
    [InlineData("""{"messages":[{"role":"user","content":"x"}],"max_tokens":"ten"}""")]
    [InlineData("""{"messages":[{"role":"user","content":"x"}],"temperature":3}""")]
    [InlineData("""{"messages":[{"role":"user","content":"x"}],"temperature":-0.1}""")]
    public void Rejects_out_of_range_numbers(string json) =>
        Assert.False(Read(json, out _, out _));

    [Fact]
    public void Temperature_is_optional()
    {
        Assert.True(Read("""{"messages":[{"role":"user","content":"x"}],"temperature":0.2}""", out var with, out _));
        Assert.True(Read("""{"messages":[{"role":"user","content":"x"}]}""", out var without, out _));

        Assert.Equal(0.2f, with.Temperature);
        Assert.Null(without.Temperature);
    }
}

public class ChatResponseWriterTests
{
    [Fact]
    public void Writes_an_openai_chat_completion()
    {
        var json = JsonSerializer.SerializeToElement(
            ChatResponseWriter.Write("phi-4-mini", new ChatResult("Ciao!", "stop", 12, 3), "chatcmpl-1", 1700000000));

        Assert.Equal("chat.completion", json.GetProperty("object").GetString());
        Assert.Equal("chatcmpl-1", json.GetProperty("id").GetString());
        Assert.Equal(1700000000, json.GetProperty("created").GetInt64());
        Assert.Equal("phi-4-mini", json.GetProperty("model").GetString());

        var choice = json.GetProperty("choices")[0];
        Assert.Equal(0, choice.GetProperty("index").GetInt32());
        Assert.Equal("assistant", choice.GetProperty("message").GetProperty("role").GetString());
        Assert.Equal("Ciao!", choice.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal("stop", choice.GetProperty("finish_reason").GetString());

        var usage = json.GetProperty("usage");
        Assert.Equal(12, usage.GetProperty("prompt_tokens").GetInt32());
        Assert.Equal(3, usage.GetProperty("completion_tokens").GetInt32());
        Assert.Equal(15, usage.GetProperty("total_tokens").GetInt32());
    }
}
