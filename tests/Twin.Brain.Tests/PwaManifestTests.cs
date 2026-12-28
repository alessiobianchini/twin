using System.Text.Json;

namespace Twin.Brain.Tests;

/// <summary>Chrome installs the app only when the manifest names real icons, among them a 192 and a 512 pixel PNG.</summary>
public class PwaManifestTests
{
    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Twin.Brain", "wwwroot");
            if (Directory.Exists(candidate)) return candidate;
        }

        throw new DirectoryNotFoundException("src/Twin.Brain/wwwroot not found above " + AppContext.BaseDirectory);
    }

    private static List<JsonElement> Icons() =>
        [.. JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "manifest.webmanifest"))).RootElement.GetProperty("icons").EnumerateArray().Select(i => i.Clone())];

    [Fact]
    public void Every_icon_of_the_manifest_is_a_file_of_the_app() =>
        Assert.All(Icons(), i => Assert.True(File.Exists(Path.Combine(Root(), i.GetProperty("src").GetString()!.TrimStart('/'))), i.GetProperty("src").GetString()));

    [Theory]
    [InlineData("192x192")]
    [InlineData("512x512")]
    public void The_manifest_has_a_png_of_the_size_browsers_ask_for(string size) =>
        Assert.Contains(Icons(), i => i.GetProperty("sizes").GetString() == size && i.GetProperty("type").GetString() == "image/png");

    [Theory]
    [InlineData("icon-192.png", 192)]
    [InlineData("icon-512.png", 512)]
    public void The_png_files_really_have_that_size(string file, int size)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Root(), file));

        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], bytes[..4]);
        Assert.Equal(size, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)));
        Assert.Equal(size, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4)));
    }
}
