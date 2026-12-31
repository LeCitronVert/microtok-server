namespace Microtok.Core;

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Checks what players write before it's published. Ported from Slotrunner's server, word list included.
/// Only for publishing: a longer word list must never make the microgames already on a device unreadable.
/// </summary>
public sealed partial class TextPolicy
{
    /// <summary>With the word list that comes with the game.</summary>
    public static TextPolicy Default { get; } = new();

    readonly HashSet<string> _words = [];
    readonly List<string> _prefixes = [];

    /// <param name="extraList">Another word list to add, if the file exists.</param>
    public TextPolicy(string? extraList = null)
    {
        using var stream = typeof(TextPolicy).Assembly.GetManifestResourceStream("blocklist.txt")!;
        using var reader = new StreamReader(stream);
        Add(reader.ReadToEnd());
        if (File.Exists(extraList)) Add(File.ReadAllText(extraList));
    }

    void Add(string list)
    {
        foreach (string line in list.Split('\n'))
        {
            string word = Simplify(line.Split('#')[0].Trim());
            // Very short prefixes would match everything.
            if (word.EndsWith('*') && word.Length > 3) _prefixes.Add(word.TrimEnd('*'));
            else if (word != "") _words.Add(word);
        }
    }

    /// <summary>Throws <see cref="InvalidPackageException"/> when a text can't be published.</summary>
    public void Check(MicrogameManifest manifest)
    {
        Check("title", manifest.Title);
        Check("author", manifest.Author);
        Check("description", manifest.Description);
    }

    void Check(string field, string text)
    {
        if (Link().IsMatch(text)) throw new InvalidPackageException($"The {field} can't contain web or e-mail addresses.");
        // Which word isn't said: the message would repeat it.
        if (!IsClean(text)) throw new InvalidPackageException($"The {field} contains a word that isn't allowed.");
    }

    public bool IsClean(string text) => !Candidates(text).Any(word => _words.Contains(word) || _prefixes.Any(p => word.StartsWith(p, StringComparison.Ordinal)));

    /// <summary>Every word the way people read it: as is, with digits and symbols as letters, spelled out l.i.k.e t.h.i.s, with repeeeats removed.</summary>
    static IEnumerable<string> Candidates(string text)
    {
        string simple = Simplify(text);
        // Only next to a letter: "455 points" is a number, not a word.
        string leet = HasLetter().Replace(simple, m => FromLeet(m.Value));
        foreach (string variant in new[] { simple, leet }.Distinct())
        {
            foreach (string v in new[] { variant, BetweenSingleLetters().Replace(variant, "") }.Distinct())
            {
                foreach (Match match in Word().Matches(v))
                {
                    string word = match.Value;
                    yield return word;
                    yield return Repeated().Replace(word, "$1");
                    yield return RepeatedTwice().Replace(word, "$1$1");
                    yield return RepeatedTwice().Replace(word, "$1");
                }
            }
        }
    }

    /// <summary>Lowercase, without accents or invisible characters, fancy letters as plain ones.</summary>
    static string Simplify(string text)
    {
        var simple = new StringBuilder();
        foreach (char c in text.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)) simple.Append(char.ToLowerInvariant(c));
        }
        return simple.ToString();
    }

    static string FromLeet(string text) => string.Create(text.Length, text, static (result, source) =>
    {
        const string from = "0134578@$!€|", to = "oieastbasiel";
        for (int i = 0; i < source.Length; i++)
        {
            int index = from.IndexOf(source[i]);
            result[i] = index < 0 ? source[i] : to[index];
        }
    });

    [GeneratedRegex(@"(?:https?|www\.|://)|\b[\w-]+\.(?:com|net|org|gg|io|ru|xyz|me|tv|link|app|shop|site|online|fr|br|de|co|info|top)\b|[\w.+-]+@[\w-]+\.\w", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Link();
    [GeneratedRegex(@"(?<=\b\p{L})[^\p{L}]+(?=\p{L}\b)")]
    private static partial Regex BetweenSingleLetters();
    [GeneratedRegex(@"\S*\p{L}\S*")]
    private static partial Regex HasLetter();
    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Word();
    [GeneratedRegex(@"(\p{L})\1+")]
    private static partial Regex Repeated();
    [GeneratedRegex(@"(\p{L})\1{2,}")]
    private static partial Regex RepeatedTwice();
}
