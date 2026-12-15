using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalExile.Mods.EndlessStrand.Client;

// v42: Endless Strand in English, Simplified Chinese or Russian. The server sends English (StrandState "lang" picks the
// language) and every string is translated where it is drawn, after the client's own text checks. Lookup order: exact line,
// game names (from the game's own Russian / Traditional Chinese tables), "{0}" patterns (their values translated too),
// then the parts of a joined line (", ", " · ", new lines). A line with no translation is drawn in English and logged once.
static class Lang
{
    public static string Code { get; private set; } = "en";
    public static bool On => Code != "en";
    public static bool Cjk => Code == "zh";

    sealed record Pat(Regex Re, string To, string Chunk, int Fixed);
    static Dictionary<string, string> _exact = new(StringComparer.Ordinal);
    static Dictionary<string, string> _folded = new(StringComparer.Ordinal);   // lower-cased keys: "Cap"-ed and UPPER-cased lines
    static List<Pat> _pats = [];
    static readonly Dictionary<string, string> _memo = new(StringComparer.Ordinal);
    static readonly HashSet<string> _missed = new(StringComparer.Ordinal);
    public static string Chars { get; private set; } = "";   // every character of the UI translations (glyph warm-up)
    public static Action<string>? Log;

    public static void Set(string? code)
    {
        code = code is "zh" or "ru" ? code : "en";
        if (code == Code) return;
        Code = code;
        _memo.Clear(); _missed.Clear();
        _exact = new(StringComparer.Ordinal); _folded = new(StringComparer.Ordinal); _pats = []; Chars = "";
        if (code == "en") { Log?.Invoke("language en"); return; }
        int names = Load($"names.{code}.tsv", ui: false), lines = Load($"{code}.tsv", ui: true);
        Log?.Invoke($"language {code}: {lines} lines, {_pats.Count} patterns, {names} names, {Chars.Length} glyphs");
    }

    static int Load(string file, bool ui)
    {
        var asm = typeof(Lang).Assembly;
        using var s = asm.GetManifestResourceStream("es." + file);
        if (s is null) { Log?.Invoke($"language file {file} missing"); return 0; }
        using var r = new StreamReader(s, Encoding.UTF8);
        var chars = new HashSet<char>(Chars);
        int n = 0;
        for (string? l = r.ReadLine(); l is not null; l = r.ReadLine())
        {
            int tab = l.IndexOf('\t');
            if (tab <= 0) continue;   // comment lines have no tab
            string en = l[..tab].Replace("\\n", "\n"), to = l[(tab + 1)..].Replace("\\n", "\n");
            if (to.Length == 0) continue;
            n++;
            if (ui) foreach (char c in to) if (c > 0x7F) chars.Add(c);
            if (ui && Regex.IsMatch(en, @"\{\d\??\}"))
            {
                var parts = Regex.Split(en, @"(\{\d\??\})");   // "{1?}" = optional (a plural "s", a maybe-empty part)
                var re = new StringBuilder("^");
                string chunk = "";
                int fixedLen = 0;
                foreach (var p in parts)
                {
                    if (Regex.IsMatch(p, @"^\{\d\??\}$")) re.Append("(?<a").Append(p[1]).Append(p.Length == 4 ? ">.*?)" : ">.+?)");
                    else { re.Append(Regex.Escape(p)); fixedLen += p.Length; if (p.Trim().Length > chunk.Length) chunk = p.Trim(); }
                }
                re.Append('$');
                if (chunk.Length == 0) continue;   // a bare "{0}" would match anything
                _pats.Add(new Pat(new Regex(re.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase), to, chunk, fixedLen));
                continue;
            }
            if (ui || !_exact.ContainsKey(en)) _exact[en] = to;   // the mod's own lines win over game names
            _folded.TryAdd(en.ToLowerInvariant(), to);
        }
        // More fixed text first: "Monsters deal {0}% increased damage" before "{0}% increased damage".
        _pats.Sort((a, b) => b.Fixed.CompareTo(a.Fixed));
        if (ui) Chars = new string([.. chars]);
        return n;
    }

    public static string T(string? s)
    {
        if (s is null) return "";
        if (Code == "en" || s.Length == 0) return s;
        if (_memo.TryGetValue(s, out var hit)) return hit;
        if (_memo.Count > 40000) _memo.Clear();
        string res;
        int id = s.IndexOf("##", StringComparison.Ordinal);   // ImGui ids stay as they are
        if (id >= 0) res = (id > 0 ? T(s[..id]) : "") + s[id..];
        else
        {
            res = Line(s, 0) ?? s;
            if (NeedsWords(res) && _missed.Add(s) && _missed.Count < 2000)
                Log?.Invoke($"lang miss{(ReferenceEquals(res, s) ? "" : " (part)")}: {s.Replace("\n", "\\n")}");
        }
        _memo[s] = res;
        return res;
    }

