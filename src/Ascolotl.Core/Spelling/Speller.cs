using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using WeCantSpell.Hunspell;

namespace Ascolotl.Core.Spelling;

/// <summary>A Hunspell dictionary, with the user's own words and the words ignored.
/// Checked from a background thread while the user adds words from the UI one.</summary>
public sealed partial class Speller
{
    private readonly WordList _words;

    public Speller(WordList words, string language = "") => (_words, Language) = (words, language);

    public string Language { get; }

    /// <summary>The user's words, all languages', in <c>words.txt</c>, and the ones ignored,
    /// in <c>ignored.txt</c>; per-language lists sit beside them.</summary>
    public static readonly PersonalWords Personal = new();

    public bool IsKnown(string word) =>
        Known(word)
        // A sentence's first word is capitalised: Bonjour is right when bonjour is.
        || char.IsUpper(word[0]) && Known(char.ToLowerInvariant(word[0]) + word[1..]);

    private bool Known(string word) => Personal.Contains(word, Language) || _words.Check(word);

    public IReadOnlyList<string> Suggest(string word, int max = 5) => [.. _words.Suggest(word).Take(max)];

    // ── Dictionaries ──────────────────────────────────────────────────────

    private static readonly ConcurrentDictionary<string, Lazy<Speller?>> Loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where dictionaries are looked for: the user's folder first, then the app's own.
    /// Replaced whole, never changed in place: a check in the background reads it.</summary>
    public static IReadOnlyList<string> Folders { get; set; } = [];

    static Speller() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // ISO-8859-15 and the like

    /// <summary>The speller for a language (fr, fr-CH, en_GB), loaded once: from the user's or the
    /// app's folder, else one bundled with the app; null when there is none.</summary>
    public static Speller? For(string language) =>
        Loaded.GetOrAdd(language, l => new Lazy<Speller?>(() =>
        {
            if (Find(l) is { } aff)
                return new Speller(WordList.CreateFromFiles(Path.ChangeExtension(aff, ".dic"), aff), l);
            if (Pick(Bundled, l) is not { } name) return null;
            using var dic = Bundle.GetManifestResourceStream($"Dictionaries.{name}.dic")!;
            using var affix = Bundle.GetManifestResourceStream($"Dictionaries.{name}.aff")!;
            return new Speller(WordList.CreateFromStreams(dic, affix), l);
        })).Value;

    private static readonly System.Reflection.Assembly Bundle = typeof(Speller).Assembly;

    /// <summary>The dictionaries bundled with the app: en_US, en_GB, fr, de_DE_frami, it_IT, es_ES.</summary>
    public static IReadOnlyList<string> Bundled { get; } = [.. Bundle.GetManifestResourceNames()
        .Where(n => n.StartsWith("Dictionaries.", StringComparison.Ordinal) && n.EndsWith(".aff", StringComparison.Ordinal))
        .Select(n => n["Dictionaries.".Length..^".aff".Length])];

    /// <summary>For tests and for a dictionary from elsewhere: the speller a language uses.</summary>
    public static void Use(string language, Speller? speller) => Loaded[language] = new Lazy<Speller?>(() => speller);

    /// <summary>The .aff of the dictionary for <paramref name="language"/>: its region's (fr_CH), else
    /// its language's (fr.aff, fr_FR.aff, then any fr_*), in the first folder that has one.</summary>
    public static string? Find(string language)
    {
        foreach (var folder in Folders.Where(Directory.Exists))
        {
            var affs = Directory.GetFiles(folder, "*.aff").Where(f => File.Exists(Path.ChangeExtension(f, ".dic"))).ToList();
            if (Pick([.. affs.Select(Path.GetFileNameWithoutExtension).OfType<string>()], language) is { } name)
                return affs.First(f => Path.GetFileNameWithoutExtension(f) == name);
        }
        return null;
    }

    /// <summary>Of dictionary names (fr_CH, de_DE_frami…), the one for a language: its region's, else its
    /// language's (fr, fr_FR, en_US for en, then any fr_*).</summary>
    public static string? Pick(IReadOnlyList<string> names, string language)
    {
        var tag = language.Replace('-', '_');
        var lang = tag.Split('_')[0];
        string? Named(string name) => names.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        return Named(tag) ?? Named(lang) ?? Named($"{lang}_{lang.ToUpperInvariant()}") ?? (lang == "en" ? Named("en_US") : null)
            ?? names.FirstOrDefault(n => n.StartsWith(lang + "_", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The document's language: AsciiDoc's <c>:lang:</c>, or a Markdown front matter's
    /// <c>lang:</c>; null when it says none.</summary>
    public static string? DocumentLanguage(string text, bool markdown) =>
        (markdown ? FrontMatterLang() : LangAttribute()).Match(text) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"^:lang:[ \t]*([A-Za-z]{2,3}(?:[-_][A-Za-z]{2})?)[ \t\r]*$", RegexOptions.Multiline)]
    private static partial Regex LangAttribute();

    [GeneratedRegex(@"\A---\r?\n(?:.*\r?\n)*?lang:[ \t]*[""']?([A-Za-z]{2,3}(?:[-_][A-Za-z]{2})?)")]
    private static partial Regex FrontMatterLang();
}

/// <summary>Words the user added (kept in a file, one a line) or ignored (kept too).
/// A word may belong to every language or to one: <c>words.txt</c> and
/// <c>words.&lt;lang&gt;.txt</c>, <c>ignored.txt</c> and <c>ignored.&lt;lang&gt;.txt</c>.</summary>
public sealed class PersonalWords
{
    private readonly ConcurrentDictionary<string, bool> _words = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _languages = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _writes = new();
    private string? _file;
    private string? _folder;

