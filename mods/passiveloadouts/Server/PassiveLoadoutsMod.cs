using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using LocalExile.Mods.PassiveLoadouts;

/// <summary>Only the active tree is live. A switch exchanges it and its items with an inactive slot.</summary>
public sealed partial class PassiveLoadoutsMod : IMod
{
    const int FixedTrees = PassiveLoadoutsProtocol.Count;

    static readonly byte[] GearRows =
    [
        PlayerInventories.BodyArmour,
        PlayerInventories.Weapon1,
        PlayerInventories.Offhand1,
        PlayerInventories.Helmet,
        PlayerInventories.Amulet,
        PlayerInventories.Ring1,
        PlayerInventories.Ring2,
        PlayerInventories.Gloves,
        PlayerInventories.Boots,
        PlayerInventories.Belt,
        PlayerInventories.Flask,
        PlayerInventories.Weapon2,
        PlayerInventories.Offhand2,
        PlayerInventories.Ring3,
    ];

    static readonly string[] SkillBarMetaKeys =
    [
        "Game.SkillBar.Unassigned",
        "Game.SkillBar.Unassigned.Set2",
        "Game.SkillBar.AttackInPlace.Set2",
        "Game.SkillBar.Mask52.Set2",
    ];

    IModContext? _mod;
    readonly ClientBridge _bridge = new();
    readonly ConditionalWeakTable<Player, SemaphoreSlim> _gates = new();

    public void Load(IModContext mod)
    {
        _mod = mod;
        GameEvents.Command(mod.Manifest.Id, "tree",
            "/tree [list | <n|name> | rename [<n|name>] <name>] (3 passive & gear loadouts)",
            (player, args) => Run(player, args));
        GameEvents.Packet(InstanceRulesets.ActionId).Add(mod.Manifest.Id, async (player, message) =>
        {
            if (await _bridge.Read(player, message) is not var (type, payload)) return false;
            if (type == nameof(LoadoutsRequest)) await Run(player, [], requestOnly: true);
            else
            {
                string slot = (payload.GetProperty("index").GetInt32() + 1).ToString();
                await Run(player, type == nameof(LoadoutSwitch) ? [slot] : ["rename", slot, payload.GetProperty("name").GetString()!]);
            }
            return true;
        });
    }

