using System.Text.Json;
using GameServer.Modding;
using GameServer.Core;

// Endless Strand: favorite linear map (Dec 11). Normal Depth runs open on the character's picked map instead of the Strand.
// Champion Strands (fort boss + act chest) and Endless runs keep their own maps. Picked in the hideout from the M square's
// window (client v35); saved per character in data/mods/endlessstrand/endlessstrand.maps.txt (name|areaId).
public sealed partial class EndlessStrandMod
{
    // Step 2 (design): hidden until the first Prestige. false = open to every character (step 1 test).
    static readonly bool MapPickNeedsPrestige = true;

    // Id, name, map icon, hideout picture: its sheet and rectangle from Art/UIImages1.txt ("sheet.dds|x0 y0 x1 y1", client v35.1).
    static readonly (string Id, string Name, string Icon, string Art)[] MapPicks =
    [
        ("MapWorldsStrand", "Strand", "Art/2DItems/Maps/Atlas2Maps/New/Strand.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/2.dds|0 987 589 1307"),
        ("MapWorldsJungleValley", "Jungle Valley", "Art/2DItems/Maps/Atlas2Maps/New/JungleValley.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/4.dds|1198 987 1787 1307"),
        ("MapWorldsToxicSewer", "Toxic Sewer", "Art/2DItems/Maps/Atlas2Maps/New/Sewer.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/6.dds|1198 0 1787 320"),
        ("MapWorldsAlleyways", "Alleyways", "Art/2DItems/Maps/Atlas2Maps/New/Alleyways.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/1.dds|599 658 1188 978"),
        ("MapWorldsMesa", "Mesa", "Art/2DItems/Maps/Atlas2Maps/New/Mesa.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/2.dds|1198 1645 1787 1965"),
        ("MapWorldsPort", "Port", "Art/2DItems/Maps/Atlas2Maps/New/Quay.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/5.dds|1198 658 1787 978"),
        ("MapWorldsPromenade", "Promenade", "Art/2DItems/Maps/Atlas2Maps/New/Promenade.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/5.dds|599 987 1188 1307"),
        ("MapWorldsBeach", "Beach", "Art/2DItems/Maps/Atlas2Maps/New/Beach.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/2.dds|599 987 1188 1307"),
        ("MapWorldsAtoll", "Atoll", "Art/2DItems/Maps/Atlas2Maps/New/Atoll.dds", "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Hideout/HideoutImages/1.dds|660 0 1249 320"),
    ];

    readonly Dictionary<string, string> _mapPicks = new(StringComparer.Ordinal);
    string _mapPickPath = "";

    void HookMapPick(string id)
    {
        _mapPickPath = Path.Combine(SaveDir(), "endlessstrand.maps.txt");
        try
        {
            if (File.Exists(_mapPickPath))
                foreach (var line in File.ReadAllLines(_mapPickPath))
                    if (line.Split('|') is [var n, var a] && MapPicks.Any(m => m.Id == a)) _mapPicks[n] = a;
        }
        catch (Exception e) { _mod.Log($"endlessstrand: map picks not read: {e.GetBaseException().Message}"); }
        _mod.Log($"endlessstrand: map pick hooked ({_mapPicks.Count} saved, {MapPicks.Length} maps, needs prestige {MapPickNeedsPrestige})");
    }

    void SaveMapPicks()
    {
        try { lock (_mapPicks) WriteSnapshot(_mapPickPath, _mapPicks.Select(kv => $"{kv.Key}|{kv.Value}")); }
        catch (Exception e) { _mod.Log($"endlessstrand: map picks not saved: {e.GetBaseException().Message}"); }
    }

    bool MapPickUnlocked(string name)
    {
        if (!MapPickNeedsPrestige) return true;
        PrestigeRec? rec;
        lock (_prestigeSaves) _prestigeSaves.TryGetValue(name, out rec);
        return rec is { Rank: > 0 };
    }

    string MapPickOf(string name)
    {
        lock (_mapPicks) return _mapPicks.GetValueOrDefault(name) ?? StrandMap;
    }

    // The map a normal Depth run opens on (Loop). Champion Strands keep the Strand (fort boss, act chest).
    string StrandMapFor(Player player)
    {
        string name = CharacterKey(player), pick = MapPickOf(name);
        if (pick == StrandMap || !MapPickUnlocked(name)) return StrandMap;
        int level = Math.Clamp(player.Pools.Level + 1, 1, MaxLevel);
        if (ChampionOf(player, level) is not null)
        {
            _mod.Log($"endlessstrand {name}: map pick {pick} skipped: Champion Strand at level {level} keeps the Strand");
            return StrandMap;
        }
        _mod.Log($"endlessstrand {name}: map pick -> {pick} at level {level}");
        return pick;
    }

    // A picked map's own boss rows clear a normal run (below the exile zone; the Strand's are Kraityn/Massier, by variety).
    bool IsPickedMapBoss(Player player, string variety)
    {
        if (InEndless(player) || !IsStrand(player) || Game.MapRunOf(player)?.Area.Id is not { } area || area == StrandMap) return false;
        if (Game.Packs.For(area) is not { } packs || Game.Monsters.Find(variety)?.Row is not int row) return false;
        return packs.Bosses.Contains(row);
    }

    string MapPickJson(Player player)
    {
        string name = CharacterKey(player);
        if (!MapPickUnlocked(name)) return "null";
        var list = string.Join(",", MapPicks.Select(m => $"{{\"id\":{J(m.Id)},\"n\":{J(m.Name)},\"i\":{J(m.Icon)},\"h\":{J(m.Art)}}}"));
        return $"{{\"cur\":{J(MapPickOf(name))},\"list\":[{list}]}}";
    }

    async Task MapPickFromTracker(Player player, string json)
    {
        try
        {
            string name = CharacterKey(player), id = "";
            using (var doc = JsonDocument.Parse(json))
                if (doc.RootElement.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String) id = i.GetString() ?? "";
            var map = MapPicks.FirstOrDefault(m => m.Id == id);
            if (map.Id is null) { _mod.Log($"endlessstrand {name}: map pick refused: unknown {id}"); return; }
            if (!MapPickUnlocked(name)) { _mod.Log($"endlessstrand {name}: map pick refused: locked"); await Say(player, "Favorite map unlocks at Prestige 1."); return; }
            if (!Game.OwnHideout(player)) { _mod.Log($"endlessstrand {name}: map pick refused: not in the hideout"); return; }
            lock (_mapPicks) _mapPicks[name] = map.Id;
            SaveMapPicks();
            _mod.Log($"endlessstrand {name}: map pick set {map.Id}");
            _ = PushState(player);
            await Say(player, $"Favorite map: {map.Name}. Your next Strand opens on it (Champion Strands stay on the Strand).");
        }
        catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: map pick failed: {e.GetBaseException().Message}"); }
    }
}
