using System.Text.Json.Serialization;

namespace ClipboardTranslator.Translation;

public enum TermPartOfSpeech
{
    Other,
    Verb,
    Noun,
    Adjective,
}

public sealed record TranslationTerm(
    string Source,
    string Target,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TermPartOfSpeech? Pos = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SourceOccurrence = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TargetOccurrence = null)
{
    internal static IReadOnlyList<TranslationTerm> Validate(
        IEnumerable<TranslationTerm> candidates, string source, string target) =>
        Match(candidates, source, target).Select(match => match.Term).ToArray();

    internal static IReadOnlyList<TermMatch> Match(
        IEnumerable<TranslationTerm> candidates, string source, string target)
    {
        var matches = new List<TermMatch>();
        var occupiedSource = new bool[source.Length];
        var occupiedTarget = new bool[target.Length];
        foreach (var term in candidates)
        {
            if (term is null || !IsValid(term.Source) || !IsValid(term.Target))
                continue;
            // Legacy history paired all occurrences and did not record an index or part of speech.
            bool legacy = term.Pos is null && term.SourceOccurrence is null && term.TargetOccurrence is null;
            var sourceSpans = FindMatches(source, term.Source, term.SourceOccurrence, legacy, occupiedSource);
            if (sourceSpans.Count == 0)
                continue;
            var targetSpans = FindMatches(target, term.Target, term.TargetOccurrence, legacy, occupiedTarget);
            if (targetSpans.Count == 0)
                continue;

            matches.Add(new TermMatch(term, sourceSpans, targetSpans));
            foreach (var span in sourceSpans)
                occupiedSource.AsSpan(span).Fill(true);
            foreach (var span in targetSpans)
                occupiedTarget.AsSpan(span).Fill(true);
        }
        return matches;
    }

    private static bool IsValid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    private static List<Range> FindMatches(
        string text, string term, int? occurrence, bool legacy, bool[] occupied)
    {
        var matches = new List<Range>();
        int start = 0;
        int seen = 0;
        while (start < text.Length)
        {
            int index = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                break;
            int end = index + term.Length;
            bool insideWord = (index > 0 && IsLatinWordChar(term[0]) && IsLatinWordChar(text[index - 1])) ||
                (end < text.Length && IsLatinWordChar(term[^1]) && IsLatinWordChar(text[end]));
            start = insideWord ? index + 1 : end;
            if (insideWord)
                continue;

            Range span = index..end;
            bool available = !occupied.AsSpan(span).Contains(true);
            seen++;
            if (occurrence is int requested)
            {
                if (seen == requested)
                    return available ? [span] : [];
                continue;
            }

            if (!legacy && seen > 1)
                return []; // A repeated term could represent different senses or parts of speech.
            if (available)
                matches.Add(span);
        }
        return matches;
    }

    private static bool IsLatinWordChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c == '_' || (c is >= '\u00C0' and <= '\u024F' && char.IsLetter(c));

    internal sealed record TermMatch(TranslationTerm Term, List<Range> Source, List<Range> Target);
}
