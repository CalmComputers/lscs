namespace Lightspeed.Organizer;

/// <summary>
/// Spelling tolerance for the parser: a word not in the vocabulary is
/// corrected to one that is, never to English in general. Two keys
/// find a correction. Edit distance (Damerau-Levenshtein, where
/// swapping two neighbouring letters is one edit) catches "tomorow"
/// and "priorety"; a phonetic key catches the spellings of someone
/// writing by ear, "chewsday" and "thirsday". The parser accepts a
/// correction only when the whole concept then parses, so a correction
/// cannot turn an ordinary phrase into a date (the knowledge base's
/// projects/organizer.md, section 6.3).
/// </summary>
internal sealed class Spelling
{
    private readonly HashSet<string> _exact;
    private readonly string[] _targets;
    private readonly string[] _targetKeys;
    private readonly Dictionary<string, string> _aliases;

    /// <param name="exact">Every word the grammar knows.</param>
    /// <param name="targets">The words a misspelling may be corrected
    /// to: full words, not abbreviations, so "mone" never becomes
    /// "mon".</param>
    /// <param name="aliases">Known forms neither key catches, mapped to
    /// the word they mean.</param>
    public Spelling(IEnumerable<string> exact, IEnumerable<string> targets,
        IReadOnlyDictionary<string, string> aliases)
    {
        _exact = new HashSet<string>(exact, StringComparer.Ordinal);
        _targets = targets.Distinct().ToArray();
        _targetKeys = _targets.Select(PhoneticKey).ToArray();
        _aliases = new Dictionary<string, string>(aliases, StringComparer.Ordinal);
    }

    public bool Knows(string word) => _exact.Contains(word);

    /// <summary>The vocabulary word <paramref name="word"/> stands for:
    /// itself when known, an alias, the unique closest target within
    /// the edit limit sharing its first letter, or the unique target
    /// sharing its phonetic key. Null when there is none, or more than
    /// one equally good.</summary>
    public string? Correct(string word)
    {
        if (_exact.Contains(word))
            return word;
        if (_aliases.TryGetValue(word, out var alias))
            return alias;
        var limit = EditLimit(word.Length);
        if (limit == 0)
            return null;

        string? best = null;
        var bestDistance = int.MaxValue;
        var bestShared = 0;
        var tied = false;
        foreach (var target in _targets)
        {
            // A misspelling nearly always keeps its first letter; the
            // ones that do not are the phonetic key's to catch. Without
            // this, "sigh" is a priority.
            if (target[0] != word[0] || Math.Abs(target.Length - word.Length) > limit)
                continue;
            var distance = Distance(word, target, limit);
            if (distance > limit)
                continue;
            // Equally distant targets are told apart by the letter pairs
            // they share: "wensday" is two edits from both "wednesday"
            // and "weekday", and shares four pairs with the first.
            var shared = SharedPairs(word, target);
            if (distance < bestDistance || (distance == bestDistance && shared > bestShared))
            {
                best = target;
                bestDistance = distance;
                bestShared = shared;
                tied = false;
            }
            else if (distance == bestDistance && shared == bestShared && target != best)
                tied = true;
        }
        if (best is not null)
            return tied ? null : best;

        var key = PhoneticKey(word);
        if (key.Length < 3)
            return null;
        string? phonetic = null;
        for (var i = 0; i < _targets.Length; i++)
        {
            if (_targetKeys[i] != key)
                continue;
            if (phonetic is not null && phonetic != _targets[i])
                return null;
            phonetic = _targets[i];
        }
        return phonetic;
    }

    /// <summary>How many of the first word's neighbouring letter pairs
    /// the second has.</summary>
    private static int SharedPairs(string a, string b)
    {
        var count = 0;
        for (var i = 0; i + 1 < a.Length; i++)
            if (b.Contains(a.AsSpan(i, 2), StringComparison.Ordinal))
                count++;
        return count;
    }

    /// <summary>How many edits a word of this length may be from its
    /// correction: none up to three letters ("mon" is never "man"),
    /// one up to six, two beyond.</summary>
    public static int EditLimit(int length) => length <= 3 ? 0 : length <= 6 ? 1 : 2;

    /// <summary>The optimal-string-alignment form of Damerau-Levenshtein
    /// distance: insertions, deletions, substitutions, and swaps of
    /// neighbouring letters each cost one. Stops early, returning
    /// something above <paramref name="limit"/>, once every path is
    /// past it.</summary>
    public static int Distance(string a, string b, int limit = int.MaxValue)
    {
        var n = a.Length;
        var m = b.Length;
        var previous2 = new int[m + 1];
        var previous = new int[m + 1];
        var current = new int[m + 1];
        for (var j = 0; j <= m; j++)
            previous[j] = j;
        for (var i = 1; i <= n; i++)
        {
            current[0] = i;
            var rowMin = current[0];
            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var value = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    value = Math.Min(value, previous2[j - 2] + 1);
                current[j] = value;
                rowMin = Math.Min(rowMin, value);
            }
            if (rowMin > limit)
                return limit + 1;
            (previous2, previous, current) = (previous, current, previous2);
        }
        return previous[m];
    }

    /// <summary>
    /// A rough sound of a word: its consonant skeleton after the
    /// common spellings of one sound are made one. "th" is one letter;
    /// "ch", "sh", "tch", and "tu" are another ("chewsday" is how
    /// Tuesday sounds in much of Britain); "ph" is f, "ck" and "q" are
    /// k, "z" is s, a soft c is s and a hard one k. Vowels, w, h, and y
    /// drop after the first letter, and a doubled letter counts once.
    /// So "thirsday" and "thursday" share a key, and "febuary" and
    /// "february" do.
    /// </summary>
    public static string PhoneticKey(string word)
    {
        var s = word.ToLowerInvariant();
        s = s.Replace("tch", "1").Replace("ch", "1").Replace("sh", "1").Replace("tu", "1")
            .Replace("th", "0").Replace("ph", "f").Replace("ck", "k").Replace("q", "k")
            .Replace("z", "s").Replace("ce", "se").Replace("ci", "si").Replace("cy", "sy")
            .Replace("c", "k");
        var key = new System.Text.StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (i > 0 && "aeiouwhy".Contains(c))
                continue;
            if (i == 0 && "aeiou".Contains(c))
                c = 'a';
            if (key.Length > 0 && key[^1] == c)
                continue;
            key.Append(c);
        }
        return key.ToString();
    }
}