    /// <summary>Changed: misspellings are to be found again.</summary>
    public event Action? Changed;

    public void Load(string file)
    {
        _file = file;
        _folder = Path.GetDirectoryName(file);
        _languages.Clear();
        LoadInto(_words, file);
        if (_folder is { } folder)
            LoadInto(_words, Path.Combine(folder, "ignored.txt"));
    }

    private static void LoadInto(ConcurrentDictionary<string, bool> words, string file)
    {
        if (!File.Exists(file)) return;
        foreach (var word in File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0))
            words[word] = true;
    }

    private ConcurrentDictionary<string, bool> ForLanguage(string? language)
    {
        var tag = Normalize(language);
        if (tag.Length == 0) return _words;
        return _languages.GetOrAdd(tag, t =>
        {
            var words = new ConcurrentDictionary<string, bool>();
            if (_folder is { } folder)
            {
                LoadInto(words, Path.Combine(folder, $"words.{t}.txt"));
                LoadInto(words, Path.Combine(folder, $"ignored.{t}.txt"));
            }
            return words;
        });
    }

    /// <summary>The language without its region (fr for fr-CH): a word is French in every French document.</summary>
    private static string Normalize(string? language) => (language ?? "").Trim().Split('-', '_')[0].ToLowerInvariant();

    public bool Contains(string word) => _words.ContainsKey(word);

    public bool Contains(string word, string? language) =>
        _words.ContainsKey(word) || ForLanguage(language).ContainsKey(word);

    /// <summary>Known from now on, in every language, and in the file for the sessions to come.</summary>
    public void Add(string word) => Add(word, _file, _words);

    /// <summary>Known from now on in <paramref name="language"/> (or every language when it is empty).</summary>
    public void Add(string word, string? language)
    {
        if (Normalize(language) is { Length: > 0 } tag)
            Add(word, FileFor($"words.{tag}.txt"), ForLanguage(language));
        else
            Add(word, _file, _words);
    }

    /// <summary>Known from now on, in every language, and kept for the sessions to come.</summary>
    public void Ignore(string word) => Add(word, FileFor("ignored.txt"), _words);

    /// <summary>Ignored for <paramref name="language"/> (or every language when it is empty), and kept.</summary>
    public void Ignore(string word, string? language)
    {
        if (Normalize(language) is { Length: > 0 } tag)
            Add(word, FileFor($"ignored.{tag}.txt"), ForLanguage(language));
        else
            Ignore(word);
    }

    /// <summary>The words ignored, for every language: what the Preferences window lists.
    /// Read from the files, so a list edited by hand shows too.</summary>
    public IReadOnlyList<string> Ignored
    {
        get
        {
            if (_folder is not { } folder) return [];
            var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in IgnoredFiles(folder))
            {
                try
                {
                    foreach (var line in File.ReadAllLines(file))
                        if (line.Trim() is { Length: > 0 } word) words.Add(word);
                }
                catch (IOException) { /* a locked list: the others still show */ }
            }
            return [.. words.Order(StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    /// <summary>Stops ignoring a word: it is checked again, and every word list drops it.</summary>
    /// <returns>True when a word list held the word.</returns>
    public bool Unignore(string word)
    {
        if (_folder is not { } folder || word.Trim() is not { Length: > 0 } entry) return false;
        var found = false;
        lock (_writes)
        {
            foreach (var file in IgnoredFiles(folder))
            {
                string[] lines;
                try { lines = File.ReadAllLines(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                var kept = lines
                    .Where(line => !string.Equals(line.Trim(), entry, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (kept.Length == lines.Length) continue;
                try
                {
                    File.WriteAllLines(file, kept);
                    found = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* locked or read-only: the word stays ignored, in the file and here */ }
            }
        }
        if (!found) return false;

        _words.TryRemove(entry, out _);
        foreach (var words in _languages.Values)
            words.TryRemove(entry, out _);
        Changed?.Invoke();
        return true;
    }

    private static string[] IgnoredFiles(string folder)
    {
        try { return Directory.GetFiles(folder, "ignored*.txt"); }
        catch (IOException) { return []; }
    }

    private string? FileFor(string name) => _folder is { } folder ? Path.Combine(folder, name) : null;

    private void Add(string word, string? file, ConcurrentDictionary<string, bool> words)
    {
        if (!words.TryAdd(word, true)) return;
        if (file is not null)
        {
            lock (_writes)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.AppendAllText(file, word + Environment.NewLine);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Locked or read-only: the word is known until the app closes, and the click ends no work.
                }
            }
        }
        Changed?.Invoke();
    }
}
