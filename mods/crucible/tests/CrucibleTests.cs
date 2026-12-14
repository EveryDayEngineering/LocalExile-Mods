using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Modules.Crucible;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

public sealed class CrucibleTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public void Crucible_wire_packets_unidentified_foreseeing_and_saves_round_trip()
    {
        var previousLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        string owner = $"crucible-wire-{Guid.NewGuid():N}";
        TestEnvironment.OpenOwnSaves($"crucible-wire-{Guid.NewGuid():N}");
        try
        {
            GameEvents.ItemModsWire.Add(owner, CrucibleTreeStorage.ResolveWire);
            GameEvents.ItemExtraMods.Add(owner, CrucibleTreeStorage.ResolveExtraMods);

            var catalog = Program.Items;
            var mods = catalog.Mods;

            // 1. Mods bit-7 wire layout: unrevealed (HasTree = false) and revealed (HasTree = true).
            var unrevealedTree = new WeaponPassiveTreeState(BalanceItemLevel: 68, Experience: 1234, HasTree: false);
            var unrevealedWire = CrucibleTreeStorage.WithTree(
                new Item(1, ["Mods"], 0) { ItemLevel = 68, MemoryStrands = 0x11, Intangibility = 0x22 },
                unrevealedTree, mods);
            Assert.Equal(
                "01000000" + "0000" + "44" + "00" + "8000" + "0800" + "00" +
                "44000000" + "D2040000" + "00" + "11" + "22",
                Convert.ToHexString(unrevealedWire.Payload()));

            int w0 = WeaponPassiveTreeState.BitIndex(0, 0), w1 = WeaponPassiveTreeState.BitIndex(1, 0), w4 = WeaponPassiveTreeState.BitIndex(2, 1);
            Assert.Equal((0, 0), WeaponPassiveTreeState.Coordinates(w0));
            Assert.Equal((2, 1), WeaponPassiveTreeState.Coordinates(w4));
            var n0 = new WeaponPassiveTreeNode(0x1234, [5, -3]);
            var n1 = new WeaponPassiveTreeNode(0x5678, [10]);
            var n4 = new WeaponPassiveTreeNode(0x9abc, []);
            var wireTree = new WeaponPassiveTreeState(
                BalanceItemLevel: 84, Experience: 50000, HasTree: true,
                Layout: (ushort)((1 << w0) | (1 << w1) | (1 << w4)), Allocation: (ushort)((1 << w0) | (1 << w1)),
                LeftParentConnections: (ushort)(1 << w4), RightParentConnections: (ushort)((1 << w1) | (1 << w4)),
                PendingCol2: 1, Nodes: [n0, n1, n4]);
            var revealedWire = CrucibleTreeStorage.WithTree(
                new Item(1, ["Mods"], 0) { ItemLevel = 84, MemoryStrands = 0x33, Intangibility = 0x44 },
                wireTree, mods);
            // Bit-7 record sits between MagicProperties (which also includes hidden mods for n0, n1) and MemoryStrands/Intangibility.
            string revealedHex = Convert.ToHexString(revealedWire.Payload());
            Assert.EndsWith(
                "54000000" + "50C30000" + "01" + "1300" + "0300" + "1000" + "1200" + "FFFF01FFFF" +
                "3412" + "05" + "7D" + "7856" + "0A" + "BC9A" + "33" + "44",
                revealedHex);
            Assert.Equal(n4, wireTree.NodeAt(2, 1));
            Assert.Null(wireTree.NodeAt(1, 1));
            Assert.Equal([n0, n1], wireTree.AllocatedNodes().ToArray());

            // Per Game.exe 0x1421e5fc8 -> 0x1424bd880: an unidentified item sends only the 9-byte hasTree=0 header
            // and exposes no extra mods, whereas a Foreseeing (Hinekora's Lock) item keeps its full tree and stats.
            var unidWire = revealedWire with { Identified = false };
            Assert.Equal(
                "01000000" + "0000" + "54" + "00" + "8000" + "0000" + "00" +
                "54000000" + "50C30000" + "00" + "33" + "44",
                Convert.ToHexString(unidWire.Payload()));
            Assert.Null(CrucibleTreeStorage.ResolveExtraMods(unidWire));

            var foreseeWire = revealedWire with { Foreseeing = true };
            Assert.EndsWith(
                "54000000" + "50C30000" + "01" + "1300" + "0300" + "1000" + "1200" + "FFFF01FFFF" +
                "3412" + "05" + "7D" + "7856" + "0A" + "BC9A" + "33" + "44",
                Convert.ToHexString(foreseeWire.Payload()));
            Assert.Equal(2, CrucibleTreeStorage.ResolveExtraMods(foreseeWire)!.Count);

            Assert.Throws<InvalidDataException>(() => new WeaponPassiveTreeState(1, 0, true, Layout: 0x8001, Nodes: [n0, n1]).ToWireBytes());
            Assert.Throws<InvalidDataException>(() => new WeaponPassiveTreeState(1, 0, true, Layout: 0x0003, Nodes: [n0]).ToWireBytes());

            // 2. Crucible C→S framing (0x0116, 0x0299), S→C (0x007b 0x4a, 0x029a, 0x02c9) and ControlZone blob.
            byte[] unalloc = Convert.FromHexString("0116" + "000000010000002A00000002000000070000000300000002");
            byte[] combineReq = Convert.FromHexString("0299" + "00000001000000100000000100000020");
            Assert.Equal(new CrucibleProtocol.WeaponPassiveUnallocate(1, 0x2A, 2, 7, 3, 2), CrucibleProtocol.ReadWeaponPassiveUnallocate(unalloc));
            Assert.Equal(new CrucibleProtocol.CombineRequest(1, 0x10, 1, 0x20), CrucibleProtocol.ReadCombineRequest(combineReq));
            var split = InstanceProtocol.SplitClientMessages([.. unalloc, .. combineReq], out var partial, out var unknown);
            Assert.Equal([26, 18], split.Select(m => m.Bytes.Length).ToArray());
            Assert.Empty(partial);
            Assert.Empty(unknown);
            Assert.Equal("007B4A00000001000000000000000000000000", Convert.ToHexString(CrucibleProtocol.OpenCombiningUi(uber: true)));
            Assert.Equal(
                "029A000000010000002002000000000000000001000000020000000106",
                Convert.ToHexString(CrucibleProtocol.CombineResult(1, 0x20,
                [
                    new(0, 0, CrucibleProtocol.NodeMutationFlags.UpgradedTier),
                    new(2, 1, CrucibleProtocol.NodeMutationFlags.DowngradedTier | CrucibleProtocol.NodeMutationFlags.Mutated),
                ])));
            Assert.Equal("02C9890100", Convert.ToHexString(CrucibleProtocol.ForgeEnterZone()));
            Assert.Equal("02C9890101", Convert.ToHexString(CrucibleProtocol.ForgeLeaveZone()));
            Assert.Equal("02C9890102", Convert.ToHexString(CrucibleProtocol.ForgeLockWeapon()));
            Assert.Equal("02C98905030000003F", Convert.ToHexString(CrucibleProtocol.ForgeCharge(0.5f)));
            Assert.Equal("02C989020401", Convert.ToHexString(CrucibleProtocol.ForgeChannelling(true)));
            Assert.Equal("02C989020502", Convert.ToHexString(CrucibleProtocol.ForgeState(2)));
            string[] crucibleDevice = ["Positioned", "BaseEvents", "InteractionAction", "Animated", "TriggerableBlockage", "MinimapIcon", "StateMachine", "ControlZone"];
            Assert.True(QuestObject.CanSerialize(crucibleDevice, haveStateMachine: true));
            Assert.Equal(
                new QuestObject(10, 20, crucibleDevice[..^1]) { StateMachine = new([0, 0, 0], 0) }.Blob(),
                new QuestObject(10, 20, crucibleDevice) { StateMachine = new([0, 0, 0], 0) }.Blob());

            // 3. Character save (equipment + inventory) and account stash round-trip via Item.ContentData.
            var bowType = catalog.Find("Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow1")!;
            var physMod = mods.ById("WeaponTreeAddedPhysical1")!;
            var notableMod = mods.ById("WeaponTreeNotableBowAvatarOfTheHunt")!;

            int b0 = WeaponPassiveTreeState.BitIndex(0, 0);
            int b1 = WeaponPassiveTreeState.BitIndex(1, 0);
            ushort layout = (ushort)((1 << b0) | (1 << b1));
            var revealedTree = new WeaponPassiveTreeState(
                BalanceItemLevel: 84, Experience: 12345, HasTree: true,
                Layout: layout, Allocation: (ushort)(1 << b0),
                LeftParentConnections: 0, RightParentConnections: (ushort)(1 << b1),
                PendingCol1: 0,
                Nodes:
                [
                    new(physMod.Hash, [2, 6]),
                    new(notableMod.Hash, [-28849]),
                ]);
            var unrevealedBowTree = new WeaponPassiveTreeState(BalanceItemLevel: 68, Experience: 500, HasTree: false);

            var revealedBow = CrucibleTreeStorage.WithTree(ItemCatalog.Create(bowType) with { ItemLevel = 84 }, revealedTree, mods);
            var unrevealedBow = CrucibleTreeStorage.WithTree(ItemCatalog.Create(bowType) with { ItemLevel = 68 }, unrevealedBowTree, mods);
            var oreType = catalog.Find(CrucibleTables.MagmaticOreId)!;
            var magmaticOre = ItemCatalog.Create(oreType) with { GemExperience = 25000 };
            Assert.EndsWith("A8610000", Convert.ToHexString(magmaticOre.Payload()));

            string character = "CrucibleSave" + Guid.NewGuid().ToString("N");
            var saved = new CharacterSaves.Save(new Dictionary<byte, List<CharacterSaves.SavedPlacement>>
            {
                [PlayerInventories.Weapon1] = [new(1, 0, 0, CharacterSaves.ToSaved(revealedBow, mods))],
                [PlayerInventories.MainInventory] =
                [
                    new(2, 0, 0, CharacterSaves.ToSaved(unrevealedBow, mods)),
                    new(3, 2, 0, CharacterSaves.ToSaved(magmaticOre, mods)),
                ],
            });
            CharacterSaves.Write(character, saved);
            var loaded = CharacterSaves.Load(character)!;
            Assert.DoesNotContain(loaded.Inventories![PlayerInventories.Weapon1][0].Item.Mods!, m => m.Section == ModSection.Hidden);
            var loadedRevealed = CharacterSaves.FromSaved(loaded.Inventories![PlayerInventories.Weapon1][0].Item, catalog);
            var loadedUnrevealed = CharacterSaves.FromSaved(loaded.Inventories![PlayerInventories.MainInventory][0].Item, catalog);
            var loadedOre = CharacterSaves.FromSaved(loaded.Inventories![PlayerInventories.MainInventory][1].Item, catalog);

            Assert.Equal(revealedTree, CrucibleTreeStorage.GetTree(loadedRevealed, mods));
            Assert.Equal(revealedBow.Payload(), loadedRevealed.Payload());
            Assert.Equal(unrevealedBowTree, CrucibleTreeStorage.GetTree(loadedUnrevealed, mods));
            Assert.Equal(unrevealedBow.Payload(), loadedUnrevealed.Payload());
            Assert.Equal(25000, loadedOre.GemExperience);
            Assert.Equal(magmaticOre.Payload(), loadedOre.Payload());

            string account = "CrucibleStash" + Guid.NewGuid().ToString("N");
            PlayerInventories.Shape? Shape(Item i) => catalog.ByHash(i.TypeHash) is { } t ? new(t.Width, t.Height, t.Class, t.MaxStack) : null;
            var stash = AccountStash.For(account, catalog);
            Assert.Equal(2, stash.FillCells(0, [revealedBow, unrevealedBow],
                i => CrucibleTreeStorage.GetTree(i, mods)!.HasTree.ToString(), Shape, out _)!.Added.Count);
            AccountStash.Forget(account);
            var reloadedItems = AccountStash.For(account, catalog).Inventory(0).Items.Select(p => p.Item).ToArray();
            Assert.Contains(reloadedItems, i => Equals(CrucibleTreeStorage.GetTree(i, mods), revealedTree));
            Assert.Contains(reloadedItems, i => Equals(CrucibleTreeStorage.GetTree(i, mods), unrevealedBowTree));
            AccountStash.Forget(account);
        }
        finally
        {
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
            CrucibleTreeStorage.Clear();
            Program.SetGameLogic(previousLogic!);
        }
    }

    [Fact]
    public async Task Allocated_nodes_hooks_rules_currency_combining_and_sell_rewards_work()
    {
        var previousLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        string owner = $"crucible-rules-{Guid.NewGuid():N}";
        string charName = $"Crucible{Guid.NewGuid():N}"[..20];
        TestEnvironment.OpenOwnSaves(charName);
        var player = new Player(new(1, "crucible", 100, 100, 100, 100, null, []), 1, 1)
        {
            Character = { Name = charName, ClassRow = Program.Skills.RowOfClass(1), Experience = CharacterStats.ExperienceFor(100) },
            PlayerLife = 1000,
            PlayerMana = 1000,
            Instance = new(),
            Pools = new(100, 1000, 1000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("Crucible", "Crucible", false, false), new HashSet<string>(["Game", owner])),
        };
        Program.DriveByServer(player, charName);
        try
        {
            GameEvents.ItemModsWire.Add(owner, CrucibleTreeStorage.ResolveWire);
            GameEvents.ItemExtraMods.Add(owner, CrucibleTreeStorage.ResolveExtraMods);
            GameEvents.GrantedPassives.Add(owner, CrucibleTreeStorage.CollectGrantedPassives);
            GameEvents.CurrencyUse.Add(owner, CrucibleItemActions.OnCurrencyUse);
            GameEvents.CurrencyCrafted.Add(owner, CrucibleItemActions.OnCurrencyCrafted);
            GameEvents.VendorRecipe.Add(owner, CrucibleItemActions.OnVendorRecipe);

            var catalog = Program.Items;
            var mods = catalog.Mods;
            var bowType = catalog.Find("Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow1")!;
            var physMod = mods.ById("WeaponTreeAddedPhysical1")!;
            var notableMod = mods.ById("WeaponTreeNotableBowAvatarOfTheHunt")!;

            int b0 = WeaponPassiveTreeState.BitIndex(0, 0);
            int b1 = WeaponPassiveTreeState.BitIndex(1, 0);
            ushort layout = (ushort)((1 << b0) | (1 << b1));
            var tree = new WeaponPassiveTreeState(
                BalanceItemLevel: 84, Experience: 50000, HasTree: true,
                Layout: layout, Allocation: layout,
                RightParentConnections: (ushort)(1 << b1),
                Nodes:
                [
                    new(physMod.Hash, [2, 6]),
                    new(notableMod.Hash, [-28849]),
                ]);

            var bow = CrucibleTreeStorage.WithTree(ItemCatalog.Create(bowType) with { ItemLevel = 84 }, tree, mods);
            var unallocatedBow = CrucibleTreeStorage.WithTree(bow, tree with { Allocation = 0 }, mods);

            // Allocated local weapon stats apply; unallocated and unidentified nodes do not.
            var localAlloc = ItemModStats.Local(bow, mods);
            var localUnalloc = ItemModStats.Local(unallocatedBow, mods);
            var localUnid = ItemModStats.Local(bow with { Identified = false }, mods);
            Assert.Equal(2, localAlloc.GetValueOrDefault(Stat.LocalMinimumAddedPhysicalDamage));
            Assert.Equal(6, localAlloc.GetValueOrDefault(Stat.LocalMaximumAddedPhysicalDamage));
            Assert.Equal(0, localUnalloc.GetValueOrDefault(Stat.LocalMinimumAddedPhysicalDamage));
            Assert.Equal(0, localUnid.GetValueOrDefault(Stat.LocalMinimumAddedPhysicalDamage));

            // Granted passive hash resolves signed int16 (-28849) -> ushort 36687 (Avatar of the Hunt) via GrantedPassives hook.
            ushort avatarOfTheHunt = unchecked((ushort)-28849);
            Assert.Equal([avatarOfTheHunt], [.. GameEvents.CollectGrantedPassives(player, [bow])!]);
            Assert.Null(GameEvents.CollectGrantedPassives(player, [unallocatedBow]));

            var passiveTree = Game.PassivesFor(player);
            var grantedNode = passiveTree.Find(avatarOfTheHunt)!;
            var (statKey, statVal) = grantedNode.Stats[0];

            int baseline = Game.CharacterStatSources(player).Stats.GetValueOrDefault(statKey);
            Game.ItemsOf(player).Put(PlayerInventories.Weapon1, new(50, 0, 0, bow));
            player.MarkStatsDirty(StatInput.Items);
            Assert.Equal(baseline + statVal, Game.CharacterStatSources(player).Stats.GetValueOrDefault(statKey));

            // Already allocating the same passive on the character's tree must not double-count it.
            player.Character.Passives.Add(avatarOfTheHunt);
            player.MarkStatsDirty(StatInput.Passives);
            Assert.Equal(baseline + statVal, Game.CharacterStatSources(player).Stats.GetValueOrDefault(statKey));

            // Removing the weapon passive allocation removes the granted notable once not allocated on the tree.
            player.Character.Passives.Remove(avatarOfTheHunt);
            Game.ItemsOf(player).Remove(PlayerInventories.Weapon1, 50);
            Game.ItemsOf(player).Put(PlayerInventories.Weapon1, new(50, 0, 0, unallocatedBow));
            player.MarkStatsDirty(StatInput.Passives);
            player.MarkStatsDirty(StatInput.Items);
            Assert.Equal(baseline, Game.CharacterStatSources(player).Stats.GetValueOrDefault(statKey));

            // Magmatic Ore via GameEvents.CurrencyUse (normal + Hinekora foresight preview determinism).
            var plainBow = CrucibleTreeStorage.WithTree(bow, null, mods);
            var oreType = catalog.Find(CrucibleTables.MagmaticOreId)!;
            int bar1At84 = CrucibleTables.Current.BalanceFor(84).Bar1;
            var oreItem = ItemCatalog.Create(oreType) with { GemExperience = bar1At84 };
            var previewCtx = new CurrencyUseContext(player, oreItem, plainBow, new Random(42), preview: true);
            await GameEvents.RunCurrencyUse(previewCtx);
            var commitCtx = new CurrencyUseContext(player, oreItem, plainBow, new Random(42), preview: false);
            await GameEvents.RunCurrencyUse(commitCtx);
            Assert.NotNull(previewCtx.Result);
            Assert.NotNull(commitCtx.Result);
            Assert.Equal(CrucibleTreeStorage.GetTree(previewCtx.Result!, mods), CrucibleTreeStorage.GetTree(commitCtx.Result!, mods));
            Assert.True(CrucibleTreeStorage.GetTree(commitCtx.Result!, mods)!.HasTree);

            var emptyOreCtx = new CurrencyUseContext(player, oreItem with { GemExperience = 0 }, plainBow, new Random(1));
            await GameEvents.RunCurrencyUse(emptyOreCtx);
            Assert.Null(emptyOreCtx.Result);
            Assert.NotNull(emptyOreCtx.Refusal);

            // CurrencyCrafted preserves crucible.tree on eligible reforged items and drops it on ineligible bases.
            var reforgedBow = ItemCatalog.Create(bowType) with { ItemLevel = 84, Rarity = ItemRarity.Unique };
            var keptAfterCraft = GameEvents.ResolveCurrencyCrafted(player, bow, reforgedBow, 0, new Random(1));
            Assert.Equal(tree, CrucibleTreeStorage.GetTree(keptAfterCraft, mods));

            var armourType = catalog.All.First(t => t.Class == "Body Armour" && t.Supported);
            var droppedAfterCraft = GameEvents.ResolveCurrencyCrafted(player, bow, ItemCatalog.Create(armourType), 0, new Random(1));
            Assert.Null(CrucibleTreeStorage.GetTree(droppedAfterCraft, mods));

            // Crucible rules. Bars are cumulative totals: the second column needs Bar2, not Bar1 + Bar2.
            var bars = CrucibleTables.Current.BalanceFor(84);
            Assert.Equal(0, CrucibleTreeTopology.UnlockedDepth((uint)bars.Bar1 - 1, bars));
            Assert.Equal(2, CrucibleTreeTopology.UnlockedDepth((uint)bars.Bar2, bars));
            Assert.Equal(5, CrucibleTreeTopology.UnlockedDepth((uint)bars.Bar5, bars));

            // (0,0) -> (1,0), which ends there, and (1,1) -> (2,1).
            int c10 = WeaponPassiveTreeState.BitIndex(1, 0), c11 = WeaponPassiveTreeState.BitIndex(1, 1), c21 = WeaponPassiveTreeState.BitIndex(2, 1);
            var path = new WeaponPassiveTreeState(
                BalanceItemLevel: 84, Experience: (uint)bars.Bar1, HasTree: true,
                Layout: (ushort)(1 | (1 << c10) | (1 << c11) | (1 << c21)), Allocation: 1,
                LeftParentConnections: (ushort)(1 << c11), RightParentConnections: (ushort)((1 << c10) | (1 << c21)),
                Nodes: [.. Enumerable.Repeat(new WeaponPassiveTreeNode(physMod.Hash, [2, 6]), 4)]);

            // A pending row in a locked column is allocated when its bar is reached, and then cleared.
            var chosen = CrucibleTreeEngine.SelectOrAllocateNode(path, 1, 0)!;
            Assert.Equal(0, chosen.PendingRow(1));
            Assert.Equal(1, chosen.Allocation);
            Assert.Null(CrucibleTreeEngine.SelectOrAllocateNode(chosen, 2, 1));
            var reachedItem = CrucibleTreeEngine.AwardExperience(CrucibleTreeStorage.WithTree(bow, chosen, mods), bowType, mods,
                (uint)(bars.Bar2 - bars.Bar1), new Random(1), out bool revealed, out int allocated);
            var reached = CrucibleTreeStorage.GetTree(reachedItem, mods)!;
            Assert.False(revealed);
            Assert.Equal(1, allocated);
            Assert.True(reached.IsAllocated(1, 0));
            Assert.Equal(-1, reached.PendingRow(1));
            Assert.Null(CrucibleTreeEngine.SelectOrAllocateNode(reached, 1, 1));

            // Another choice in a locked column drops the choices behind it; scouring falls back to the bar before.
            var deep = CrucibleTreeEngine.SelectOrAllocateNode(CrucibleTreeEngine.SelectOrAllocateNode(path, 1, 1)!, 2, 1)!;
            Assert.Equal(1, deep.PendingRow(2));
            Assert.Equal(-1, CrucibleTreeEngine.SelectOrAllocateNode(deep, 1, 0)!.PendingRow(2));
            var scouredItem = CrucibleTreeEngine.UnallocateWithScouring(reachedItem, mods, 1, 0)!;
            var scoured = CrucibleTreeStorage.GetTree(scouredItem, mods)!;
            Assert.Equal((uint)bars.Bar1, scoured.Experience);
            Assert.Equal(1, scoured.Allocation);

            // An unlocked column is never left empty: without a pending row the server takes the child that leads on.
            var filledItem = CrucibleTreeEngine.AwardExperience(
                CrucibleTreeStorage.WithTree(bow, path with { Experience = 0, Allocation = 0 }, mods),
                bowType, mods, (uint)bars.Bar3, new Random(1), out _, out allocated);
            var filled = CrucibleTreeStorage.GetTree(filledItem, mods)!;
            Assert.Equal(3, allocated);
            Assert.Equal((ushort)(1 | (1 << c11) | (1 << c21)), filled.Allocation);
            var freshItem = CrucibleTreeEngine.AwardExperience(plainBow, bowType, mods,
                (uint)bars.Bar5, new Random(1), out revealed, out _);
            var fresh = CrucibleTreeStorage.GetTree(freshItem, mods)!;
            Assert.True(revealed);
            Assert.True(fresh.IsAllocated(0, 0));
            Assert.True(CrucibleTreeTopology.AllocatedRowInColumn(fresh.Allocation, 1) >= 0);
            Assert.NotEmpty(freshItem.Payload());

            // GameMode filter: non-Ruthless trees never roll Ruthless-only (GameMode == 2) nodes.
            for (int seed = 0; seed < 50; seed++)
            {
                var rolled = CrucibleTreeEngine.GenerateTree(plainBow, bowType, mods, new Random(seed), hardMode: false);
                foreach (var node in rolled.Nodes)
                {
                    var m = mods.ByHash(node.ModHash)!;
                    Assert.NotEqual(2, CrucibleTables.Current.SkillByModRow[m.Row].GameMode);
                }
            }

            // Magmatic Ore gives its stored experience unscaled; an empty ore and a full tree are refused.
            Assert.Equal(5u, CrucibleTreeStorage.GetTree(CrucibleTreeEngine.ApplyMagmaticOre(plainBow, bowType, mods, new Random(1), 5)!, mods)!.Experience);
            Assert.Null(CrucibleTreeEngine.ApplyMagmaticOre(plainBow, bowType, mods, new Random(1), 0));
            Assert.Null(CrucibleTreeEngine.ApplyMagmaticOre(freshItem, bowType, mods, new Random(1), 5));

            // The Forge takes no corrupted or mirrored item and no unique without a tree; a unique needs no listed base.
            Assert.True(CrucibleTreeEngine.CanChannelInForge(plainBow, bowType, mods));
            Assert.False(CrucibleTreeEngine.CanChannelInForge(plainBow with { Corrupted = true }, bowType, mods));
            Assert.False(CrucibleTreeEngine.CanChannelInForge(plainBow with { Mirrored = true }, bowType, mods));
            var unlistedType = catalog.Find("Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow4")!;
            Assert.DoesNotContain(unlistedType.Row, CrucibleTables.Current.SellUniqueBaseRows.Values);
            var uniqueBow = ItemCatalog.Create(unlistedType) with { ItemLevel = 84, Rarity = ItemRarity.Unique };
            Assert.True(CrucibleTreeEngine.CanHaveTree(uniqueBow, unlistedType, mods));
            Assert.False(CrucibleTreeEngine.CanChannelInForge(uniqueBow, unlistedType, mods));
            Assert.True(CrucibleTreeEngine.CanChannelInForge(CrucibleTreeStorage.WithTree(uniqueBow, path, mods), unlistedType, mods));

            // Combining bench refusals + combine result.
            ItemCatalog.BaseType Weapon(string id) => catalog.Find("Metadata/Items/Weapons/OneHandWeapons/" + id)!;
            var (sword, rapier, axe) = (Weapon("OneHandSwords/OneHandSword1"), Weapon("OneHandThrustingSwords/Rapier1"), Weapon("OneHandAxes/OneHandAxe1"));
            Item Forged(ItemCatalog.BaseType type) => CrucibleTreeStorage.WithTree(ItemCatalog.Create(type) with { ItemLevel = 84 }, path, mods);
            Assert.Equal(0, CrucibleTreeEngine.CombineRefusal(Forged(rapier), rapier, Forged(sword), sword, mods, uber: false));
            Assert.Equal(6789, CrucibleTreeEngine.CombineRefusal(Forged(axe), axe, Forged(sword), sword, mods, uber: true));
            Assert.Equal(6785, CrucibleTreeEngine.CombineRefusal(ItemCatalog.Create(sword), sword, Forged(sword), sword, mods, uber: true));
            Assert.Equal(1203, CrucibleTreeEngine.CombineRefusal(Forged(sword) with { Corrupted = true }, sword, Forged(sword), sword, mods, uber: false));
            Assert.Equal(0, CrucibleTreeEngine.CombineRefusal(Forged(sword) with { Corrupted = true }, sword, Forged(sword), sword, mods, uber: true));
            Assert.Equal(6791, CrucibleTreeEngine.CombineRefusal(Forged(sword) with { Rarity = ItemRarity.Unique }, sword, Forged(sword), sword, mods, uber: true));
            var combined = CrucibleTreeEngine.CombineTrees(Forged(rapier), Forged(sword), sword, mods,
                CrucibleTreeEngine.CombineModifiers.From(MapMods.None), new Random(1)).Result;
            Assert.True(CrucibleTreeStorage.GetTree(combined, mods)!.IsAllocated(0, 0));
            Assert.NotEmpty(combined.Payload());

            // VendorRecipe SellBonus: "sells for an additional Unique" pays a unique of the named base (0: item's own)
            // without consuming the offered item.
            var sellMod = mods.ById("WeaponTreeSellPriceSpecificUnique")!;
            var namedType = catalog.Find("Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow2")!;
            int namedValue = CrucibleTables.Current.SellUniqueBaseRows.First(b => b.Value == namedType.Row).Key;
            foreach (var (value, paid) in new[] { (namedValue, namedType), (0, bowType) })
            {
                var sold = CrucibleTreeStorage.WithTree(bow, new(84, 0, true, Layout: 1, Allocation: 1, Nodes: [new(sellMod.Hash, [value])]), mods);
                var ctx = new VendorRecipeContext(player, [new(50, 0, 0, sold)], catalog, new Random(1));
                GameEvents.RunVendorRecipes(ctx);
                var unique = Assert.Single(ctx.Rewards);
                Assert.Equal(ItemRarity.Unique, unique.Rarity);
                Assert.Equal(paid.Hash, unique.TypeHash);
                Assert.Equal(1, ctx.Remaining(50));
                Assert.Contains("Crucible Sell Bonus", ctx.Recipes);
            }

            // SellNodeDouble + SellPriceMagmaticOre grants 2 Magmatic Ores with GemExperience == SellNodeOreExperience.
            var doubleMod = mods.ById("WeaponTreeSellNodeDouble")!;
            var oreSellMod = mods.ById("WeaponTreeSellPriceMagmaticOre")!;
            var doubleOreTree = new WeaponPassiveTreeState(84, (uint)bars.Bar2, true,
                Layout: layout, Allocation: layout, RightParentConnections: (ushort)(1 << b1),
                Nodes: [new(doubleMod.Hash, [1]), new(oreSellMod.Hash, [1])]);
            var doubleOreBow = CrucibleTreeStorage.WithTree(bow, doubleOreTree, mods);
            var oreVendorCtx = new VendorRecipeContext(player, [new(51, 0, 0, doubleOreBow)], catalog, new Random(1));
            GameEvents.RunVendorRecipes(oreVendorCtx);
            Assert.Equal(2, oreVendorCtx.Rewards.Count);
            Assert.All(oreVendorCtx.Rewards, r =>
            {
                Assert.Equal(oreType.Hash, r.TypeHash);
                Assert.Equal((int)CrucibleTables.SellNodeOreExperience, r.GemExperience);
            });
        }
        finally
        {
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
            PlayerInventories.Forget(charName);
            CrucibleTreeStorage.Clear();
            Program.SetGameLogic(previousLogic!);
        }
    }

    [Fact]
    public void Predictive_popup_waits_for_the_matching_mouse_up_across_skill_gaps()
    {
        var input = new CrucibleEncounter.ChannelInput(14, popup: true, now: 0);
        Assert.False(input.Released(14, held: true));
        Assert.False(input.TimedOut(1289)); // observed gap before the second use
        input.Repeat(1289);
        Assert.False(input.TimedOut(2543));
        Assert.False(input.Released(13, held: false));
        Assert.True(input.Released(14, held: false));

        var tap = new CrucibleEncounter.ChannelInput(15, popup: true, now: 0);
        Assert.True(tap.Released(15, held: false));
        var legacy = new CrucibleEncounter.ChannelInput(16, popup: true, now: 0);
        Assert.False(legacy.Released(15, held: true));
        legacy.Repeat(500);
        Assert.False(legacy.TimedOut(750));
        Assert.True(legacy.TimedOut(1250));
        var native = new CrucibleEncounter.ChannelInput(17, popup: false, now: 0);
        native.Repeat(500);
        Assert.False(native.TimedOut(2000));
    }

    [Fact]
    public async Task Crucible_native_bridge_protocol_and_completion_vfx_tables()
    {
        var previousLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        TestEnvironment.OpenOwnSaves($"crucible-bridge-{Guid.NewGuid():N}");
        try
        {
            // 1. Completion MiscAnimated rows resolve cleanly from client tables.
            Assert.NotNull(CrucibleTables.Current.CompleteXpAnimated);
            Assert.NotNull(CrucibleTables.Current.CompleteLevelUpAnimated);
            Assert.NotEqual(CrucibleTables.Current.CompleteXpAnimated, CrucibleTables.Current.CompleteLevelUpAnimated);

            // 2. HostRuleset 0xA0 NMOD envelope round-trip.
            byte[] encoded = CrucibleNativeBridge.EncodeEnvelope("crucible", CrucibleNativeBridge.ItemSyncMessageType, "{\"inventoryId\":3,\"itemId\":42}", 7);
            Assert.True(CrucibleNativeBridge.TryDecodeEnvelope(encoded, out string ch, out string mt, out string json));
            Assert.Equal("crucible", ch);
            Assert.Equal(CrucibleNativeBridge.ItemSyncMessageType, mt);
            Assert.Equal("{\"inventoryId\":3,\"itemId\":42}", json);

            // 3. Handshake detection + SelectItem / SelectNode dispatch + non-crucible passthrough.
            static byte[] RulesetAction(byte row, byte[] payload)
            {
                byte[] pkt = InstanceRulesets.Data(row, payload);
                pkt[0] = (byte)(InstanceRulesets.ActionId >> 8);
                pkt[1] = (byte)(InstanceRulesets.ActionId & 0xff);
                return pkt;
            }

            var player = new Player(new(1, "crucible", 100, 100, 100, 100, null, []), 1, 1) { Closed = true };
            try
            {
                bool readyCalled = false;
                (uint Inv, uint Item)? pickedItem = null;
                (int Col, int Row)? pickedNode = null;

                byte[] handshakeFrame = CrucibleNativeBridge.EncodeEnvelope(
                    CrucibleNativeBridge.SystemChannel,
                    CrucibleNativeBridge.ClientHandshakeType,
                    "{\"installedMods\":[{\"id\":\"crucible\",\"version\":\"1.1.0\"}]}",
                    1);
                byte[] handshakePkt = RulesetAction(CrucibleNativeBridge.HostRulesetId, handshakeFrame);
                // ClientHandshake always returns false so other dual mods & external bus observe it too.
                Assert.False(await CrucibleNativeBridge.TryHandleRulesetActionAsync(
                    player, handshakePkt,
                    _ => { readyCalled = true; return Task.CompletedTask; },
                    (_, _, _) => Task.CompletedTask,
                    (_, _, _) => Task.CompletedTask));
                Assert.True(readyCalled);
                Assert.True(CrucibleNativeBridge.HasClientPlugin(player));

                byte[] selectItemPkt = RulesetAction(
                    CrucibleNativeBridge.HostRulesetId,
                    CrucibleNativeBridge.EncodeEnvelope("crucible", CrucibleNativeBridge.SelectItemMessageType, "{\"inventoryId\":1,\"itemId\":99}", 2));
                Assert.True(await CrucibleNativeBridge.TryHandleRulesetActionAsync(
                    player, selectItemPkt,
                    _ => Task.CompletedTask,
                    (_, inv, item) => { pickedItem = (inv, item); return Task.CompletedTask; },
                    (_, _, _) => Task.CompletedTask));
                Assert.Equal((1u, 99u), pickedItem);

                byte[] selectNodePkt = RulesetAction(
                    CrucibleNativeBridge.HostRulesetId,
                    CrucibleNativeBridge.EncodeEnvelope("crucible", CrucibleNativeBridge.SelectNodeMessageType, "{\"column\":2,\"row\":1}", 3));
                Assert.True(await CrucibleNativeBridge.TryHandleRulesetActionAsync(
                    player, selectNodePkt,
                    _ => Task.CompletedTask,
                    (_, _, _) => Task.CompletedTask,
                    (_, col, row) => { pickedNode = (col, row); return Task.CompletedTask; }));
                Assert.Equal((2, 1), pickedNode);

                var buttons = new List<(ushort, bool)>();
                foreach (string payload in new[] { """{"sequence":14,"held":true}""", """{"sequence":14}""", """{"sequence":14,"held":false}""" })
                {
                    byte[] packet = RulesetAction(CrucibleNativeBridge.HostRulesetId,
                        CrucibleNativeBridge.EncodeEnvelope("crucible", "CruciblePopupButton", payload, 4));
                    Assert.True(await CrucibleNativeBridge.TryHandleRulesetActionAsync(
                        player, packet, _ => Task.CompletedTask, (_, _, _) => Task.CompletedTask,
                        (_, _, _) => Task.CompletedTask,
                        (_, sequence, held) => { buttons.Add((sequence, held)); return Task.CompletedTask; }));
                }
                Assert.Equal(new (ushort, bool)[] { (14, true), (14, false) }, buttons);

                // Messages for other mods on HostRuleset 0xA0 are left unhandled (return false).
                byte[] otherModPkt = RulesetAction(
                    CrucibleNativeBridge.HostRulesetId,
                    CrucibleNativeBridge.EncodeEnvelope("mercenaries326", "Mercenaries326StateSync", "{}", 4));
                Assert.False(await CrucibleNativeBridge.TryHandleRulesetActionAsync(
                    player, otherModPkt,
                    _ => Task.CompletedTask,
                    (_, _, _) => Task.CompletedTask,
                    (_, _, _) => Task.CompletedTask));
            }
            finally
            {
                CrucibleNativeBridge.Remove(player);
            }
        }
        finally
        {
            Program.SetGameLogic(previousLogic!);
        }
    }
}
