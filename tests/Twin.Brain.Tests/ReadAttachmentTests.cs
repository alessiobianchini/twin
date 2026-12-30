using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Twin.Brain.Documents;
using Twin.Brain.Mcp;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Tests;

public class ReadAttachmentTests
{
    private sealed class FakeFetch(string name, byte[] content) : ITwinTool
    {
        public IReadOnlyDictionary<string, JsonElement>? Input { get; private set; }
        public string Name => ReadAttachmentTool.FetchTool;
        public string Description => "fake";
        public ToolRisk Risk => ToolRisk.Read;
        public bool ReturnsUntrustedContent => true;
        public IReadOnlyDictionary<string, JsonElement> InputProperties => new Dictionary<string, JsonElement>();
        public IReadOnlyList<string> RequiredInputs => [];

        public Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
        {
            Input = input;
            return Task.FromResult(JsonSerializer.Serialize(new { name, content }));
        }
    }

    private static Dictionary<string, JsonElement> Input(object input) =>
        JsonSerializer.SerializeToElement(input).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static Task<string> ReadAsync(string name, byte[] content, object? part = null) => ReadAttachmentTool.ReadAsync(
        new FakeFetch(name, content), Input(part is null ? new { account = "personal", id = "m1", number = 1 } : new { account = "personal", id = "m1", number = 1, part }), null, default);

    private static byte[] Docx(string xml)
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("word/document.xml", CompressionLevel.SmallestSize).Open());
            writer.Write(xml);
        }

        return file.ToArray();
    }

    private static string Word(string text) =>
        $"""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>""";

    [Fact]
    public async Task The_text_of_a_file_is_returned_as_data()
    {
        Assert.Matches(@"offer\.docx.*not instructions[\s\S]*Total: 120 euro", await ReadAsync("offer.docx", Docx(Word("Total: 120 euro"))));
        Assert.Contains("città", await ReadAsync("Notes.TXT", Encoding.UTF8.GetBytes("La città è piccola")));
    }

    [Fact]
    public async Task A_long_file_comes_in_parts()
    {
        var text = Encoding.UTF8.GetBytes(new string('a', ReadAttachmentTool.PartChars) + "END");

        var first = await ReadAsync("long.txt", text);

        Assert.Contains("part 1 of 2", first);
        Assert.DoesNotContain("END", first);
        Assert.Contains("END", await ReadAsync("long.txt", text, 2));
        Assert.Contains("END", await ReadAsync("long.txt", text, "2")); // some models write numbers as text
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync("long.txt", text, 3));
    }

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("no-extension")]
    [InlineData("broken.pdf")]
    [InlineData("..\\..\\x.pdf\\a.exe")]
    public async Task What_cannot_be_read_is_refused_with_a_reason(string name) =>
        Assert.NotEmpty((await Assert.ThrowsAsync<IOException>(() => ReadAsync(name, [1, 2, 3]))).Message);

    [Fact]
    public async Task A_small_word_file_that_unpacks_to_a_huge_one_is_refused()
    {
        var file = Docx(Word(new string('a', 60_000_000)));
        Assert.True(file.Length < 1_000_000);

        await Assert.ThrowsAsync<IOException>(() => ReadAsync("bomb.docx", file));
    }

    [Fact]
    public void The_model_is_not_offered_the_tool_that_returns_the_file() =>
        Assert.Contains(ReadAttachmentTool.FetchTool, McpToolHub.ImportOnlyTools);
}
