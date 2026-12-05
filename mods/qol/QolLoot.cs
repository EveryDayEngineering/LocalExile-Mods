using GameServer.Core.Protocol.Instance;

public sealed partial class QolMod
{
    LootFilter? _filter;

    /// <summary>The filter the client has chosen (production_Config.ini's item_filter, in the LocalExile config folder),
    /// read again when the choice or the file changes; null when none can be found.</summary>
    LootFilter? Filter(out string why)
    {
        why = "";
        string documents = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile");
        string root = _choices.Loot.FilterFolder.Trim().Length > 0 ? _choices.Loot.FilterFolder.Trim() : documents;
        string? chosen = null;
        foreach (string config in new[] { Path.Combine(root, "LocalExile", "production_Config.ini"), Path.Combine(root, "production_Config.ini") })
        {
            if (!File.Exists(config)) continue;
            chosen = File.ReadLines(config).Select(l => l.Trim()).Where(l => l.StartsWith("item_filter=", StringComparison.Ordinal))
                .Select(l => l["item_filter=".Length..].Trim()).FirstOrDefault();
            if (chosen is not null) break;
        }
        if (string.IsNullOrEmpty(chosen)) { why = "no loot filter is chosen in the game's options"; return null; }
        string name = chosen.TrimStart('|');
        string[] places = [Path.Combine(root, name), Path.Combine(root, "LocalExile", name), Path.Combine(root, "OnlineFilters", name)];
        string? path = places.FirstOrDefault(File.Exists);
        if (path is null) { why = $"the chosen filter \"{chosen}\" is not in {root}"; return null; }
        if (_filter is { } known && known.Path == path && known.Written == File.GetLastWriteTimeUtc(path)) return known;
        try { return _filter = LootFilter.Read(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = $"the filter cannot be read: {e.Message}"; return null; }
    }

    LootFilter.Facts FactsOf(Player player, ItemCatalog.BaseType type, Item item, int areaLevel, int mapTier)
    {
        var mods = Game.ItemsFor(player).Mods;
        var groups = new List<string>();
        int at = 0;
        string Letter(ItemSocket s) => s.Colour switch
        {
            SocketColour.Red => "R", SocketColour.Green => "G", SocketColour.Blue => "B", SocketColour.White => "W",
            SocketColour.Abyss => "A", SocketColour.Delve => "D", _ => "",
        };
        foreach (byte size in item.Links ?? [])
        {
            groups.Add(string.Concat(item.Sockets.Skip(at).Take(size).Select(Letter)));
            at += size;
        }
        if (at < item.Sockets.Count) groups.AddRange(item.Sockets.Skip(at).Select(Letter));
        return new(ClassName(type.Class), type.Name, item.Rarity, item.ItemLevel, type.DropLevel, areaLevel, item.StackSize,
            item.Quality, item.Identified, item.Corrupted, item.Mirrored, item.FracturedCount > 0, item.Synthesised, item.Vestigial,
            item.Sockets.Count, groups.Count == 0 ? 0 : groups.Max(g => g.Length), groups, type.Width, type.Height, mapTier,
            item.Influences, [.. item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => mods.ByHash(m.Hash)?.Name ?? "")],
            item.Mods.Any(m => m.Section == ModSection.Enchant), item.MemoryStrands,
            [.. item.Mods.Where(m => m.Section == ModSection.Implicit).Select(m => mods.ByHash(m.Hash)?.Name ?? "")],
            [.. item.Mods.Where(m => m.Section == ModSection.Enchant).Select(m => mods.ByHash(m.Hash)?.Name ?? "")]);
    }

    // ---- bring the loot the filter shows to the player's feet ----

