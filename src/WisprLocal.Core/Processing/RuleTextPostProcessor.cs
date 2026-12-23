using System.Text.RegularExpressions;
using WisprLocal.Core.Interfaces;
using WisprLocal.Shared.Models;

namespace WisprLocal.Core.Processing;

public sealed partial class RuleTextPostProcessor : ITextPostProcessor
{
    public Task<string> ProcessAsync(
        string rawText,
        PostProcessOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(rawText))
        {
            return Task.FromResult(string.Empty);
        }

        var result = rawText;

        if (options.ExpandSnippets && options.Snippets.Count > 0)
        {
            foreach (var snippet in options.Snippets)
            {
                if (string.IsNullOrWhiteSpace(snippet.TriggerPhrase))
                {
                    continue;
                }

                var pattern = $@"\b{Regex.Escape(snippet.TriggerPhrase)}\b";
                result = Regex.Replace(result, pattern, snippet.Expansion, RegexOptions.IgnoreCase);
            }
        }

        if (options.RemoveFillerWords)
        {
            result = FillerWordsRegex().Replace(result, " ");
            result = LeadingPunctuationSpaceRegex().Replace(result, "$1");
            result = OrphanCommaRegex().Replace(result, ",");
        }

        if (options.ApplyDictionary && options.Dictionary.Count > 0)
        {
            foreach (var entry in options.Dictionary)
            {
                if (string.IsNullOrWhiteSpace(entry.SpokenForm))
                {
                    continue;
                }

                var pattern = $@"\b{Regex.Escape(entry.SpokenForm)}\b";
                result = Regex.Replace(result, pattern, entry.PreferredForm, RegexOptions.IgnoreCase);
            }
        }

        if (options.NormalizeWhitespace)
        {
            result = MultipleSpacesRegex().Replace(result, " ").Trim();
            result = TrimLeadingPunctuationRegex().Replace(result, string.Empty).Trim();
        }

        if (result.Length > 0 && char.IsLower(result[0]))
        {
            result = char.ToUpperInvariant(result[0]) + result[1..];
        }

        return Task.FromResult(result);
    }

    [GeneratedRegex(@"\b(um+|uh+|er+|ah+|hmm+)\b,?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FillerWordsRegex();

    [GeneratedRegex(@"\s+([,.!?;:])", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingPunctuationSpaceRegex();

    [GeneratedRegex(@",{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex OrphanCommaRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultipleSpacesRegex();

    [GeneratedRegex(@"^[,;:\s]+", RegexOptions.CultureInvariant)]
    private static partial Regex TrimLeadingPunctuationRegex();
}
