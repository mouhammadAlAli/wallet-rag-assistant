using System.Text.RegularExpressions;

namespace Rag.Ingestion;

public class MarkdownChunker
{
    // ^ start, (#{1,6}) level, \s+ space, (.+?) title, \s*$ trailing spaces
    private static readonly Regex HeadingRegex = new(@"^(#{1,6})\s+(.+?)\s*$");

    public List<Chunk> Split(string source, string markdown)
    {
        var lines = markdown.Split('\n');

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r'); // Windows line endings
            if (TryParseHeading(line, out var level, out var title))
                Console.WriteLine($"  {level} {title}"); // temporary check for 4.3
        }

        return [];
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
