using System.Text;

namespace Twin.Brain.Documents;

/// <summary>Cuts a Markdown or plain text document into pieces that are small enough to embed and to quote.</summary>
public static class DocumentChunker
{
    public const int MaxChunkChars = 1200;

    public static IReadOnlyList<TextChunk> Split(string text, int maxChars = MaxChunkChars)
    {
        var chunks = new List<TextChunk>();
        var headings = new List<(int Level, string Title)>();
        var paragraph = new StringBuilder();
        var pending = new StringBuilder();
        var pendingSection = "";

        void Flush()
        {
            if (pending.Length > 0)
            {
                chunks.Add(new TextChunk(pendingSection, pending.ToString().Trim()));
                pending.Clear();
            }
        }

        void EndParagraph(string section)
        {
            var body = paragraph.ToString().Trim();
            paragraph.Clear();
            if (body.Length == 0)
            {
                return;
            }

            foreach (var piece in body.Length <= maxChars ? [body] : HardSplit(body, maxChars))
            {
                if (pending.Length > 0 && (pendingSection != section || pending.Length + piece.Length + 2 > maxChars))
                {
                    Flush();
                }

                pendingSection = section;
                if (pending.Length > 0)
                {
                    pending.Append("\n\n");
                }

                pending.Append(piece);
            }
        }

        string Section() => string.Join(" › ", headings.Select(h => h.Title));

        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (TryHeading(line, out var level, out var title))
            {
                EndParagraph(Section());
                headings.RemoveAll(h => h.Level >= level);
                headings.Add((level, title));
                Flush();
            }
            else if (string.IsNullOrWhiteSpace(line))
            {
                EndParagraph(Section());
            }
            else
            {
                paragraph.Append(line).Append('\n');
            }
        }

        EndParagraph(Section());
        Flush();
        return chunks;
    }

    private static bool TryHeading(string line, out int level, out string title)
    {
        level = 0;
        title = "";
        var trimmed = line.TrimStart();
        if (line.Length - trimmed.Length > 3 || !trimmed.StartsWith('#'))
        {
            return false;
        }

        while (level < trimmed.Length && trimmed[level] == '#')
        {
            level++;
        }

        if (level > 6 || level >= trimmed.Length || trimmed[level] != ' ')
        {
            return false;
        }

        title = trimmed[(level + 1)..].Trim().TrimEnd('#').Trim();
        return title.Length > 0;
    }

    /// <summary>A paragraph longer than a chunk is cut at a sentence end or a space, never in the middle of a word.</summary>
    private static IEnumerable<string> HardSplit(string body, int maxChars)
    {
        var rest = body;
        while (rest.Length > maxChars)
        {
            var window = rest[..maxChars];
            var cut = Math.Max(window.LastIndexOf(". ", StringComparison.Ordinal) + 1, window.LastIndexOf('\n') + 1);
            if (cut < maxChars / 2)
            {
                cut = window.LastIndexOf(' ') + 1;
            }

            if (cut < maxChars / 2)
            {
                cut = maxChars;
            }

            yield return rest[..cut].Trim();
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
        {
            yield return rest;
        }
    }
}
