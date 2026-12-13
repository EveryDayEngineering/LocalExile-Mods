using GameServer.Core.World;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using LocalExile.Mods.PassiveLoadouts;
using Progression = GameServer.Core.World.Progression;

/// <summary>
/// Several named passive skill trees per character, as the Atlas keeps three: the active one is the character's own tree
/// (allocated, refunded and saved as always, and what its stats come from); switching stores that tree in its loadout and
/// puts the chosen loadout's nodes in its place, checked against the character's points and the tree as an allocation is,
/// saved in one write with the loadouts, then the stats are rebuilt and the client's tree is sent again (S→C 0x33).
/// The client has no passive-tree selector of its own (its tree selector is the Atlas window's, AtlasTrees.dat), so the
/// trees are picked with /tree.
/// </summary>
public sealed class PassiveLoadoutsMod : IMod
{
    const int MaxNameLength = 32;
    const int FixedTrees = 3;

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
    // One change at a time per character: a click and a typed command may arrive together.
    static readonly SemaphoreSlim Gate = new(1, 1);

    public void Load(IModContext mod)
    {
        _mod = mod;
        GameEvents.Command(mod.Manifest.Id, "tree",
            "/tree [list | <n|name> | rename [<n|name>] <name>] (3 passive & gear loadouts)",
            (player, args) => Run(player, args));
        // The LECE client half's tab bars on the passive tree and inventory windows.
        GameEvents.Packet(InstanceRulesets.ActionId).Add(mod.Manifest.Id, async (player, message) =>
        {
            if (await _bridge.Read(player, message) is not var (type, payload)) return false;
            string? outcome = type switch
            {
                nameof(LoadoutSwitch) when payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("index", out var i)
                    && i.TryGetInt32(out int index) => await Locked(() => Switch(player, (index + 1).ToString())),
                nameof(LoadoutRename) when payload.ValueKind == JsonValueKind.Object
                    && payload.TryGetProperty("index", out var rni) && rni.TryGetInt32(out int renameIndex)
                    && payload.TryGetProperty("name", out var rnn) && rnn.ValueKind == JsonValueKind.String
                    => await Locked(() => Rename(player, [(renameIndex + 1).ToString(), rnn.GetString() ?? ""])),
                _ => null,
            };
            if (outcome is not null) await Reply(player, outcome);
            await SendState(player, outcome);
            return true;
        });
    }

    static async Task<string> Locked(Func<Task<string>> change)
    {
        await Gate.WaitAsync();
        try { return await change(); }
        finally { Gate.Release(); }
    }

    Task SendState(Player player, string? message)
    {
        if (!_bridge.HasClient(player)) return Task.CompletedTask;
        var store = Current(player);
        return _bridge.SendState(player, store.Active, store.Trees.Take(FixedTrees).Select(t => t.Name), message);
    }

    async Task Run(Player player, string[] args)
    {
        string verb = args.Length == 0 ? "list" : args[0].ToLowerInvariant();
        if (verb == "list") { await Reply(player, List(player, Current(player))); return; }
        string outcome = await Locked(() => verb switch
        {
            "new" or "copy" or "remove" or "delete" => Task.FromResult("This edition uses 3 fixed loadouts; use /tree rename to rename them."),
            "rename" => Rename(player, args.Skip(1).ToArray()),
            _ => Switch(player, string.Join(' ', args)),
        });
        await Reply(player, outcome);
        await SendState(player, null);
    }

    static Task Reply(Player player, string text) => player.Commands?.Reply(text) ?? Task.CompletedTask;

    void Log(string text) => _mod?.Log(text);

    static string NextName(LoadoutStore store)
    {
        for (int n = store.Trees.Count + 1; ; n++)
            if (!store.Trees.Any(t => t.Name.Equals($"Tree {n}", StringComparison.OrdinalIgnoreCase))) return $"Tree {n}";
    }