    // English text left in a line (3+ Latin letters in a row) = not translated.
    static bool NeedsWords(string s)
    {
        int run = 0, roman = 0;
        foreach (char c in s)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') { run++; if (c is not ('I' or 'V' or 'X')) roman++; }
            else { if (run >= 3 && roman > 0) return true; run = roman = 0; }
        }
        return run >= 3 && roman > 0;
    }

    static string? Line(string s, int depth)
    {
        if (depth > 4) return null;
        int a = 0, b = s.Length;
        while (a < b && char.IsWhiteSpace(s[a])) a++;
        while (b > a && char.IsWhiteSpace(s[b - 1])) b--;
        if (a == b) return null;
        if (a > 0 || b < s.Length) return Core(s[a..b], depth) is { } t ? s[..a] + t + s[b..] : null;
        return Core(s, depth);
    }

    static string? Core(string s, int depth)
    {
        if (_exact.TryGetValue(s, out var t)) return t;
        bool upper = s.Any(char.IsLetter) && !s.Any(char.IsLower), capped = char.IsUpper(s[0]);
        if (_folded.TryGetValue(s.ToLowerInvariant(), out t)) return upper ? t.ToUpperInvariant() : capped ? Cap(t) : t;
        foreach (var p in _pats)
        {
            if (s.IndexOf(p.Chunk, StringComparison.OrdinalIgnoreCase) < 0) continue;
            var m = p.Re.Match(s);
            if (!m.Success) continue;
            // A value never spans a line break or a "label: value" join: that match is the wrong pattern.
            bool joined = false;
            for (int i = 0; i < 10 && !joined; i++) { var g = m.Groups["a" + i]; joined = g.Success && (g.Value.Contains(": ") || g.Value.Contains('\n')); }
            if (joined) continue;
            var args = new object[10];
            for (int i = 0; i < 10; i++)
            {
                var g = m.Groups["a" + i];
                args[i] = g.Success ? Arg(g.Value, depth) : "";
            }
            string r;
            try { r = string.Format(p.To, args); } catch (FormatException) { continue; }
            return upper ? r.ToUpperInvariant() : capped && r.Length > 0 && char.IsLower(r[0]) ? Cap(r) : r;
        }
        // A joined line: translate its parts.
        foreach (var sep in Seps)
        {
            if (s.IndexOf(sep, StringComparison.Ordinal) < 0) continue;
            var parts = s.Split(sep);
            bool any = false;
            for (int i = 0; i < parts.Length; i++)
                if (parts[i].Length > 0 && Line(parts[i], depth + 1) is { } pt) { parts[i] = pt; any = true; }
            if (any) return string.Join(Cjk ? CjkSep(sep) : sep, parts);
        }
        return null;
    }

    static readonly string[] Seps = ["\n", "  ·  ", " · ", " | ", "; ", ". ", ", ", ": ", " - ", " (", ")"];
    static string CjkSep(string sep) => sep switch { ", " => "，", "; " => "；", ": " => "：", ". " => "。", " (" => "（", ")" => "）", _ => sep };

    static string Arg(string v, int depth)
    {
        if (v.Length == 0 || !v.Any(char.IsLetter)) return v;
        return Line(v, depth + 1) ?? v;
    }

    public static string Cap(string t) => t.Length > 0 ? char.ToUpperInvariant(t[0]) + t[1..] : t;

    // Word wrap tokens: words (with the space before them), or single characters in Chinese.
    public static List<(string Tok, bool Space)> Words(string text)
    {
        if (!On) return [.. text.Split(' ').Select((w, i) => (w, i > 0))];   // English: exactly the old word split
        var res = new List<(string, bool)>();
        var sb = new StringBuilder();
        bool space = false;
        void Flush() { if (sb.Length > 0) { res.Add((sb.ToString(), space)); sb.Clear(); space = false; } }
        foreach (char c in text)
        {
            if (c == ' ') { Flush(); space = res.Count > 0; continue; }
            if (IsCjk(c)) { Flush(); res.Add((c.ToString(), space)); space = false; continue; }
            sb.Append(c);
        }
        Flush();
        // Never start a line with closing punctuation: glue it to the token before.
        for (int i = res.Count - 1; i > 0; i--)
            if (!res[i].Item2 && res[i].Item1.Length == 1 && IsClosing(res[i].Item1[0])) { res[i - 1] = (res[i - 1].Item1 + res[i].Item1, res[i - 1].Item2); res.RemoveAt(i); }
        return res;
    }

    static bool IsCjk(char c) => c is >= '　' and <= '鿿' or >= '＀' and <= '￯';
    static bool IsClosing(char c) => c is '，' or '。' or '：' or '；' or '！' or '？' or '）' or '、' or '”' or ',' or '.' or ':' or ';' or ')' or '!' or '?';
}
