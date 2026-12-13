using GameServer.Modding;
using GameServer.Core;

// Endless Strand: run state kept over a mod reload (saving any of these files reloads the mod and wipes its memory).
// Dispose writes data/mods/endlessstrand/endlessstrand.state.txt stamped with the Gateway's process id and start time; Load restores it only in
// the same process, so a restart still drops the open run (no penalty) and old instance numbers never match new instances.
public sealed partial class EndlessStrandMod
{
    string StatePath => Path.Combine(Path.GetDirectoryName(_savePath)!, "endlessstrand.state.txt");

    static string ProcessStamp()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return $"{Environment.ProcessId}:{me.StartTime.ToUniversalTime().Ticks}";
    }

    // An act boss / champion as text: "-" none, "r" the repeat champion, else its act number (unique in ActBosses).
    static string ActKey(ActBoss? b) => b is null ? "-" : ReferenceEquals(b, RepeatChampion) ? "r" : b.Act.ToString();
    static bool ActFrom(string s, out ActBoss? b)
    {
        b = null;
        if (s == "-") return true;
        if (s == "r") { b = RepeatChampion; return true; }
        if (int.TryParse(s, out int a) && ActBosses.FirstOrDefault(x => x.Act == a) is { } found) { b = found; return true; }
        return false;
    }

    void SaveState()
    {
        try
        {
            var lines = new List<string> { "stamp|" + ProcessStamp() };
            lock (_runs) foreach (var (n, r) in _runs) lines.Add($"run|{n}|{r.Entries}|{(r.Cleared ? 1 : 0)}|{ActKey(r.Boss)}");
            lock (_here) foreach (var (n, b) in _here) lines.Add($"here|{n}|{ActKey(b)}");
            lock (_champHere) foreach (var (n, b) in _champHere) lines.Add($"champ|{n}|{ActKey(b)}");
            lock (_saves) foreach (var (n, p) in _saves) if (p.ClearedInstance != 0) lines.Add($"cleared|{n}|{p.ClearedInstance}");
            lock (_bossPlaced) foreach (var i in _bossPlaced) lines.Add($"placed|{i}");
            lock (_actChested) foreach (var i in _actChested) lines.Add($"chested|{i}");
            lock (_champs) foreach (var (i, c) in _champs) lock (c.Ids) lines.Add($"champs|{i}|{string.Join(";", c.Ids)}|{string.Join(";", c.Varieties)}");
            EndlessStateLines(lines);   // Endless run (Zones)
            WriteSnapshot(StatePath, lines);
            _mod.Log($"endlessstrand: state kept for reload ({lines.Count - 1} lines)");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: state not kept: {e.GetBaseException().Message}"); }
    }

    void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            var lines = File.ReadAllLines(StatePath);
            if (lines.Length == 0 || lines[0] != "stamp|" + ProcessStamp()) { _mod.Log("endlessstrand: state from an earlier server run, ignored"); return; }
            int restored = 0;
            foreach (var line in lines.Skip(1))
            {
                var f = line.Split('|');
                if (f is ["run", var rn, var re, var rc, var rb] && int.TryParse(re, out int entries) && ActFrom(rb, out var runBoss))
                    _runs[rn] = new Run { Entries = entries, Cleared = rc == "1", Boss = runBoss };
                else if (f is ["here", var hn, var hb] && ActFrom(hb, out var here)) _here[hn] = here;
                else if (f is ["champ", var cn, var cb] && ActFrom(cb, out var champ)) _champHere[cn] = champ;
                else if (f is ["cleared", var dn, var di] && ulong.TryParse(di, out ulong cleared))
                {
                    if (!_saves.TryGetValue(dn, out var p)) _saves[dn] = p = new Progress();
                    p.ClearedInstance = cleared;
                }
                else if (f is ["placed", var pi] && ulong.TryParse(pi, out ulong placed)) _bossPlaced.Add(placed);
                else if (f is ["chested", var ci] && ulong.TryParse(ci, out ulong chested)) _actChested.Add(chested);
                else if (f is ["champs", var si, var ids, var vars] && ulong.TryParse(si, out ulong inst))
                {
                    var set = new ChampSet();
                    foreach (var s in ids.Split(';', StringSplitOptions.RemoveEmptyEntries)) if (uint.TryParse(s, out uint oid)) set.Ids.Add(oid);
                    foreach (var v in vars.Split(';', StringSplitOptions.RemoveEmptyEntries)) set.Varieties.Add(v);
                    _champs[inst] = set;
                }
                else if (EndlessStateLine(f)) { }   // Endless run (Zones)
                else continue;
                restored++;
            }
            _mod.Log($"endlessstrand: state restored after reload ({restored} lines)");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: state not restored: {e.GetBaseException().Message}"); }
    }
}
