using System.Globalization;
using System.Text;

namespace LocalExile.Mods.ModFinder.Client;

/// <summary>One saved profile: the picked groups with their lowest tier (0 = any), how many an item needs, implicits.</summary>
public sealed class Profile
{
    public const int WorstTier = 6, NameLength = 14;
    public string Name = "";   // empty: its number
    public int Color;
    public readonly SortedDictionary<int, int> Picks = [];
    public int Need = 2;
    public bool Implicits;
    public int NeedNow => Picks.Count == 0 ? 0 : Math.Clamp(Need, 1, Picks.Count);
}

/// <summary>Everything the player chose, saved as a small text file outside the mod's folder (an update keeps it).</summary>
public sealed class Choices(string path)
{
    public const int ProfileCount = 5;
    public readonly Profile[] Profiles = [.. Enumerable.Range(0, ProfileCount).Select(i => new Profile { Color = i })];
    public string NameOf(int i) => Profiles[i].Name.Length > 0 ? Profiles[i].Name : (i + 1).ToString(CultureInfo.InvariantCulture);
    public static string Clean(string name)
    {
        name = new string([.. name.Where(c => !char.IsControl(c) && c != '|' && c != '#')]).Trim();
        return name.Length > Profile.NameLength ? name[..Profile.NameLength].Trim() : name;
    }
    public int Active;
    public bool Borders = true, Dim = true;
    public Profile Now => Profiles[Active];

    bool _unread;   // the saved file is there and could not be read: it is kept as choices.old.txt before it is written over

    public bool Load()
    {
        if (!File.Exists(path)) return false;
        _unread = true;
        foreach (string line in File.ReadAllLines(path))
        {
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string key = line[..eq], value = line[(eq + 1)..];
            if (key == "language") Texts.Language = Math.Max(0, Array.IndexOf(Texts.Codes, value));
            else if (key == "borders") Borders = value != "off";
            else if (key == "dim") Dim = value != "off";
            else if (key.StartsWith("tab", StringComparison.Ordinal) && Int(key[3..], 0) is >= 1 and <= ProfileCount and var tab)
            {
                int bar = value.IndexOf('|');
                if (bar < 0) continue;
                Profiles[tab - 1].Color = Math.Clamp(Int(value[..bar], tab - 1), 0, Picker.TabColors.Length - 1);
                Profiles[tab - 1].Name = Clean(value[(bar + 1)..]);
            }
            else if (key == "active") Active = Math.Clamp(Int(value, 1) - 1, 0, ProfileCount - 1);
            else if (key.StartsWith("profile", StringComparison.Ordinal) && Int(key[7..], 0) is >= 1 and <= ProfileCount and var n)
            {
                // need|implicits|life:3,es:0
                string[] f = value.Split('|');
                if (f.Length < 3) continue;
                var p = Profiles[n - 1];
                p.Need = Math.Clamp(Int(f[0], 2), 1, ModTable.Keys.Length);
                p.Implicits = f[1] == "implicits";
                p.Picks.Clear();
                foreach (string pick in f[2].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] kv = pick.Split(':');
                    int group = Array.IndexOf(ModTable.Keys, kv[0]);
                    if (group >= 0) p.Picks[group] = Int(kv.Length > 1 ? kv[1] : "0", 0) is >= 1 and <= Profile.WorstTier and var t ? t : 0;
                }
            }
        }
        _unread = false;
        return true;
    }

    public void Save()
    {
        var text = new StringBuilder();
        text.Append("language=").Append(Texts.Codes[Texts.Language]).Append('\n');
        text.Append("borders=").Append(Borders ? "on" : "off").Append('\n');
        text.Append("dim=").Append(Dim ? "on" : "off").Append('\n');
        for (int i = 0; i < ProfileCount; i++) text.Append("tab").Append(i + 1).Append('=').Append(Profiles[i].Color).Append('|').Append(Profiles[i].Name).Append('\n');
        text.Append("active=").Append(Active + 1).Append('\n');
        for (int i = 0; i < ProfileCount; i++)
            text.Append("profile").Append(i + 1).Append('=').Append(Profiles[i].Need).Append('|').Append(Profiles[i].Implicits ? "implicits" : "").Append('|')
                .Append(string.Join(",", Profiles[i].Picks.Select(p => $"{ModTable.Keys[p.Key]}:{p.Value}"))).Append('\n');
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (_unread && File.Exists(path)) File.Copy(path, Path.Combine(Path.GetDirectoryName(path)!, "choices.old.txt"), overwrite: true);
        _unread = false;
        string temp = path + ".tmp";
        File.WriteAllText(temp, text.ToString());
        File.Move(temp, path, overwrite: true);
    }

    static int Int(string s, int or) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : or;
}
