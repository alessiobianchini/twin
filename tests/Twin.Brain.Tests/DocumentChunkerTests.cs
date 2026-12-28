using Twin.Brain.Documents;

namespace Twin.Brain.Tests;

public class DocumentChunkerTests
{
    [Fact]
    public void Chunks_carry_the_heading_path_they_sit_under()
    {
        var chunks = DocumentChunker.Split("# Contract\n\nIntro text.\n\n## Termination\n\nNotice is 30 days.\n\n## Payment\n\nNet 60.");

        Assert.Equal(["Contract", "Contract › Termination", "Contract › Payment"], chunks.Select(c => c.Section));
        Assert.Equal("Notice is 30 days.", chunks[1].Text);
    }

    [Fact]
    public void A_sibling_heading_replaces_the_previous_one_not_nests_under_it()
    {
        var chunks = DocumentChunker.Split("# A\n\n## B\n\nb text\n\n## C\n\nc text");

        Assert.Equal("A › C", chunks[^1].Section);
    }

    [Fact]
    public void Small_paragraphs_of_one_section_share_a_chunk()
    {
        var chunks = DocumentChunker.Split("one\n\ntwo\n\nthree");

        var chunk = Assert.Single(chunks);
        Assert.Equal("one\n\ntwo\n\nthree", chunk.Text);
    }

    [Fact]
    public void A_long_paragraph_is_cut_on_a_sentence_without_exceeding_the_limit()
    {
        var sentence = "This sentence is exactly fifty characters long, ok. ";
        var chunks = DocumentChunker.Split(string.Concat(Enumerable.Repeat(sentence, 60)), maxChars: 500);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 500));
        Assert.All(chunks, c => Assert.EndsWith("ok.", c.Text));
    }

    [Fact]
    public void A_word_longer_than_the_limit_is_still_cut()
    {
        var chunks = DocumentChunker.Split(new string('x', 2500), maxChars: 1000);

        Assert.Equal(3, chunks.Count);
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 1000));
    }

    [Fact]
    public void Hashes_that_are_not_headings_stay_text()
    {
        var chunks = DocumentChunker.Split("#hashtag is not a heading\n\n####### seven is not either");

        Assert.Equal("", Assert.Single(chunks).Section);
    }

    [Fact]
    public void Empty_text_gives_no_chunks() => Assert.Empty(DocumentChunker.Split("  \n\n "));
}
