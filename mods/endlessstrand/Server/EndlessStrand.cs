using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: one project mod over the Strand map, split by feature (partial class). This file: shared state, saves, Load/Dispose, helpers.
// Files: Loop (FROZEN), Loot, Milestones, Champions, BossStrands (on hold), Lece, State (reload keeps the open run), Dev (/strand).
public sealed partial class EndlessStrandMod : IMod, IDisposable
{
    const string StrandMap = "MapWorldsStrand";   // one constant: a layout choice can replace it later

    const int MaxLevel = 84;

    sealed class Progress { public int Depth; public int Best; public bool Kit; public ulong ClearedInstance; public HashSet<string> Uniques = new(StringComparer.Ordinal); public HashSet<string> Supports = new(StringComparer.Ordinal);
        // Records: when the run started (first Strand, UTC ticks) and the seconds it took to reach level 70 / 90 / 100 (0 = not yet).
        public long Started; public long[] LevelSeconds = new long[3];
        public HashSet<int> Acts = [];
        public RogueData Rogue = new(); }   // Phase 7 picks, steals, waiting picks (Rogue)   // act bosses beaten (Boss Strands)

    static readonly int[] RecordLevels = [70, 90, 100];

    CancellationToken _stopping;
    readonly List<IDisposable> _overlays = [];

    IModContext _mod = null!;

    readonly Dictionary<string, Progress> _saves = new(StringComparer.Ordinal);

    string _savePath = "";

    public void Load(IModContext context)
    {
        _stopping = context.Lifetime.Stopping;
        _mod = context;
        string dir = SaveDir();
        _savePath = Path.Combine(dir, "endlessstrand.txt");
        LoadSaves();
        LoadState();   // a reload keeps the open run (State)
        foreach (var (name, baseId, mods, implicits) in DescentUniques)
        {
            var buff = DescentBuffs.GetValueOrDefault(name);   // Dec 12: buffed starters (Loot.cs)
            var def = new UniqueCatalog.Definition(name, "Metadata/Items/" + baseId, [.. mods, .. (buff.Add ?? [])], ItemLevel: 1, Implicits: implicits,
                Ranges: buff.Ranges ?? []);
            _overlays.Add(UniqueCatalog.RegisterOverlay(_mod.Manifest.Id, def, dropWeight: 0));
            if (Game.Uniques?.Create(def, new Random(1)) is { } made) _mod.Log($"endlessstrand descent {name}: {made.Mods.Count} mods{(buff.Add is null ? "" : " (buffed)")}");
        }
        RegisterEndlessUniques();   // Phase 13b (EndlessUniques)
        string id = _mod.Manifest.Id;
        // The league's rules: gem vendors (hideout Lilly) follow the character's level (core LeagueRules.GemVendorsFollowLevel).
        _mod.ProvideLeagueRules(() => LeagueRules.Standard with { GemVendorsFollowLevel = true, QuestRewardsAtAnyNpc = true, AscendancyChoiceInHideout = true });

        HookLang();   // language setting (Lang)
        HookPrestige(id); HookTree(id); HookLoop(id); HookLoot(id); HookMilestones(id); HookLece(id); HookDev(id); HookRogue(id); HookPacts(id); RegisterPactWords(); HookForge(id); HookScarabs(id); HookDeadDrops(id); HookZones(id); HookExiles(id); HookGearBoost(id); HookMapPick(id); HookNoKamikaze(id); HookPinnacles(id); HookFocus(id); HookMonastery(id); HookCrafting(id);

    }

    // A developer build still accepts privileged commands only from the local machine.
    static readonly bool DevCommands = false;

    // What players may type after each command; anything else (and /bossrare, /exile, /gearcheck) is dev only.
    static readonly Dictionary<string, string[]> PlayerArgs = new()
    {
        ["strand"] = new[] { "", "reroll", "next", "endless", "endless stop" },
        ["forge"] = new[] { "" },
        ["pact"] = new[] { "" },
        ["rogue"] = new[] { "" },
    };

    async Task<bool> DevOnly(Player player, string command, string[] args)
    {
        if (DevCommands && System.Net.IPEndPoint.TryParse(player.Connection.Remote, out var peer)
            && System.Net.IPAddress.IsLoopback(peer.Address)) return false;
        string used = string.Join(' ', args.Select(a => a.ToLowerInvariant()));
        if (args.All(a => a.Length > 0 && !a.Any(char.IsWhiteSpace)) && PlayerArgs.TryGetValue(command, out var allowed) && allowed.Contains(used)) return false;
        _mod.Log($"endlessstrand {Name(player)}: dev command refused: /{command} {used}");
        await Say(player, $"/{command} {used}".Trim() + " is a dev command (off in this build).");
        return true;
    }