    async Task BringLoot(Player player)
    {
        string why = "";
        var filter = _choices.Loot.IgnoreFilter ? null : Filter(out why);
        if (filter is null && !_choices.Loot.IgnoreFilter) { Tell(player, why + ": nothing brought (set ignoreFilter to bring everything)"); return; }
        var ground = player.Instance.Ground;
        var catalog = Game.ItemsFor(player);
        var stash = Game.StashOf(player);
        var me = Program.PlayerOf(player).Position;
        int areaLevel = Game.MapRunOf(player)?.Area.Tier is int runTier and > 0 ? 67 + Math.Min(runTier, 17) : ServerLevels.AreaLevel(player.Layout.Id);
        var rng = Game.AreaRng(player);
        var moved = new List<(uint Old, uint New, WorldItemObject Item)>();
        int hidden = 0;
        foreach (var (id, lying) in ground.All())
        {
            if (moved.Count >= _choices.Loot.MaxItems) break;
            if (catalog.ByHash(lying.Item.TypeHash) is not { } type) continue;
            var (by, shared) = ground.Origin(id);
            if (!shared && !ReferenceEquals(by, player)) continue;
            if (lying.PlayerDropped && !_choices.Loot.PlayerDropped) continue;
            bool gold = type.Class == ItemDrops.GoldClass;
            if (gold && !_choices.Loot.Gold) continue;
            double dx = lying.GridX - me.X, dy = lying.GridY - me.Y;
            if (dx * dx + dy * dy <= _choices.Loot.LeaveWithin * _choices.Loot.LeaveWithin) continue;
            if (filter is not null && !filter.Shows(FactsOf(player, type, lying.Item, areaLevel, MapTier(stash, type.Hash) ?? 0)))
            {
                hidden++;
                continue;
            }
            if (ground.Take(id, lying) is null) continue;
            var (x, y) = Game.ScatterDropPosition(player, me, rng);
            var there = lying with { GridX = x, GridY = y };
            uint newId = ground.Add(there, by, shared, justDropped: true);
            moved.Add((id, newId, there));
        }
        foreach (var (old, newId, there) in moved)
        {
            await Game.SendGroundItem(player, newId, there, $"qol: loot 0x{old:x} -> 0x{newId:x} at the player's feet", justDropped: true);
            await Game.SendWorldRemoval(player, old, $"qol: loot 0x{old:x} brought to the player");
        }
        Tell(player, moved.Count == 0 ? "no loot to bring" + (hidden > 0 ? $" ({hidden} hidden by the filter)" : "")
            : $"brought {moved.Count} item(s)" + (hidden > 0 ? $", left {hidden} the filter hides" : ""));
    }

    // ---- identify all filter-shown unidentified items on the ground in the current area/map ----

    async Task IdentifyGround(Player player)
    {
        string why = "";
        var filter = _choices.Loot.IgnoreFilter ? null : Filter(out why);
        if (filter is null && !_choices.Loot.IgnoreFilter) { Tell(player, why + ": nothing identified (set ignoreFilter to identify everything)"); return; }
        var ground = player.Instance.Ground;
        var catalog = Game.ItemsFor(player);
        var stash = Game.StashOf(player);
        int areaLevel = Game.MapRunOf(player)?.Area.Tier is int runTier and > 0 ? 67 + Math.Min(runTier, 17) : ServerLevels.AreaLevel(player.Layout.Id);
        bool partyArea = Program.InGame.Keys.Count(p => !p.Closed && ReferenceEquals(p.Instance, player.Instance)) > 1;
        var replaced = new List<(uint Old, uint New, WorldItemObject Item)>();
        int hidden = 0;
        foreach (var (id, lying) in ground.All())
        {
            if (!CanIdentify(lying.Item)) continue;
            if (catalog.ByHash(lying.Item.TypeHash) is not { } type) continue;
            var (by, shared) = ground.Origin(id);
            if (!shared && !ReferenceEquals(by, player)) continue;
            if (filter is not null && !filter.Shows(FactsOf(player, type, lying.Item, areaLevel, MapTier(stash, type.Hash) ?? 0)))
            {
                hidden++;
                continue;
            }
            if (ground.Take(id, lying) is null) continue;
            var updated = lying with { Item = lying.Item with { Identified = true } };
            // Solo: keep private to the player so Exciting Items' ground scanner will not re-roll it as a fresh drop
            // while BringLoot (F5) still sees it; in a party area, preserve shared visibility.
            uint newId = ground.Add(updated, partyArea ? by : player, shared: partyArea && shared, justDropped: false);
            replaced.Add((id, newId, updated));
        }
        foreach (var (old, newId, updated) in replaced)
        {
            await Game.SendGroundItem(player, newId, updated, $"qol: identified ground item 0x{old:x} -> 0x{newId:x}", justDropped: false);
            await Game.SendWorldRemoval(player, old, $"qol: replaced unidentified ground item 0x{old:x}");
        }
        Tell(player, replaced.Count == 0
            ? "no unidentified ground items shown by your filter" + (hidden > 0 ? $" ({hidden} hidden)" : "")
            : $"identified {replaced.Count} ground item(s)" + (hidden > 0 ? $", left {hidden} hidden by the filter" : ""));
    }

    // ---- auto-collect gold upon spawning (no ground drops) ----

    bool AutoCollectGoldOn(Player player) =>
        _autoGoldOn.TryGetValue(player.Character.Name ?? "", out bool on) ? on : _choices.Loot.AutoCollectGold;

