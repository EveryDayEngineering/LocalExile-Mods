using System.Text.Json;
using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// v40 (client Rewards tab): one free claim per Endless unique once your best reaches its unlock zone. Run drops are unchanged.
// Inventory first, else the "Endless Rewards" stash tab (made when needed). Never the ground: hideouts can't hold items on the floor.
// Saved per character in data/mods/endlessstrand/endlessstrand.claims.txt (character key|A;B). Dev: /strand endless unclaim.
public sealed partial class EndlessStrandMod
{
    const string EndlessRewardsTab = "Endless Rewards";
    Dictionary<string, HashSet<string>>? _claims;
    readonly object _claimLock = new();
    string ClaimsPath => Path.Combine(Path.GetDirectoryName(_savePath)!, "endlessstrand.claims.txt");

    // Call inside _claimLock.
    HashSet<string> ClaimsOf(string name)
    {
        if (_claims is null)
        {
            _claims = new(StringComparer.Ordinal);
            try
            {
                if (File.Exists(ClaimsPath))
                    foreach (var l in File.ReadAllLines(ClaimsPath))
                    {
                        var f = l.Split('|');
                        if (f.Length == 2) _claims[f[0]] = new(f[1].Split(';', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
                    }
            }
            catch (Exception e) { _mod.Log($"endlessstrand: endless claims not read: {e.GetBaseException().Message}"); }
        }
        if (!_claims.TryGetValue(name, out var s)) _claims[name] = s = new(StringComparer.Ordinal);
        return s;
    }

    void SaveClaims()
    {
        try { lock (_claimLock) WriteSnapshot(ClaimsPath, _claims!.Where(c => c.Value.Count > 0).Select(c => $"{c.Key}|{string.Join(";", c.Value)}")); }
        catch (Exception e) { _mod.Log($"endlessstrand: endless claims not saved: {e.GetBaseException().Message}"); }
    }

    string EndlessClaimsJson(string name)
    {
        string[] c;
        lock (_claimLock) c = [.. ClaimsOf(name)];
        return "[" + string.Join(",", c.Select(n => $"\"{n}\"")) + "]";
    }

    async Task EndlessUnclaimDev(Player player)
    {
        string name = CharacterKey(player);
        lock (_claimLock) ClaimsOf(name).Clear();
        SaveClaims();
        _mod.Log($"endlessstrand {name}: DEV endless claims cleared");
        await Say(player, "Endless reward claims cleared (dev).", "Endless");
        await PushState(player);
    }

    async Task EndlessClaimFromTracker(Player player, string json)
    {
        string name = CharacterKey(player), want = "";
        try
        {
            using (var doc = JsonDocument.Parse(json))
                if (doc.RootElement.TryGetProperty("n", out var n) && n.ValueKind == JsonValueKind.String) want = n.GetString() ?? "";
            var u = EndlessUnlocks.FirstOrDefault(x => x.Name == want);
            if (u.Name is null) { _mod.Log($"endlessstrand {name}: endless claim refused: unknown '{want}'"); return; }
            if (!Game.OwnHideout(player)) { await Say(player, "Claim Endless rewards in your hideout.", "Endless"); return; }
            if (EndlessBestOf(name) < u.Zone) { await Say(player, $"{u.Name} unlocks at Endless zone {u.Zone}.", "Endless"); return; }
            bool fresh;
            lock (_claimLock) fresh = ClaimsOf(name).Add(u.Name);
            if (!fresh) { _mod.Log($"endlessstrand {name}: endless claim refused: {u.Name} already claimed"); await PushState(player); return; }
            void Undo() { lock (_claimLock) ClaimsOf(name).Remove(u.Name); }
            if (Game.UniquesFor(player).Create(u.Name, Random.Shared) is not { } item)
            { Undo(); _mod.Log($"endlessstrand {name}: endless claim {u.Name}: not made"); await Say(player, $"{u.Name} could not be made (see the log).", "Endless"); return; }

            string where;
            bool reload = false;   // a brand-new tab: reload the hideout so it shows
            var items = Game.ItemsOf(player);
            var inv = items.AddStacked(PlayerInventories.MainInventory, item, Game.ShapeOf);
            if (inv.Added.Count + inv.Changed.Count > 0)
            {
                await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    items.NextRevision(PlayerInventories.MainInventory), [.. inv.Changed.Select(i => i.Id)], [.. inv.Changed, .. inv.Added]),
                    $"endless claim {u.Name}");
                where = "your inventory";
            }
            else
            {
                var stash = Game.PersonalStashOf(player);
                var tabs = Enumerable.Range(0, stash.Count).Where(t => stash.IsShownTab(t) && !stash.IsPublic(t) && stash.NameOf(t) == EndlessRewardsTab).ToList();
                AccountStash.Stacking? put = null;
                int tab = -1;
                foreach (var t in tabs)
                {
                    try { put = stash.AddStacked(t, item, Game.ShapeOf, out _); } catch { put = null; }
                    if (put is { Any: true }) { tab = t; break; }
                }
                bool made = false;
                if (tab < 0)
                {
                    tab = stash.AddTabs(7, 1, EndlessRewardsTab, 0x8a, 0x5c, 0xd4)[0];
                    made = true;
                    try { put = stash.AddStacked(tab, item, Game.ShapeOf, out _); } catch { put = null; }
                }
                if (put is not { Any: true })
                { Undo(); _mod.Log($"endlessstrand {name}: endless claim {u.Name}: no room"); await Say(player, $"No room for {u.Name}: clear some inventory space and claim again.", "Endless"); return; }
                // A tab made now reaches the client's tab list on the next area entry (0x21): only an existing tab gets the live change.
                if (!made) await Game.SendTabChange(player, stash, tab, [.. put.Changed.Select(c => c.Id)], [.. put.Changed, .. put.Added], "0x00bf Endless Strand: Endless reward");
                reload = made;
                where = made ? $"a new \"{EndlessRewardsTab}\" stash tab (your hideout reloads to show it)" : $"your \"{EndlessRewardsTab}\" stash tab";
            }
            SaveClaims();
            _mod.Log($"endlessstrand {name}: endless claim {u.Name} -> {where}: " + string.Join(", ", item.Mods.Select(m => $"{m.Hash}={string.Join("/", m.Values)}")));
            await Say(player, $"{u.Name} claimed: it's in {where}.", "Endless", "Success");
            await PushState(player);
            if (reload) _ = ClaimReload(player);
        }
        catch (Exception e) { _mod.Log($"endlessstrand {name}: endless claim failed: {e.GetBaseException().Message}"); }
    }

    // Dec 13 (design): a tab made now only reaches the client's tab list on the next area entry, so players thought the claim
    // was lost. A quick hideout reload shows it at once.
    async Task ClaimReload(Player player)
    {
        try
        {
            await Task.Delay(1500, _stopping);   // the toast first
            if (player.Closed || player.LeavingArea || !Game.OwnHideout(player)) return;
            _mod.Log($"endlessstrand {Name(player)}: endless claim: hideout reload for the new tab");
            await Game.WarpToHideout(player, "Endless Strand: new Endless Rewards tab");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: endless claim reload failed: {e.GetBaseException().Message}"); }
    }
}