    // Saves live in data/mods/endlessstrand/ (LocalExile: a mod keeps what it saves in data/mods/<id>/, not in its own
    // folder, which an update replaces). The old ModSaves/endlessstrand*.txt files are copied over once, never deleted.
    string SaveDir()
    {
        string dir = Path.GetFullPath(Path.Combine("data", "mods", "endlessstrand"));
        Directory.CreateDirectory(dir);
        string old = Path.GetFullPath(Path.Combine(_mod.Folder, "..", "..", "ModSaves"));
        if (Directory.Exists(old))
            foreach (var f in Directory.GetFiles(old, "endlessstrand*.txt"))
            {
                string to = Path.Combine(dir, Path.GetFileName(f));
                if (File.Exists(to)) continue;
                File.Copy(f, to);
                _mod.Log($"endlessstrand: save copied {Path.GetFileName(f)} to data/mods/endlessstrand/");
            }
        return dir;
    }

    static string Name(Player player) => player.Character.Name ?? throw new InvalidOperationException("Missing character name");

    // A name can be reused after deletion. Never attach unverified name-only progress to a new character.
    static string CharacterKey(Player player) => player.Character.Id is Guid id && id != Guid.Empty
        ? $"{Name(player)}#{id:N}" : throw new InvalidOperationException("Missing character identity");

    static void WriteSnapshot(string path, IEnumerable<string> lines)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temp, lines);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    static string Span(long seconds) => $"{seconds / 3600}h {seconds % 3600 / 60:00}m";

    static string Records(Progress p)
    {
        var parts = RecordLevels.Select((lvl, i) => p.LevelSeconds[i] > 0 ? $"{lvl} in {Span(p.LevelSeconds[i])}" : null).OfType<string>().ToList();
        return parts.Count > 0 ? " Records: " + string.Join(", ", parts) + "." : "";
    }

    static int AreaLevel(Player player) =>
        Math.Clamp(Game.MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);

    public void Dispose()
    {
        SaveState();   // before the reload wipes memory
        foreach (var o in _overlays) o.Dispose();
        _overlays.Clear();
    }

    // Every run this mod opens is a MapArea named "Endless Strand" (a campaign zone too), so the run marks the Strand.
    static bool IsStrand(Player player) => Game.MapRunOf(player)?.Area.Name == "Endless Strand";

    static MapDevice.MapArea? StrandArea(Player player, string id) =>
        AreaTransitionCatalog.HashOf(id) is ushort hash
            ? new MapDevice.MapArea(hash, id, "Endless Strand", 0) { Level = Math.Clamp(player.Pools.Level + 1, 1, MaxLevel) }
            : null;

    // With the LECE plugin a line is a HUD toast; without it, a chat line.
    // Never awaited on the LECE path: Lece() may wait for the handshake, which arrives on the same packet queue as the hook.
    Task Say(Player player, string text, string title = "Endless Strand", string severity = "Info") =>
        KnownLece(player) ? Fire(Lece(player, "StrandToast", $"{{\"title\":{J(title)},\"message\":{J(text)},\"severity\":{J(severity)}}}"))
            : player.Commands?.Reply(text) ?? Task.CompletedTask;

    Progress Of(Player player)
    {
        if (EndlessProgress(player) is { } run) return run;   // an Endless run: its own Depth, picks and clears (Zones)
        lock (_saves) return _saves.TryGetValue(CharacterKey(player), out var p) ? p : _saves[CharacterKey(player)] = new Progress();
    }

    // endlessstrand.txt: character key|depth|best|kit|uniques owned|supports given|started ticks|seconds to 70,90,100|act bosses beaten
    void LoadSaves()
    {
        if (!File.Exists(_savePath)) return;
        foreach (var line in File.ReadAllLines(_savePath))
        {
            var f = line.Split('|');
            if (f.Length < 4 || !int.TryParse(f[1], out int depth) || !int.TryParse(f[2], out int best)) continue;
            var p = new Progress { Depth = depth, Best = best, Kit = f[3] == "1" };
            if (f.Length > 4) foreach (var u in f[4].Split(',', StringSplitOptions.RemoveEmptyEntries)) p.Uniques.Add(u);
            if (f.Length > 5) foreach (var g in f[5].Split(',', StringSplitOptions.RemoveEmptyEntries)) p.Supports.Add(g);
            if (f.Length > 6 && long.TryParse(f[6], out long started)) p.Started = started;
            if (f.Length > 7) { var t = f[7].Split(','); for (int i = 0; i < Math.Min(3, t.Length); i++) long.TryParse(t[i], out p.LevelSeconds[i]); }
            if (f.Length > 8) foreach (var a in f[8].Split(',', StringSplitOptions.RemoveEmptyEntries)) if (int.TryParse(a, out int act)) p.Acts.Add(act);
            p.Rogue.Tier = StrandTier(p.Depth + 1);
            RogueLoad(p.Rogue, f, 9);   // fields 9..12: picks, pending steal, active steal, waiting picks
            _saves[f[0]] = p;
        }
    }

    void Save()
    {
        lock (_saves)
            WriteSnapshot(_savePath, _saves.Select(e => $"{e.Key}|{e.Value.Depth}|{e.Value.Best}|{(e.Value.Kit ? 1 : 0)}|{string.Join(",", e.Value.Uniques)}|{string.Join(",", e.Value.Supports)}|{e.Value.Started}|{string.Join(",", e.Value.LevelSeconds)}|{string.Join(",", e.Value.Acts.Order())}|{RogueSave(e.Value.Rogue)}"));
    }
}
