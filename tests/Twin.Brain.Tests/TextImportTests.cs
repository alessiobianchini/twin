using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class TextChunkerTests
{
    [Fact]
    public void Paragraphs_are_kept_together_up_to_the_limit()
    {
        var chunks = TextChunker.Split("Prima riga.\n\nSeconda riga.\n\nTerza riga.", 200);

        Assert.Equal(["Prima riga.\n\nSeconda riga.\n\nTerza riga."], chunks);
    }

    [Fact]
    public void A_full_chunk_starts_a_new_one_at_a_paragraph_break()
    {
        var a = new string('a', 60) + ".";
        var b = new string('b', 60) + ".";

        var chunks = TextChunker.Split($"{a}\n\n{b}", 100);

        Assert.Equal([a, b], chunks);
    }

    [Fact]
    public void A_long_paragraph_is_cut_at_sentence_ends_and_no_piece_exceeds_the_limit()
    {
        var text = string.Join(' ', Enumerable.Range(0, 60).Select(i => $"Questa è la frase numero {i}."));

        var chunks = TextChunker.Split(text, 200);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Length <= 200));
        Assert.All(chunks, c => Assert.EndsWith(".", c));
        Assert.Equal(text.Replace(" ", ""), string.Concat(chunks).Replace(" ", ""));
    }

    [Fact]
    public void A_word_longer_than_the_limit_is_cut_hard() =>
        Assert.All(TextChunker.Split(new string('x', 450), 200), c => Assert.True(c.Length <= 200));

    [Theory]
    [InlineData("")]
    [InlineData("  \n\n \t ")]
    public void Blank_text_gives_no_chunks(string text) => Assert.Empty(TextChunker.Split(text));

    [Fact]
    public void Windows_line_breaks_split_paragraphs_too()
    {
        var chunks = TextChunker.Split("Uno.\r\n\r\nDue.", 5);

        Assert.Equal(["Uno.", "Due."], chunks);
    }

    [Fact]
    public void A_job_lost_in_a_restart_reports_interrupted_with_what_was_proposed()
    {
        var progress = ImportProgressTracker.AfterRestart(7);

        Assert.Equal(ImportState.Interrupted, progress.State);
        Assert.Equal(7, progress.Added);
        Assert.Contains("restarted", progress.Error);
    }
}
