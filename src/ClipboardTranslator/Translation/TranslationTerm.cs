namespace ClipboardTranslator.Translation;

public sealed record TranslationTerm(string Source, string Target)
{
    internal const int MaxPairs = 8;
    internal const int MaxTermLength = 96;

    internal static IReadOnlyList<TranslationTerm> Validate(
        IEnumerable<TranslationTerm> candidates, string source, string target) =>
        Match(candidates, source, target).Select(match => match.Term).ToArray();

    internal static IReadOnlyList<TermMatch> Match(
        IEnumerable<TranslationTerm> candidates, string source, string target)
    {
        var matches = new List<TermMatch>();
        var occupiedSource = new List<Range>();
        var occupiedTarget = new List<Range>();
        foreach (var term in candidates.Take(32))
        {
            if (term is null || !IsValid(term.Source) || !IsValid(term.Target))
                continue;
            var sourceSpans = FindMatches(source, term.Source, occupiedSource);
            if (sourceSpans.Count == 0)
                continue;
            var targetSpans = FindMatches(target, term.Target, occupiedTarget);
            if (targetSpans.Count == 0)
                continue;

            matches.Add(new TermMatch(term, sourceSpans, targetSpans));
            occupiedSource.AddRange(sourceSpans);
            occupiedTarget.AddRange(targetSpans);
            if (matches.Count == MaxPairs)
                break;
        }
        return matches;
    }

    private static bool IsValid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= MaxTermLength && !value.Any(char.IsControl);

    private static List<Range> FindMatches(string text, string term, List<Range> occupied)
    {
        var matches = new List<Range>();
        int start = 0;
        while (start < text.Length && matches.Count < 48)
        {
            int index = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                break;
            int end = index + term.Length;
            bool insideWord = (index > 0 && IsLatinWordChar(term[0]) && IsLatinWordChar(text[index - 1])) ||
                (end < text.Length && IsLatinWordChar(term[^1]) && IsLatinWordChar(text[end]));
            if (!insideWord && !occupied.Any(span => span.Start.Value < end && index < span.End.Value))
            {
                matches.Add(index..end);
                start = end;
            }
            else
            {
                start = index + 1;
            }
        }
        return matches;
    }

    private static bool IsLatinWordChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c == '_' || (c is >= '\u00C0' and <= '\u024F' && char.IsLetter(c));

    internal sealed record TermMatch(TranslationTerm Term, List<Range> Source, List<Range> Target);
}