    void HookAutoGold(string id)
    {
        GameEvents.Drops.Add(id, d =>
        {
            if (!AutoCollectGoldOn(d.Player) || !GameEvents.AllowsLoot(d.Player)) return;
            d.AddTransform(drops => InterceptGoldDrops(d.Player, drops));
        });
        if (typeof(GameEvents).GetField("ChestDrops")?.GetValue(null) is GameEvent<Action<Player, string, string, List<ItemDrops.Drop>>> chests)
            chests.Add(id, (player, _, _, drops) =>
            {
                if (!AutoCollectGoldOn(player) || !GameEvents.AllowsLoot(player)) return;
                InterceptGoldDrops(player, drops);
            });
        if (typeof(GameEvents).GetField("GroundItemPreparing")?.GetValue(null) is GameEvent<Func<Player, Item, Item>> preparing)
            preparing.Add(id, (player, item) =>
            {
                if (AutoCollectGoldOn(player) && Game.ItemsFor(player).ByHash(item.TypeHash)?.Class == ItemDrops.GoldClass)
                    Volatile.Write(ref StateOf(player).SawGroundGold, 1);
                return item;
            });
        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            FlushPendingGoldSilent(player);
            return Task.CompletedTask;
        });
    }

    void InterceptGoldDrops(Player player, List<ItemDrops.Drop> drops)
    {
        if (player.Closed || Game.HardcoreProgressBlocked(player)) return;
        long collected = 0;
        for (int i = drops.Count - 1; i >= 0; i--)
        {
            if (drops[i].Type.Class != ItemDrops.GoldClass) continue;
            collected += Math.Max(1, (int)drops[i].Item.StackSize);
            drops.RemoveAt(i);
        }
        if (collected > 0) Interlocked.Add(ref StateOf(player).PendingGold, collected);
    }

    void FlushPendingGoldSilent(Player player)
    {
        if (!_states.TryGetValue(player, out var state)) return;
        long pending = Interlocked.Exchange(ref state.PendingGold, 0);
        if (pending <= 0 || Game.HardcoreProgressBlocked(player)) return;
        try { Game.PersonalStashOf(player).AddGold(pending); }
        catch (Exception e) { _log($"auto-gold: failed to save {pending} gold on area leave: {e.Message}"); }
    }

    async Task FlushAutoGold(Player player, PlayerState state)
    {
        if (player.Closed || player.LeavingArea || Game.HardcoreProgressBlocked(player) || !GameEvents.AllowsLoot(player)) return;
        long added = 0;
        if (Interlocked.Exchange(ref state.SawGroundGold, 0) != 0 && AutoCollectGoldOn(player) && player.PlayerLife > 0)
        {
            // Only runs on the rare tick when gold was added directly to InstanceGround outside Drops/ChestDrops.
            var ground = player.Instance.Ground;
            List<uint>? removed = null;
            foreach (var (id, lying) in ground.All())
            {
                if (lying.PlayerDropped || !Game.IsGold(lying)) continue;
                var (by, shared) = ground.Origin(id);
                if (!shared && !ReferenceEquals(by, player)) continue;
                if (ground.Take(id, lying) is null) continue;
                added += Math.Max(1, (int)lying.Item.StackSize);
                (removed ??= []).Add(id);
            }
            if (removed is not null)
                foreach (uint id in removed)
                    await Game.SendWorldRemoval(player, id, $"qol: auto-collected ground gold 0x{id:x}");
        }
        added += Interlocked.Exchange(ref state.PendingGold, 0);
        if (added <= 0) return;
        uint total = Game.PersonalStashOf(player).AddGold(added);
        var here = player.Walk.Position(Game.AreaTime(player));
        int popupAmount = (int)Math.Min(added, int.MaxValue);
        byte[] packet =
        [
            .. InstanceEntities.Gold(total),
            .. InstanceEntities.WorldPopupIcon(here.X, here.Y, player.Id, Game.WorldPopupGoldCoin, popupAmount),
        ];
        await Program.Send(player, packet, $"qol: auto-collected {added} gold (total {total})");
    }

    // ---- open a portal without requiring a Portal Scroll ----

    async Task OpenFreePortal(Player player, PlayerState state)
    {
        if (!_choices.FreePortalKey) return;
        if (player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return;
        var now = DateTime.UtcNow;
        if (now - state.LastPortalAt < TimeSpan.FromMilliseconds(400)) return;
        state.LastPortalAt = now;
        var pos = Program.PlayerOf(player).Position;
        await GameEvents.RequestPortal(player, pos.X, pos.Y, "QoL portal keybind");
    }
}