    static string Asc(AscendancyProgress progress) =>
        progress.Selection is { } s ? $"{s.Family}/{s.Id}" : "";

    static bool IsTreeJewel(PassiveTree tree, int slot) => tree.CharmNodeForSlot(slot) is null;

    /// <summary>The character's own tree and worn gear as a loadout. Pass <paramref name="includeItems"/> = false when
    /// making a copy so physical jewels and gear are never duplicated.</summary>
    static Loadout Snapshot(Player player, string name, bool includeItems = true)
    {
        List<ushort> cluster = [];
        List<SavedJewel> jewels = [];
        List<SavedGear> gear = [];
        Dictionary<int, string> skillBar = [];
        ushort? attackInPlace = null;
        ushort? skillBarMask52 = null;
        Dictionary<string, string> skillBarMeta = [];
        if (includeItems)
        {
            var tree = PassivesFor(player);
            var mods = ItemsFor(player).Mods;
            var inv = ItemsOf(player);
            cluster = [.. player.Character.ClusterPassives];
            jewels =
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
            if (CharacterSaves.Load(CharacterName(player)) is { } save)
            {
                if (save.SkillBar is { Count: > 0 } sb) skillBar = new(sb);
                attackInPlace = save.AttackInPlaceSlots;
                skillBarMask52 = save.SkillBarMask52;
                if (save.ModuleData is { } md)
                    foreach (string key in SkillBarMetaKeys)
                        if (md.TryGetValue(key, out string? val) && val is not null) skillBarMeta[key] = val;
            }
        }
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
            SkillBar = skillBar,
            AttackInPlaceSlots = attackInPlace,
            SkillBarMask52 = skillBarMask52,
            SkillBarMeta = skillBarMeta,
        };
    }

    /// <summary>The saved loadouts, padded to 3 fixed trees so all 3 tabs are always ready.</summary>
    static LoadoutStore Current(Player player)
    {
        var store = LoadoutStore.Parse(CharacterSaves.ModuleData(CharacterName(player), LoadoutStore.Key))
            ?? new LoadoutStore { Active = 0, Trees = [Snapshot(player, "Tree 1")] };
        string asc = Asc(player.Character.MainAscendancy);
        while (store.Trees.Count < FixedTrees)
            store.Trees.Add(new Loadout { Name = NextName(store), Ascendancy = asc });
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

    static string? NameError(LoadoutStore store, string name, int? except = null)
    {
        if (name.Length == 0) return "Give the tree a name.";
        if (name.All(char.IsDigit)) return "A tree's name cannot be only a number (numbers pick trees by position).";
        if (store.Trees.Where((t, i) => i != except).Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return $"There is a tree named \"{name}\" already.";
        return null;
    }

    static string CleanName(string name)
    {
        string clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        // The client draws a line's text up to ": " as a speaker, so a name never holds one.
        clean = clean.Replace(": ", " ");
        return clean.Length > MaxNameLength ? clean[..MaxNameLength].TrimEnd() : clean;
    }

    static void Save(Player player, LoadoutStore store) =>
        CharacterSaves.ChangeModuleData(CharacterName(player), LoadoutStore.Key, _ => store.ToJson());

    Task<string> Rename(Player player, string[] args)
    {
        var store = Current(player);
        if (args.Length == 0) return Task.FromResult<string>("Usage: /tree rename [<n|name>] <new name>");
        // "/tree rename 2 Bossing" renames tree 2; "/tree rename Bossing" the active one; a first word naming a tree with
        // more words after it picks that tree.
        int index = store.Active;
        string[] words = args;
        if (args.Length > 1 && Find(store, args[0]) is int picked) { index = picked; words = args[1..]; }
        string name = CleanName(string.Join(' ', words));
        if (NameError(store, name, except: index) is { } error) return Task.FromResult<string>(error);
        string old = store.Trees[index].Name;
        store.Trees[index].Name = name;
        Save(player, store);
        Log($"{CharacterName(player)}: tree {index + 1} \"{old}\" renamed to \"{name}\"");
        return Task.FromResult<string>($"Tree {index + 1} \"{old}\" is now \"{name}\".");
    }

    async Task<string> Switch(Player player, string which)
    {
        var store = Current(player);
        if (Find(store, which) is not int index) return $"No tree \"{which}\". /tree lists them.";
        if (index == store.Active) return $"\"{store.Trees[index].Name}\" is the active tree already.";
        var target = store.Trees[index];
        var (error, notes) = await Apply(player, store, index);
        Log($"{CharacterName(player)}: switch to tree {index + 1} \"{target.Name}\": " +
            (error ?? $"{player.Character.Passives.Count} passives, {player.Character.MainAscendancy.Allocated.Count} ascendancy, " +
                $"life {player.Pools.Life}, mana {player.Pools.Mana}"));
        if (error is not null) return $"Cannot switch to \"{target.Name}\": {error}";
        return ($"Switched to tree {index + 1} \"{target.Name}\" ({player.Character.Passives.Count} passives)." +
            (notes.Count > 0 ? " " + string.Join(" ", notes) : ""));
    }

    /// <summary>Puts loadout <paramref name="index"/> in the character's tree: checks it as <c>ChangePassives</c> checks an
    /// allocation, saves the tree and the loadouts in one write, then publishes it as that does. Null, or why not.</summary>
    static async Task<(string? Error, List<string> Notes)> Apply(Player player, LoadoutStore store, int index)
    {
        var notes = new List<string>();
        var target = store.Trees[index];
        string character = CharacterName(player);
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        List<(byte Slot, Item Item)> targetJewels = [];
        foreach (var saved in target.Jewels)
        {
            try
            {
                var si = JsonSerializer.Deserialize<CharacterSaves.SavedItem>(saved.ItemJson, CharacterSaves.Opts)
                    ?? throw new InvalidDataException("empty jewel entry");
                targetJewels.Add((saved.Slot, CharacterSaves.FromSaved(si, catalog)));
            }
            catch (Exception e)
            {
                return ($"a saved jewel in socket {saved.Slot} could not be restored: {e.Message}", notes);
            }
        }
        var targetCluster = targetJewels.Count > 0 ? new HashSet<ushort>(target.ClusterPassives) : new HashSet<ushort>();
        var targetGearByRow = new Dictionary<byte, List<(byte X, byte Y, Item Item)>>();
        foreach (var saved in target.Gear)
        {
            if (!GearRows.Contains(saved.Row)) continue;
            try
            {
                var si = JsonSerializer.Deserialize<CharacterSaves.SavedItem>(saved.ItemJson, CharacterSaves.Opts)
                    ?? throw new InvalidDataException("empty gear entry");
                var item = CharacterSaves.FromSaved(si, catalog);
                if (!targetGearByRow.TryGetValue(saved.Row, out var list)) targetGearByRow[saved.Row] = list = [];
                list.Add((saved.X, saved.Y, item));
            }
            catch (Exception e)
            {
                return ($"a saved gear item in slot {saved.Row} could not be restored: {e.Message}", notes);
            }
        }
        bool hadClusterPassives = player.Character.ClusterPassives.Count > 0;
        bool jewelsChanged = false;
        bool ascendancyChanged = false;
        AscendancyCatalog.Definition? targetAscDef = null;
        IReadOnlyList<uint> removedJewelIds = [];
        IReadOnlyList<InventoryItem> addedJewels = [];
        List<(byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)> gearChanges = [];
        List<ushort> next;
        {
            var ascendancy = player.Character.MainAscendancy;
            byte baseClass = (byte)SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
            AscendancyIdentity? targetSelection = null;
            if (!string.IsNullOrEmpty(target.Ascendancy))
            {
                targetAscDef = Ascendancies.Choices(baseClass)
                    .FirstOrDefault(d => $"{d.Identity.Family}/{d.Identity.Id}" == target.Ascendancy);
                if (targetAscDef is null)
                    return ($"ascendancy \"{target.Ascendancy}\" is not available for this class.", notes);
                targetSelection = targetAscDef.Identity;
                try { AscendancyClientCompatibility.RequirePlayable(player, targetSelection); }
                catch (AscendancyRuleException e) { return (e.Message, notes); }
            }

            using var availability = AscendancyPolicies.Enter(player, targetSelection);
            var tree = PassivesFor(player);

            next = [.. target.Passives.Distinct()];
            foreach (ushort n in next)
                if (tree.Find(n) is not { IsAscendancy: false })
                    return ($"passive {n} is not an ordinary node of this character's tree.", notes);

            // Mastery effects: only for allocated masteries, valid for that wheel, and each effect once.
            var effects = new Dictionary<ushort, ushort>();
            foreach (var (node, effect) in target.Masteries)
                if (next.Contains(node) && tree.EffectsFor(node).Any(e => e.Hash == effect) && !effects.ContainsValue(effect))
                    effects[node] = effect;

            // Each loadout keeps its own ascendancy class and nodes; earned Labyrinth points stay on the character.
            var ascendancyNext = ascendancy with
            {
                Selection = targetSelection,
                Nodes = targetSelection is null ? [] : [.. target.AscendancyNodes.Distinct()],
            };
            if (ascendancyNext.Allocated.Count > 0)
            {
                try { Game.AscendancyRules.Validate(baseClass, ascendancyNext); }
                catch (AscendancyRuleException e) { return ($"its ascendancy passives do not fit: {e.Message}", notes); }
            }
            ascendancyChanged = Asc(ascendancy) != Asc(ascendancyNext);

            byte row = player.Character.DescendancyRow;
            var descendancyNext = new HashSet<ushort>();
            if (target.DescendancyNodes.Count > 0)
            {
                if (target.DescendancyRow != row)
                    notes.Add("Its second ascendancy layer's passives belong to another choice and were left out.");
                else
                {
                    descendancyNext = [.. target.DescendancyNodes];
                    try
                    {
                        Descendancies.Validate(row, descendancyNext, Game.AscendancyRules.SpentPoints(baseClass, ascendancyNext),
                            ascendancyNext.EarnedPoints, DescendancyCatalog.BonusPoints(row));
                    }
                    catch (AscendancyRuleException e) { return ($"its second ascendancy layer does not fit: {e.Message}", notes); }
                }
            }

            int points = Progression.PassivePoints(player.Pools.Level) + player.Character.ExtraPassivePoints + QuestPassivePoints(player);
            int budget = points + tree.PointsGranted(next) + Game.AscendancyRules.OrdinaryPointsGranted(baseClass, ascendancyNext);
            if (next.Count + targetCluster.Count > budget)
                return ($"it needs {next.Count + targetCluster.Count} passive points ({next.Count} passives, {targetCluster.Count} cluster jewel passives) and the character has {budget}.", notes);

            // Snapshot the leaving tree (including its socketed tree jewels, cluster passives, and worn gear) before swapping rows.
            var currentRow = items.Items(PlayerInventories.PassiveJewels).ToList();
            var previousEntries = currentRow.Select(i => (i.X, i.Y, i.Item)).ToList();
            var charms = currentRow.Where(i => !IsTreeJewel(tree, i.X)).Select(i => (i.X, i.Y, i.Item)).ToList();
            bool hadTreeJewels = currentRow.Count > charms.Count;
            jewelsChanged = hadTreeJewels || targetJewels.Count > 0;
            var nextEntries = charms.Concat(targetJewels.Select(j => (j.Slot, (byte)0, j.Item))).ToList();

            var previousGearByRow = new Dictionary<byte, List<(byte X, byte Y, Item Item)>>();
            foreach (byte gr in GearRows)
            {
                var cur = items.Items(gr);
                bool hasTarget = targetGearByRow.TryGetValue(gr, out var tgt) && tgt.Count > 0;
                if (cur.Count > 0 || hasTarget)
                    previousGearByRow[gr] = [.. cur.Select(i => (i.X, i.Y, i.Item))];
            }

            store.Trees[store.Active] = Snapshot(player, store.Trees[store.Active].Name);
            store.Active = index;
            var sourcesBefore = CaptureGemSourceRowsLocked(player);
            try
            {
                Saves.Atomically(() =>
                {
                    if (jewelsChanged)
                        (removedJewelIds, addedJewels) = items.ReplaceRow(PlayerInventories.PassiveJewels, nextEntries);
                    foreach (byte gr in previousGearByRow.Keys)
                    {
                        var nextGear = targetGearByRow.TryGetValue(gr, out var list) ? list : [];
                        var (rem, add) = items.ReplaceRow(gr, nextGear);
                        if (rem.Count > 0 || add.Count > 0) gearChanges.Add((gr, rem, add));
                    }
                    ValidateOrdinaryPassives(player, next, ascendancyNext);
                    CharacterSaves.SetMainAscendancy(character, ascendancyNext, next, effects, expected: player.Character.SavedPassiveProgress);
                    if (row != 0 || descendancyNext.Count > 0 || player.Character.DescendancyNodes.Count > 0)
                        CharacterSaves.SetDescendancy(character, row, descendancyNext,
                            expectedRow: row, expectedNodes: player.Character.DescendancyNodes);
                    if (hadClusterPassives || targetCluster.Count > 0)
                        CharacterSaves.SetClusterPassives(character, targetCluster);
                    CharacterSaves.ChangeModuleData(character, LoadoutStore.Key, _ => store.ToJson());
                    if ((target.SkillBar.Count > 0 || target.Gear.Count == 0) && CharacterSaves.Load(character) is { } updatedSave)
                    {
                        var md = updatedSave.ModuleData is null
                            ? new Dictionary<string, string>()
                            : new Dictionary<string, string>(updatedSave.ModuleData);
                        foreach (string key in SkillBarMetaKeys)
                        {
                            if (target.SkillBarMeta.TryGetValue(key, out string? val)) md[key] = val;
                            else md.Remove(key);
                        }
                        CharacterSaves.Write(character, updatedSave with
                        {
                            SkillBar = target.SkillBar.Count > 0 ? new Dictionary<int, string>(target.SkillBar) : new Dictionary<int, string>(),
                            AttackInPlaceSlots = target.AttackInPlaceSlots,
                            SkillBarMask52 = target.SkillBarMask52,
                            ModuleData = md,
                        });
                    }
                });
            }
            catch (Exception e) when (e is AscendancyRuleException or PassiveProgressConflictException)
            {
                if (jewelsChanged) items.ReplaceRow(PlayerInventories.PassiveJewels, previousEntries);
                foreach (var (gr, prev) in previousGearByRow) items.ReplaceRow(gr, prev);
                return (e.Message, notes);
            }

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
        // Clear old cluster passives on the client before 0x00bf drops their cluster graphs, then swap jewels, then send
        // the full new tree (with any new cluster graphs already mounted).
        if (jewelsChanged && hadClusterPassives)
        {
            var savedCluster = player.Character.ClusterPassives;
            player.Character.ClusterPassives = [];
            await SendPassives(player);
            player.Character.ClusterPassives = savedCluster;
        }
        if (jewelsChanged)
        {
            await Send(player, InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(PlayerInventories.PassiveJewels),
                items.NextRevision(PlayerInventories.PassiveJewels), removedJewelIds, addedJewels),
                $"0x00bf passive jewels swap (-{removedJewelIds.Count}/+{addedJewels.Count})");
        }
        foreach (var (gr, rem, add) in gearChanges)
        {
            await Send(player, InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(gr), items.NextRevision(gr), rem, add),
                $"0x00bf loadout gear row {gr} (-{rem.Count}/+{add.Count})");
        }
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
        return (null, notes);
    }
}
