using System.Text.RegularExpressions;

namespace Rag.Ingestion;

public class MarkdownChunker
{
    // ^ start, (#{1,6}) level, \s+ space, (.+?) title, \s*$ trailing spaces
    private static readonly Regex HeadingRegex = new(@"^(#{1,6})\s+(.+?)\s*$");

    // Sections longer than this are split at blank lines (paragraph/table boundaries).
    private const int MaxChunkChars = 2000;

    // One chunk per heading section. Section = heading path, e.g. "Verification Tiers > Tier 1: Basic Verification",
    // so a chunk under a ### still says which ## it belongs to.
    public List<Chunk> Split(string source, string markdown)
    {
        var chunks = new List<Chunk>();
        var headings = new List<(int Level, string Title)>(); // current path from # down to the deepest heading
        var body = new List<string>();

        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r'); // Windows line endings
            if (TryParseHeading(line, out var level, out var title))
            {
                Flush(); // the text collected so far belongs to the previous heading

                headings.RemoveAll(h => h.Level >= level); // a ## closes any open ## or ###
                headings.Add((level, title));
            }
            else
            {
                body.Add(line);
            }
        }
        Flush(); // last section

        return chunks;

        void Flush()
        {
            var text = string.Join('\n', body).Trim();
            body.Clear();
            if (text.Length == 0)
                return; // e.g. "## Verification Tiers" directly followed by "### Tier 0"

            // Skip the H1 in the path when there are deeper headings: the document name already says it.
            var path = headings.Count > 1 ? headings.Skip(1) : headings;
            var section = headings.Count == 0 ? "(intro)" : string.Join(" > ", path.Select(h => h.Title));

            foreach (var piece in SplitLong(text))
                chunks.Add(new Chunk(source, section, piece));
        }
    }

    // Packs paragraphs (blank-line separated) into pieces of at most MaxChunkChars.
    // A single paragraph longer than the limit is kept whole rather than cut mid-sentence or mid-table.
    private static IEnumerable<string> SplitLong(string text)
    {
        if (text.Length <= MaxChunkChars)
        {
            yield return text;
            yield break;
        }

        var current = "";
        foreach (var paragraph in Regex.Split(text, @"\n\s*\n"))
        {
            if (current.Length > 0 && current.Length + paragraph.Length + 2 > MaxChunkChars)
            {
                yield return current;
                current = "";
            }
            current = current.Length == 0 ? paragraph : current + "\n\n" + paragraph;
        }
        if (current.Length > 0)
            yield return current;
    }

    private static bool TryParseHeading(string line, out int level, out string title)
    {
        var match = HeadingRegex.Match(line);
        if (match.Success)
        {
            level = match.Groups[1].Length; // number of #
            title = match.Groups[2].Value;
            return true;
        }

        level = 0;
        title = string.Empty;
        return false;
    }
}