    async Task Run(Player player, string[] args, bool requestOnly = false)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var gate = _gates.GetValue(player, static _ => new(1, 1));
        if (!gate.Wait(0)) return;
        try
        {
            var store = Current(player);
            string? outcome = null;
            if (!requestOnly)
            {
                outcome = args.FirstOrDefault()?.ToLowerInvariant() switch
                {
                    null or "list" => List(player, store),
                    "rename" => Rename(player, store, args[1..]),
                    _ => await Switch(player, store, string.Join(' ', args)),
                };
                if (!player.LeavingArea) await Reply(player, outcome);
            }
            if (_bridge.HasClient(player))
                await _bridge.SendState(player, store.Active, store.Trees.Select(t => t.Name), outcome);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or FormatException or OverflowException or KeyNotFoundException
            or InvalidOperationException or AscendancyRuleException)
        {
            Log($"Loadout error for {player.Character.Id}: {e}");
            await Reply(player, "Loadout operation failed. Check the Gateway log before retrying.");
        }
        finally { gate.Release(); }
    }

    static Task Reply(Player player, string text) => player.Commands?.Reply(text) ?? Task.CompletedTask;

    void Log(string text) => _mod?.Log(text);

    static string Asc(AscendancyProgress progress) =>
        progress.Selection is { } s ? $"{s.Family}/{s.Id}" : "";

    static bool IsTreeJewel(PassiveTree tree, int slot) => tree.CharmNodeForSlot(slot) is null;

    static Loadout Snapshot(Player player, string name)
    {
        List<SavedGear> gear = [];
        Dictionary<string, string> skillBarMeta = [];
        var tree = PassivesFor(player);
        var mods = ItemsFor(player).Mods;
        var inv = ItemsOf(player);
        List<ushort> cluster = [.. player.Character.ClusterPassives];
        List<SavedJewel> jewels =
        [
            .. inv.Items(PlayerInventories.PassiveJewels)
                .Where(i => IsTreeJewel(tree, i.X))
                .OrderBy(i => i.X)
                .Select(i => new SavedJewel(i.X, JsonSerializer.Serialize(CharacterSaves.ToSaved(i.Item, mods), CharacterSaves.Opts)))
        ];
        foreach (byte row in GearRows)
        {
            foreach (var i in inv.Items(row).OrderBy(x => x.X).ThenBy(x => x.Y))
                gear.Add(new SavedGear(row, i.X, i.Y, JsonSerializer.Serialize(CharacterSaves.ToSaved(i.Item, mods), CharacterSaves.Opts)));
        }
        var save = CharacterSaves.Load(CharacterName(player)) ?? throw new InvalidDataException("Missing character save.");
        if (save.ModuleData is { } md)
            foreach (string key in SkillBarMetaKeys)
                if (md.TryGetValue(key, out string? val) && val is not null) skillBarMeta[key] = val;
        return new()
        {
            Name = name,
            Passives = [.. player.Character.Passives],
            Masteries = new(player.Character.MasteryEffects),
            Ascendancy = Asc(player.Character.MainAscendancy),
            AscendancyNodes = [.. player.Character.MainAscendancy.Allocated],
            DescendancyRow = player.Character.DescendancyRow,
            DescendancyNodes = [.. player.Character.DescendancyNodes],
            ClusterPassives = cluster,
            Jewels = jewels,
            Gear = gear,
            SkillBar = new(save.SkillBar ?? []),
            AttackInPlaceSlots = save.AttackInPlaceSlots,
            SkillBarMask52 = save.SkillBarMask52,
            SkillBarMeta = skillBarMeta,
        };
    }

    /// <summary>The saved loadouts, padded to 3 fixed trees so all 3 tabs are always ready.</summary>
    static LoadoutStore Current(Player player)
    {
        var store = LoadoutFiles.For(player).Read();
        string asc = Asc(player.Character.MainAscendancy);
        if (store.Trees.Count == 0)
            for (int i = 1; i <= FixedTrees; i++)
                store.Trees.Add(new Loadout { Name = $"Tree {i}", Ascendancy = asc });
        return store;
    }

    static string List(Player player, LoadoutStore store)
    {
        byte baseClass = (byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
        var choices = Ascendancies.Choices(baseClass);
        var lines = new List<string> { "Passive trees (/tree <n|name> to switch):" };
        for (int i = 0; i < store.Trees.Count; i++)
        {
            var tree = i == store.Active ? Snapshot(player, store.Trees[i].Name) : store.Trees[i];
            string ascName = !string.IsNullOrEmpty(tree.Ascendancy)
                && choices.FirstOrDefault(d => $"{d.Identity.Family}/{d.Identity.Id}" == tree.Ascendancy) is { } def
                ? $" ({def.Name})" : "";
            string ascendancy = tree.AscendancyNodes.Count + tree.DescendancyNodes.Count is int a and > 0 ? $", {a} ascendancy" : "";
            string jewels = tree.Jewels.Count > 0 ? $", {tree.Jewels.Count} jewel{(tree.Jewels.Count == 1 ? "" : "s")}" : "";
            string gear = tree.Gear.Count > 0 ? $", {tree.Gear.Count} gear" : "";
            lines.Add($"{i + 1}. {tree.Name}{ascName} - {tree.Passives.Count + tree.ClusterPassives.Count} passives{ascendancy}{jewels}{gear}{(i == store.Active ? " (active)" : "")}");
        }
        return string.Join('\n', lines);
    }

    static int? Find(LoadoutStore store, string which)
    {
        which = which.Trim();
        if (int.TryParse(which, out int n)) return n >= 1 && n <= store.Trees.Count ? n - 1 : null;
        int i = store.Trees.FindIndex(t => t.Name.Equals(which, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? i : null;
    }

    string Rename(Player player, LoadoutStore store, string[] args)
    {
        if (args.Length == 0) return "Usage: /tree rename [<n|name>] <new name>";
        int index = store.Active;
        string name = string.Join(' ', args).Trim();
        if (args.Length > 1 && int.TryParse(args[0], out _))
        {
            if (Find(store, args[0]) is not int picked) return "Choose tree 1, 2 or 3.";
            index = picked;
            name = string.Join(' ', args[1..]).Trim();
        }
        else
        {
            for (int n = Math.Min(args.Length - 1, PassiveLoadoutsProtocol.MaxNameLength); n > 0; --n)
                if (Find(store, string.Join(' ', args[..n])) is int picked)
                {
                    index = picked;
                    name = string.Join(' ', args[n..]).Trim();
                    break;
                }
        }
        if (!PassiveLoadoutsProtocol.ValidName(name))
            return "Use up to 32 letters, digits, spaces, hyphens or underscores, including a letter. List and rename are reserved.";
        if (store.Trees.Where((_, i) => i != index).Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return "That name is already in use.";
        string old = store.Trees[index].Name;
        if (old == name) return "That tree already has this name.";
        store.Trees[index].Name = name;
        LoadoutFiles.For(player).Commit(player, store);
        return $"Tree {index + 1} \"{old}\" is now \"{name}\".";
    }

    async Task<string> Switch(Player player, LoadoutStore store, string which)
    {
        if (Find(store, which) is not int index) return $"No tree \"{which}\". /tree lists them.";
        if (index == store.Active) return $"\"{store.Trees[index].Name}\" is the active tree already.";
        var target = store.Trees[index];
        if (player.PlayerLife == 0 || HardcoreProgressBlocked(player)) return "Cannot switch while dead.";
        if (player.Trade is not null || ItemsOf(player).Items(PlayerInventories.Cursor).Count != 0 || ItemsOf(player).Offered().Count != 0)
            return "Empty the cursor and finish trading before switching.";
        string? error;
        try { error = await Apply(player, store, index); }
        catch (Exception e) when (store.Active != index && e is (AscendancyRuleException or PassiveProgressConflictException))
        {
            error = e.Message;
        }
        Log($"{CharacterName(player)}: switch to tree {index + 1} \"{target.Name}\": " +
            (error ?? $"{player.Character.Passives.Count} passives, {player.Character.MainAscendancy.Allocated.Count} ascendancy, " +
                $"life {player.Pools.Life}, mana {player.Pools.Mana}"));
        if (error is not null) return $"Cannot switch to \"{target.Name}\": {error}";
        return $"Switched to tree {index + 1} \"{target.Name}\" ({player.Character.Passives.Count} passives).";
    }

    static bool LockedItem(Item item) => item.Stolen || item.Reservation is not null || item.MercenaryLocked
        || item.OriginalItem is not null || item.Sockets.Any(s => s.Gem is { } gem && LockedItem(gem));

    /// <summary>Puts loadout <paramref name="index"/> in the character's tree: checks it as <c>ChangePassives</c> checks an
    /// allocation, saves the tree and the loadouts in one write, then publishes it as that does. Null, or why not.</summary>
    static async Task<string?> Apply(Player player, LoadoutStore store, int index)
    {
        var target = store.Trees[index];
        string character = CharacterName(player);
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        long mutations = items.Mutations;
        var expected = player.Character.SavedPassiveProgress;
        if (expected is null) return "the character is still loading.";
        Item Restore(string json)
        {
            var saved = JsonSerializer.Deserialize<CharacterSaves.SavedItem>(json, CharacterSaves.Opts)
                ?? throw new InvalidDataException("Missing saved item.");
            if (catalog.ByHash(saved.Type) is null) throw new InvalidDataException("Unknown saved item.");
            return CharacterSaves.FromSaved(saved, catalog);
        }

        var targetJewels = target.Jewels.Select(j => (j.Slot, Item: Restore(j.ItemJson))).ToList();
        var targetCluster = target.ClusterPassives.ToHashSet();
        var targetGearByRow = new Dictionary<byte, List<(byte X, byte Y, Item Item)>>();
        var preview = new PlayerInventories();
        foreach (var saved in target.Gear.OrderBy(g => g.Row))
        {
            var item = Restore(saved.ItemJson);
            if (!GearRows.Contains(saved.Row) || !item.Identified || LockedItem(item)
                || preview.PlaceIncoming(saved.Row, saved.X, saved.Y, item, ShapeOf, out _, allowDisplace: false)
                    is not { } placement || placement.Row != saved.Row || placement.Placed.X != saved.X || placement.Placed.Y != saved.Y)
                return "invalid saved equipment placement.";
            if (!targetGearByRow.TryGetValue(saved.Row, out var list)) targetGearByRow[saved.Row] = list = [];
            list.Add((saved.X, saved.Y, item));
        }
        bool hadClusterPassives = player.Character.ClusterPassives.Count > 0;
        bool jewelsChanged;
        bool ascendancyChanged;
        AscendancyCatalog.Definition? targetAscDef = null;
        IReadOnlyList<uint> removedJewelIds = [];
        IReadOnlyList<InventoryItem> addedJewels = [];
        List<(byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)> gearChanges = [];
        List<ushort> next;
        // Charge gain and flask use can run on other tasks. Keep their row revisions ordered through the send.
        if (!player.FlaskBarGate.Wait(0)) return "the flask bar is busy. Try again.";
        try
        {
            // AscendancyPolicies.Enter can acquire a thread-affine lock. End its scope before the first await.
            {
                var ascendancy = player.Character.MainAscendancy;
                byte baseClass = (byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
                // A slot created before the first Lab must not turn an ascended character back into a first-time choice.
                AscendancyIdentity? targetSelection = ascendancy.Selection;
                if (target.Ascendancy.Length == 0 && target.AscendancyNodes.Count != 0)
                    return "ascendancy nodes have no saved class.";
                if (!string.IsNullOrEmpty(target.Ascendancy))
                {
                    targetAscDef = Ascendancies.Choices(baseClass)
                        .FirstOrDefault(d => $"{d.Identity.Family}/{d.Identity.Id}" == target.Ascendancy);
                    if (targetAscDef is null)
                        return $"ascendancy \"{target.Ascendancy}\" is not available for this class.";
                    targetSelection = targetAscDef.Identity;
                }
                if (targetSelection is not null) AscendancyClientCompatibility.RequirePlayable(player, targetSelection);

                using var availability = AscendancyPolicies.Enter(player, targetSelection);
                var tree = PassivesFor(player);

                next = [.. target.Passives];
                foreach (ushort n in next)
                    if (tree.Find(n) is not { IsAscendancy: false })
                        return $"passive {n} is not an ordinary node of this character's tree.";

                var effects = new Dictionary<ushort, ushort>(target.Masteries);
                foreach (var (node, effect) in effects)
                    if (!next.Contains(node) || tree.Find(node) is not { IsMastery: true }
                        || !tree.EffectsFor(node).Any(e => e.Hash == effect))
                        return "invalid mastery effect.";
                if (effects.Values.Distinct().Count() != effects.Count
                    || next.Any(n => tree.Find(n) is { IsMastery: true } && !effects.ContainsKey(n)))
                    return "duplicate or missing mastery effect.";

                var ascendancyNext = ascendancy with { Selection = targetSelection, Nodes = [.. target.AscendancyNodes] };
                Game.AscendancyRules.Validate(baseClass, ascendancyNext);
                ascendancyChanged = Asc(ascendancy) != Asc(ascendancyNext);
                byte row = player.Character.DescendancyRow;
                var descendancyNext = target.DescendancyNodes.ToHashSet();
                if (descendancyNext.Count > 0)
                {
                    if (target.DescendancyRow != row) return "the second ascendancy choice changed.";
                    Descendancies.Validate(row, descendancyNext, Game.AscendancyRules.SpentPoints(baseClass, ascendancyNext),
                        ascendancyNext.EarnedPoints, DescendancyCatalog.BonusPoints(row));
                }

                var ordinary = next.ToHashSet();
                var bypass = AllocationBypassNodes(ordinary, targetJewels, catalog.Mods, tree);
                ValidateOrdinaryPassives(player, next, ascendancyNext, bypass);
                int budget = PassiveState(player).Points + tree.PointsGranted(next)
                    + Game.AscendancyRules.OrdinaryPointsGranted(baseClass, ascendancyNext);
                if (next.Count + targetCluster.Count > budget)
                    return $"it needs {next.Count + targetCluster.Count} passive points and the character has {budget}.";
                if (ValidateSockets(tree, ordinary, targetCluster, targetJewels, catalog, player.Pools.Level) is { } refusal)
                    return refusal;

                // Snapshot the leaving tree (including its socketed tree jewels, cluster passives, and worn gear) before swapping rows.
                var currentRow = items.Items(PlayerInventories.PassiveJewels).ToList();
                var charms = currentRow.Where(i => !IsTreeJewel(tree, i.X)).Select(i => (i.X, i.Y, i.Item)).ToList();
                if (charms.Any(c => tree.CharmNodeForSlot(c.X) is not ushort node
                    || (!ordinary.Contains(node) && !descendancyNext.Contains(node))))
                    return "remove charms whose sockets are missing from the target tree first.";
                jewelsChanged = currentRow.Count > charms.Count || targetJewels.Count > 0;
                var nextEntries = charms.Concat(targetJewels.Select(j => (j.Slot, (byte)0, j.Item))).ToList();
                if (GearRows.SelectMany(gr => items.Items(gr)).Any(i => !i.Item.Identified || LockedItem(i.Item))
                    || currentRow.Any(i => LockedItem(i.Item)))
                    return "remove unidentified, reserved, stolen, locked or transformed items before switching.";
                foreach (var jewel in currentRow)
                    if (PassiveJewelRefusal(player, jewel.X, jewel.Y, jewel.Item) is { } why) return why;
                var leaving = Snapshot(player, store.Trees[store.Active].Name);
                if (leaving.Passives.Any(n => tree.Find(n) is { IsMastery: true } && !leaving.Masteries.ContainsKey(n)))
                    return "choose a mastery effect or refund the incomplete mastery first.";
                if (ValidateSockets(tree, player.Character.Passives.ToHashSet(), player.Character.ClusterPassives,
                    currentRow.Where(i => IsTreeJewel(tree, i.X)).Select(i => (i.X, i.Item)).ToList(), catalog, player.Pools.Level) is not null)
                    return "remove unsupported cluster allocations or jewels before leaving this tree.";
                // Publish only after commit. A conflict must leave the outgoing slot selected in the UI.
                var pending = new LoadoutStore { Active = index, Trees = [.. store.Trees], Reference = store.Reference };
                pending.Trees[store.Active] = leaving;
                pending.Trees[index] = new Loadout { Name = target.Name };
                var sourcesBefore = CaptureGemSourceRowsLocked(player);
                LoadoutFiles.For(player).Commit(player, pending, () =>
                {
                    if (player.Trade is not null || player.PlayerLife == 0 || items.Mutations != mutations
                        || !ReferenceEquals(items, PlayerInventories.Current(character))
                        || items.Offered().Count != 0 || items.Items(PlayerInventories.Cursor).Count != 0)
                        throw new PassiveProgressConflictException();
                    var save = CharacterSaves.Load(character);
                    if (save is null || !ReferenceEquals(expected, player.Character.SavedPassiveProgress)
                        || !player.Character.ClusterPassives.SetEquals(leaving.ClusterPassives)
                        || !player.Character.ClusterPassives.SetEquals(save.ClusterPassives ?? [])
                        || !player.Character.DescendancyNodes.SetEquals(leaving.DescendancyNodes)
                        || player.Character.DescendancyRow != row)
                        throw new PassiveProgressConflictException();
                    CharacterSaves.SetMainAscendancy(character, ascendancyNext, next, effects, expected: expected);
                    CharacterSaves.SetDescendancy(character, row, descendancyNext,
                        expectedRow: row, expectedNodes: player.Character.DescendancyNodes);
                    CharacterSaves.SetClusterPassives(character, targetCluster);
                    if (target.Count > 0 && HasPassiveFreeReset(player)) SetPassiveFreeReset(player, false);

                    if (jewelsChanged)
                    {
                        (removedJewelIds, addedJewels) = items.ReplaceRow(PlayerInventories.PassiveJewels, nextEntries);
                        if (removedJewelIds.Count != currentRow.Count || addedJewels.Count != nextEntries.Count)
                            throw new PassiveProgressConflictException();
                    }
                    foreach (byte gr in GearRows)
                    {
                        var nextGear = targetGearByRow.GetValueOrDefault(gr) ?? [];
                        int before = items.Items(gr).Count;
                        if (before == 0 && nextGear.Count == 0) continue;
                        var (rem, add) = items.ReplaceRow(gr, nextGear);
                        if (rem.Count != before || add.Count != nextGear.Count) throw new PassiveProgressConflictException();
                        gearChanges.Add((gr, rem, add));
                    }
                    var updatedSave = CharacterSaves.Load(character) ?? throw new PassiveProgressConflictException();
                    var md = new Dictionary<string, string>(updatedSave.ModuleData ?? []);
                    foreach (string key in SkillBarMetaKeys)
                    {
                        if (target.SkillBarMeta.TryGetValue(key, out string? val)) md[key] = val;
                        else md.Remove(key);
                    }
                    CharacterSaves.Write(character, updatedSave with
                    {
                        SkillBar = new(target.SkillBar),
                        AttackInPlaceSlots = target.AttackInPlaceSlots,
                        SkillBarMask52 = target.SkillBarMask52,
                        ModuleData = md,
                    });
                });

                store.Active = pending.Active;
                store.Trees = pending.Trees;
                store.Reference = pending.Reference;
                player.Character.MainAscendancy = ascendancyNext;
                player.Character.DescendancyNodes = descendancyNext;
                AscendancyPolicies.SelectionChanged(player);
                player.Character.MasteryEffects = effects;
                player.Character.Passives = next;
                player.Character.ClusterPassives = targetCluster;
                player.Character.SavedPassiveProgress = new(ascendancyNext, next, effects, player.Character.RefundPoints);
                using (new PlayerStatScope(player, fresh: true))
                    RecomputePoolsAndSpeed(player);
                ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                using (new PlayerStatScope(player, fresh: true))
                {
                    player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
                    player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
                }
            }
            foreach (var (gr, rem, add) in gearChanges)
                if (gr == PlayerInventories.Flask) await SendGearRow(gr, rem, add);
        }
        finally { player.FlaskBarGate.Release(); }

        Task SendGearRow(byte gr, IReadOnlyList<uint> rem, IReadOnlyList<InventoryItem> add) =>
            Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(gr), items.NextRevision(gr), rem, add),
                $"0x00bf loadout gear row {gr} (-{rem.Count}/+{add.Count})");

        // Clear old cluster passives on the client before 0x00bf drops their cluster graphs, then swap jewels, then send
        // the full new tree (with any new cluster graphs already mounted).
        if (jewelsChanged && hadClusterPassives)
        {
            var savedCluster = player.Character.ClusterPassives;
            byte[] clear;
            try
            {
                player.Character.ClusterPassives = [];
                clear = PassivesMessage(player).Bytes;
            }
            finally { player.Character.ClusterPassives = savedCluster; }
            await Send(player, clear, "0x0033 clear previous cluster nodes");
        }
        if (jewelsChanged)
        {
            await Send(player, InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(PlayerInventories.PassiveJewels),
                items.NextRevision(PlayerInventories.PassiveJewels), removedJewelIds, addedJewels),
                $"0x00bf passive jewels swap (-{removedJewelIds.Count}/+{addedJewels.Count})");
        }
        foreach (var (gr, rem, add) in gearChanges)
            if (gr != PlayerInventories.Flask) await SendGearRow(gr, rem, add);
        if (gearChanges.Count > 0)
        {
            await SendEquipment(player, items);
            if (gearChanges.Any(c => c.Row == PlayerInventories.Flask))
            {
                await ReconcileTincturesAfterFlaskBarChange(player);
                await RefreshMagebloodFlasks(player);
            }
        }
        await SendCharacterStats(player, PlayerStatChange.Build);
        await Send(player, [], "0x01c1/0x01c2 passive buffs (passive loadout)", atGate: () => ForbiddenPassives.PassiveBuffPresentation(player));
        await SendFortification(player);
        await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (passive loadout)");
        await SendPassives(player);
        await CheckPassiveAchievements(player, next);
        if (jewelsChanged)
        {
            await SendPassiveJewelStats(player);
            await GameEvents.RunInventoryChanged(player, PlayerInventories.PassiveJewels);
        }
        foreach (var (gr, _, _) in gearChanges)
            await GameEvents.RunInventoryChanged(player, gr);
        if (ascendancyChanged)
            await ChangeArea(player, AscendancyReload(player), $"passive loadout ascendancy {targetAscDef?.Name ?? "none"}");
        else
            await RestoreSkillBarAfterActorUpdate(player, force: true);
        return null;
    }
}
