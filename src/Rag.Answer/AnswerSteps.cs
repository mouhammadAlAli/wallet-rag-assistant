using System.Text;
using Microsoft.Extensions.AI;
using System.Text.RegularExpressions;

namespace Rag.Answer;

public record RetrievedChunk(string Source, string Section, string Content, double Distance);

// The three steps of the answer stage. Everything else in the project is ready.
// Write each TODO yourself, one at a time, and run after each one.
public static class AnswerSteps
{
    public const string IDontKnow = "ما بعرف";

    // ---- TODO 1: similarity gate ----
    // Return only the chunks whose Distance is <= maxDistance.
    // Remember: Distance comes from <=>, so smaller = closer.
    public static List<RetrievedChunk> ApplyGate(List<RetrievedChunk> retrieved, double maxDistance)
    {
        return retrieved.Where(chunk => chunk.Distance <= maxDistance).ToList();
    }

    // ---- TODO 2: build the prompt ----
    // Return two messages: ChatRole.System and ChatRole.User.
    // System: answer ONLY from the sources, cite every fact like [1],
    //         and if the answer is not in the sources reply exactly with IDontKnow.
    // User:   the sources numbered from 1, each as "[n] Source / Section" then its Content,
    //         then the question at the end.
    public static List<ChatMessage> BuildMessages(string question, List<RetrievedChunk> sources)
    {
        var system = $"""
            You are a support assistant for PocketNest Wallet.
            Answer ONLY from the numbered sources below. Do not use outside knowledge.
            Cite every fact with its source number, like [1].
            Every answer MUST end with at least one citation. Example: "The fee is 1.00 PNC [2]."
            If the answer is not in the sources, reply exactly: {IDontKnow}
            Answer in the same language as the question.
            """;

        var user = new StringBuilder();
        for (int i = 0; i < sources.Count; i++)
        {
            user.AppendLine($"[{i + 1}] {sources[i].Source} / {sources[i].Section}");
            user.AppendLine(sources[i].Content);
            user.AppendLine();
        }
        user.AppendLine($"Question: {question}");

        return [new ChatMessage(ChatRole.System, system),
                new ChatMessage(ChatRole.User, user.ToString())];
    }

    // ---- TODO 3: reject invented sources ----
    // An answer that is exactly IDontKnow is valid.
    // Any other answer is valid only if it has at least one [n],
    // and every n is between 1 and sourceCount.
    // Hint: Regex.Matches(answer, @"\[(\d+)\]")
    public static bool CitationsAreValid(string answer, int sourceCount)
    {
        if (answer == IDontKnow)
        {
            return true;
        }

        var matches = Regex.Matches(answer, @"\[(\d+)\]");
        if (matches.Count == 0)
        {
            return false;
        }

        foreach (Match match in matches)
        {
            if (!int.TryParse(match.Groups[1].Value, out int citation))
            {
                return false;
            }

            if (citation < 1 || citation > sourceCount)
            {
                return false;
            }
        }

        return true ;
    }
}
