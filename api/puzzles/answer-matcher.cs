using System.Text.RegularExpressions;

namespace GravirGlyph.Api.Puzzles;

public sealed record WordFeedback(string Word, string Status);

public sealed record AnswerEvaluation(bool Solved, IReadOnlyList<WordFeedback> Words, int TargetWordCount);

public static partial class AnswerMatcher
{
    private static readonly Dictionary<string, string> Contractions = new(StringComparer.Ordinal)
    {
        ["can't"] = "cannot",
        ["won't"] = "will not",
        ["don't"] = "do not",
        ["doesn't"] = "does not",
        ["didn't"] = "did not",
        ["isn't"] = "is not",
        ["aren't"] = "are not",
        ["wasn't"] = "was not",
        ["weren't"] = "were not",
        ["it's"] = "it is",
        ["that's"] = "that is",
        ["what's"] = "what is",
        ["there's"] = "there is",
        ["let's"] = "let us",
        ["i'm"] = "i am",
        ["you're"] = "you are",
        ["we're"] = "we are",
        ["they're"] = "they are",
        ["i'll"] = "i will",
        ["you'll"] = "you will",
        ["i've"] = "i have",
        ["you've"] = "you have",
    };

    [GeneratedRegex(@"[^\p{L}\p{N}'\s]+")]
    private static partial Regex StripPunctuation();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpace();

    public static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var lowered = input.Trim().ToLowerInvariant().Replace('\u2019', '\'');
        var cleaned = StripPunctuation().Replace(lowered, " ");
        var tokens = MultiSpace().Split(cleaned.Trim());

        var expanded = new List<string>(tokens.Length);
        foreach (var token in tokens)
        {
            if (string.IsNullOrEmpty(token)) continue;
            if (Contractions.TryGetValue(token, out var full))
                expanded.AddRange(full.Split(' '));
            else
                expanded.Add(token.Replace("'", ""));
        }

        return string.Join(' ', expanded);
    }

    public static AnswerEvaluation Evaluate(string guessText, string canonicalAnswer, IReadOnlyList<string> accepted)
    {
        var targetWords = Normalize(canonicalAnswer).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var normGuess = Normalize(guessText);
        if (string.IsNullOrEmpty(normGuess))
            return new AnswerEvaluation(false, [], targetWords.Length);

        var guessWords = normGuess.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var acceptedSet = accepted
            .Append(canonicalAnswer)
            .Select(Normalize)
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (acceptedSet.Contains(normGuess, StringComparer.Ordinal))
        {
            return new AnswerEvaluation(
                true,
                guessWords.Select(w => new WordFeedback(w, "exact")).ToList(),
                targetWords.Length
            );
        }

        var statuses = new string[guessWords.Length];
        var remaining = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var i = 0; i < targetWords.Length; i++)
        {
            if (i < guessWords.Length && guessWords[i] == targetWords[i])
            {
                statuses[i] = "exact";
            }
            else
            {
                remaining[targetWords[i]] = remaining.GetValueOrDefault(targetWords[i]) + 1;
            }
        }

        for (var i = 0; i < guessWords.Length; i++)
        {
            if (statuses[i] is not null) continue;
            if (remaining.TryGetValue(guessWords[i], out var count) && count > 0)
            {
                statuses[i] = "present";
                remaining[guessWords[i]] = count - 1;
            }
            else
            {
                statuses[i] = "absent";
            }
        }

        var feedback = guessWords
            .Select((w, i) => new WordFeedback(w, statuses[i]))
            .ToList();

        return new AnswerEvaluation(false, feedback, targetWords.Length);
    }
}
