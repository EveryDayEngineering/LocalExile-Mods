using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;
using AccountCharacter = GameServer.Core.Accounts.Character;

// Navali confirms retirement on a second talk. Only the retiring session may move gear and reset the character at rest.
public sealed partial class EndlessStrandMod
{
    const bool NavaliInHideout = true;
    const string ChroniclerActor = "Metadata/NPC/League/Prophecy/Navali";
    const string ChroniclerName = "Navali, the Chronicler";
    const string PrestigeHistoryKey = "prestige.history.v1";   // the old Prestige mod's lives: read once when importing a 9a line
    const int PrestigeConfirmSeconds = 120;
    // ---- tuning (the Prestige mod's defaults)
    const int PrestigeBaseLevel = 80, PrestigeLevelsPerRank = 2, PrestigeLevelCap = 100;
    const int PrestigeMaxChoices = 10, PrestigeMaxPerType = 5;
    const int PrestigeLife = 5, PrestigeMana = 5, PrestigeSpeed = 1, PrestigeGoldBase = 5000, PrestigeGoldPerRank = 1000;
    const byte GearTabType = 7;   // quad: the whole kit fits
    const string GoldBase = "Metadata/Items/Currency/GoldCoin";
    static readonly (string Reward, ushort Row)[] PrestigeRows = [("Life", 9255), ("Mana", 16807), ("MovementSpeed", 44729)];
    static readonly string[] PrestigeRewards = ["Life", "Mana", "MovementSpeed", "Gold"];
    static readonly string[] PrestigeDroppedData = ["Game.ImportedBanditChoice", "Game.ImportedPassiveExtra", "Game.Golems", "Game.SummonedMinions", "Game.SkillBar.Unassigned"];

    // Rank = lives finished; Seen = the rank our side (Depth, picks, records) was last reset for.
    sealed class PrestigeRec
    {
        public int Rank, Seen, Life, Mana, Speed;
        public List<string> Lives = [];
        public List<string> Tabs = [];
        public Guid Retiring;
        public string Pending = "";   // "reward:value" while a retirement waits for CharacterAtRest
        public int Choices => Life + Mana + Speed;
    }
    sealed class PrestigeOffer { public bool Open; public List<(uint Id, string Reward, int Value)> Choices = []; public string? Picked; public int Value; public int Rank; public DateTime PickedAt; }
    readonly Dictionary<string, PrestigeRec> _prestigeSaves = new(StringComparer.Ordinal);
    readonly Dictionary<string, PrestigeOffer> _prestigeOffers = new(StringComparer.Ordinal);
    string _prestigeSavePath = "";
    readonly Dictionary<string, DateTime> _prestigeTalkAt = new(StringComparer.Ordinal);   // one talk per 3 s (repeat clicks)

    // ---- save: name|rank|lives (rank:best:s70:s90:s100:reward;…)|gear tabs|life,mana,speed|pending|seen. 9a lines (4 fields) import once.
    void LoadPrestige()
    {
        _prestigeSavePath = Path.Combine(SaveDir(), "endlessstrand.prestige.txt");
        if (!File.Exists(_prestigeSavePath)) return;
        bool imported = false;
        foreach (var line in File.ReadAllLines(_prestigeSavePath))
        {
            var f = line.Split('|');
            if (f.Length < 2 || !int.TryParse(f[1], out int rank)) continue;
            var rec = new PrestigeRec { Rank = rank, Seen = rank };
            if (f.Length > 2) rec.Lives.AddRange(f[2].Split(';', StringSplitOptions.RemoveEmptyEntries));
            if (f.Length > 3) rec.Tabs.AddRange(f[3].Split(',', StringSplitOptions.RemoveEmptyEntries));
            if (f.Length > 6)
            {
                var c = f[4].Split(',');
                if (c.Length == 3) { int.TryParse(c[0], out rec.Life); int.TryParse(c[1], out rec.Mana); int.TryParse(c[2], out rec.Speed); }
                rec.Pending = f[5];
                if (int.TryParse(f[6], out int seen)) rec.Seen = seen;
            }
            else { rec.Rank = Math.Max(rank, PrestigeRankOf(f[0])); imported = true; }
            _prestigeSaves[f[0]] = rec;
        }
        if (imported) { SavePrestige(); _mod.Log("endlessstrand: prestige save imported from the 9a format"); }
    }

    void SavePrestige()
    {
        lock (_prestigeSaves)
            WriteSnapshot(_prestigeSavePath, _prestigeSaves.Select(e =>
                $"{e.Key}|{e.Value.Rank}|{string.Join(";", e.Value.Lives)}|{string.Join(",", e.Value.Tabs)}|{e.Value.Life},{e.Value.Mana},{e.Value.Speed}|{e.Value.Pending}|{e.Value.Seen}"));
    }

    PrestigeRec PrestigeRecOf(string name)
    {
        PrestigeRec? rec;
        lock (_prestigeSaves)
        {
            if (_prestigeSaves.TryGetValue(name, out rec)) return rec;
            _prestigeSaves[name] = rec = new PrestigeRec();
        }
        SavePrestige();
        return rec;
    }

    // The old Prestige mod's rank (its recorded lives), only to import a 9a line.
    static int PrestigeRankOf(string name)
    {
        try
        {
            var json = CharacterSaves.ModuleData(name, PrestigeHistoryKey);
            if (string.IsNullOrEmpty(json)) return 0;
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array ? doc.RootElement.GetArrayLength() : 0;
        }
        catch { return 0; }
    }

    static int PrestigeLevelFor(int rank) => Math.Min(PrestigeBaseLevel + PrestigeLevelsPerRank * (rank - 1), PrestigeLevelCap);

    static int PrestigeValue(string reward, int rank) => reward switch
    {
        "Life" => PrestigeLife, "Mana" => PrestigeMana, "MovementSpeed" => PrestigeSpeed, _ => PrestigeGoldBase + PrestigeGoldPerRank * rank,
    };

    // Null when the reward can still be chosen; gold never uses a choice.
    static string? PrestigeRewardError(PrestigeRec rec, string reward)
    {
        if (reward == "Gold") return null;
        if (rec.Choices >= PrestigeMaxChoices) return "all permanent choices used";
        int n = reward switch { "Life" => rec.Life, "Mana" => rec.Mana, _ => rec.Speed };
        return n >= PrestigeMaxPerType ? $"{reward} is capped" : null;
    }

    static string? PrestigeEligible(Player player, PrestigeRec rec)
    {
        int need = PrestigeLevelFor(rec.Rank + 1);
        if (player.Pools.Level < need) return $"Reach level {need}.";
        if (player.Closed || player.LeavingArea || !Game.OwnHideout(player)) return "Return to your own hideout.";
        if (rec.Pending.Length > 0) return "A retirement is already pending.";
        if (Game.ItemsOf(player).Items(PlayerInventories.PassiveJewels).Count > 0) return "Remove your passive jewels before retiring.";
        if (player.PlayerLife == 0) return "You must be alive.";
        if (player.PendingTransfer is not null || player.BuildImport.HasPending) return "Finish your area change or build import first.";
        return null;
    }

    static string PrestigeWhat(string reward, int value) => reward switch
    {
        "Life" => $"+{value} maximum Life", "Mana" => $"+{value} maximum Mana", "MovementSpeed" => $"{value}% increased Movement Speed", _ => $"{value} league gold",
    };

    static string PrestigeLives(PrestigeRec rec) => rec.Lives.Count == 0 ? "" : " Past lives: " + string.Join(", ", rec.Lives.Select(l =>
    {
        var p = l.Split(':');
        if (p.Length < 2) return l;
        string times = string.Join(", ", RecordLevels.Select((lvl, i) => p.Length > 2 + i && long.TryParse(p[2 + i], out long s) && s > 0 ? $"{lvl} in {Span(s)}" : null).OfType<string>());
        return $"rank {p[0]} Depth {p[1]}{(times.Length > 0 ? $" ({times})" : "")}";
    })) + ".";

    // ---- hooks
    void HookPrestige(string id)
    {
        LoadPrestige();

        // A crash between the SQLite commit and the rank file leaves a pending retirement.
        // Only the committed level-one reset can finish it. Never run the gear transfer twice.
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            string name = CharacterKey(player);
            lock (_prestigeOffers) _prestigeOffers.Remove(name);
            lock (_treeOffers) _treeOffers.Remove(name);
            lock (_offers) _offers.Remove(name);
            var rec = PrestigeRecOf(name);
            if (rec.Pending.Length > 0)
            {
                var account = OwnedCharacter(new SqliteAccountStore(Saves.Db), player);
                string reward = rec.Pending.Split(':')[0];
                if (account.Level == 1 && CharacterSaves.Load(account.Name)?.Experience == 0
                    && (reward == RetirePick || PrestigeRewards.Contains(reward)))
                    FinishRetirement(rec, Of(player), reward, "");
                else lock (_prestigeSaves) rec.Pending = "";
                SavePrestige();
            }
            if (rec.Rank > rec.Seen) PrestigeReset(player, rec);

            if (NavaliInHideout && Game.OwnHideout(player)) _ = PlaceChronicler(player);
            // v38.6: hideout travel needs a last town (Travel.HasReachedTown); the reset cleared it. Set before the Loop's hook,
            // so its "not part of the league" redirect off the intro beach works. 0x235c = Lioneye's Watch (core's default).
            if (rec.Rank > 0 && player.Character.LastTown == 0)
            {
                player.Character.LastTown = 0x235c;
                _mod.Log($"endlessstrand {name}: prestige: last town set to Lioneye's Watch");
            }
            if (rec.Rank > 0) _ = PrestigeSkipTutorials(player);   // v38.4: a prestiged character never sees the tutorials again
            if (rec.Rank > 0 && player.Layout.Id == GameServer.Core.Accounts.AccountService.StartingArea) _ = PrestigeHome(player);   // v38.5
        });

        GameEvents.CharacterAtRest.Add(id, async player =>
        {
            string name = CharacterKey(player);
            PrestigeRec? rec;
            lock (_prestigeSaves) _prestigeSaves.TryGetValue(name, out rec);
            if (rec is not { Pending.Length: > 0 } || rec.Retiring != player.VitalsSessionId) return;
            try { ApplyPrestigeReset(player, rec); }
            catch (Exception e)
            {
                _mod.Log($"endlessstrand {name}: prestige reset failed: {e.GetBaseException().Message}");
                lock (_prestigeSaves) rec.Pending = "";
                SavePrestige();
            }
        });

        GameEvents.PlayerStatSources.Add(id, (player, sources) =>
        {
            PrestigeRec? rec;
            lock (_prestigeSaves) _prestigeSaves.TryGetValue(CharacterKey(player), out rec);
            if (rec is null || rec.Choices == 0) return sources;
            var with = new Dictionary<uint, int>(sources);
            void Add(string stat, int v) { if (v == 0) return; uint s = Stat.Of(stat); with[s] = with.GetValueOrDefault(s) + v; }
            Add("base_movement_velocity_+%", rec.Speed * PrestigeSpeed);
            return with;
        });

        // Life and mana are pools: PlayerStatSources never reaches them (found with the tree's Vigor, Dec 8).
        GameEvents.PoolSources.Add(id, (player, sources, attributes) =>
        {
            PrestigeRec? rec;
            lock (_prestigeSaves) _prestigeSaves.TryGetValue(CharacterKey(player), out rec);
            if (rec is null || rec.Life + rec.Mana == 0) return;
            void Add(string stat, int v) { if (v == 0) return; uint s = Stat.Of(stat); sources[s] = sources.GetValueOrDefault(s) + v; }
            Add("base_maximum_life", rec.Life * PrestigeLife);
            Add("base_maximum_mana", rec.Mana * PrestigeMana);
            lock (_treeProof) if (_treeProof.Add((player.InstanceNumber, $"prestige{rec.Life},{rec.Mana}")))
                _mod.Log($"endlessstrand {Name(player)}: prestige pool sources in {player.InstanceNumber}: life +{rec.Life * PrestigeLife}, mana +{rec.Mana * PrestigeMana}");
        });

        GameEvents.NpcTalk.Add(id, async (player, npcId, npc) =>
        {
            if (npc.Npc.Name != ChroniclerName || !Game.OwnHideout(player)) return false;
            lock (_prestigeTalkAt)
            {
                if (_prestigeTalkAt.TryGetValue(CharacterKey(player), out var last) && (DateTime.UtcNow - last).TotalSeconds < 3) { _ = EndPrestigeTalk(player); return true; }
                _prestigeTalkAt[CharacterKey(player)] = DateTime.UtcNow;
            }
            try { await PrestigeTalk(player); }
            catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: prestige talk failed: {e.GetBaseException().Message}"); await EndPrestigeTalk(player); }
            return true;
        });

        foreach (ushort op in new[] { InstanceNpcs.BuyId, InstanceNpcs.CtrlBuyId })
        {
            ushort code = op;
            GameEvents.Packet(code).Add(id, async (player, bytes) =>
            {
                PrestigeOffer? o;
                lock (_prestigeOffers) _prestigeOffers.TryGetValue(CharacterKey(player), out o);
                if (o is not { Open: true }) return false;
                uint item = code == InstanceNpcs.BuyId ? InstanceNpcs.ReadBuy(bytes).ItemId
                    : InstanceNpcs.ReadCtrlBuy(bytes).ItemId;
                return await TakePrestige(player, o, item);
            });
        }

        GameEvents.RewardClosing.Add(id, async player =>
        {
            PrestigeOffer? o;
            lock (_prestigeOffers) _prestigeOffers.TryGetValue(CharacterKey(player), out o);
            if (o is not { Open: true }) return false;
            await ClosePrestigeWindow(player, o, "closed");
            return true;
        });
    }

    // v38.4: the same flags the HUD "Skip All Tutorials" button sets (Quests.AllTutorialFlags). The prestige reset writes a
    // fresh save without quest flags, so tutorials came back; set them again on every entry while they're missing.
    async Task PrestigeSkipTutorials(Player player)
    {
        try
        {
            await Task.Delay(1500, _stopping);
            if (player.Closed || player.LeavingArea) return;
            var world = Program.WorldOf(player);
            if (world.HasQuestFlag(Quests.CompletedAllTutorials)) return;
            await world.SetQuestFlagsAsync(Quests.AllTutorialFlags);
            _mod.Log($"endlessstrand {Name(player)}: prestige: tutorials skipped ({Quests.AllTutorialFlags.Count} flags)");
        }
        catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: prestige tutorial skip failed: {e.GetBaseException().Message}"); }
    }

    // v38.5: a prestiged character logging in on the intro beach (the reset puts the account record there) goes home.
    async Task PrestigeHome(Player player)
    {
        try
        {
            await Task.Delay(1500, _stopping);
            if (player.Closed || player.LeavingArea || Game.OwnHideout(player)) return;
            _mod.Log($"endlessstrand {Name(player)}: prestige: intro beach skipped, sent home");
            await Game.WarpToHideout(player, "Endless Strand: prestige home");
        }
        catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: prestige home failed: {e.GetBaseException().Message}"); }
    }

    PrestigeOffer OfferOf(string name)
    {
        lock (_prestigeOffers)
        {
            if (!_prestigeOffers.TryGetValue(name, out var o)) _prestigeOffers[name] = o = new PrestigeOffer();
            return o;
        }
    }

    async Task PrestigeTalk(Player player)
    {
        string name = CharacterKey(player);
        var rec = PrestigeRecOf(name);
        var o = OfferOf(name);
        if (o.Picked is not null && o.Rank == rec.Rank && (DateTime.UtcNow - o.PickedAt).TotalSeconds <= PrestigeConfirmSeconds)
        {
            await PrestigeRetire(player, o, rec);
            return;
        }
        o.Picked = null;
        if (TreeEnabled) { await TreeTalk(player, rec); return; }   // the prestige tree replaced the reward window (Tree)
        int need = PrestigeLevelFor(rec.Rank + 1);
        string? why = PrestigeEligible(player, rec);
        _mod.Log($"endlessstrand {name}: prestige talk: rank {rec.Rank}, next at level {need} (level {player.Pools.Level}), {(why is null ? "eligible" : "not eligible")}");
        if (why is not null)
        {
            await EndPrestigeTalk(player);
            await Say(player, $"Prestige rank {rec.Rank}. Rank {rec.Rank + 1} at level {need}. {why}{PrestigeLives(rec)}", "Prestige");
            return;
        }
        await OpenPrestigeWindow(player, o, rec);
    }

    async Task OpenPrestigeWindow(Player player, PrestigeOffer o, PrestigeRec rec)
    {
        string name = CharacterKey(player);
        if (player.NpcRewardOffer is not null) return;
        lock (_offers) if (_offers.TryGetValue(name, out var ro) && ro.Open) return;
        if (Game.ItemsFor(player) is not ItemCatalog items) return;
        var jewel = ChoiceBases.Select(b => items.Find(b)).FirstOrDefault(t => t is { Supported: true });
        o.Choices.Clear();
        var built = new List<(uint, Item)>();
        foreach (var reward in PrestigeRewards)
        {
            if (PrestigeRewardError(rec, reward) is not null) continue;
            int v = PrestigeValue(reward, rec.Rank);
            Item? it = null;
            if (reward == "Gold")
            {
                if (items.Find(GoldBase) is { Supported: true } gold) it = ItemCatalog.Create(gold) with { StackSize = (ushort)Math.Clamp(v, 1, 60000) };
            }
            else if (jewel is not null)
            {
                ushort row = PrestigeRows.First(r => r.Reward == reward).Row;
                IReadOnlyList<uint> words = [];
                try
                {
                    if (Game.RollsFor(player) is ItemRolls rolls) words = rolls.RareName(jewel, Random.Shared);
                }
                catch { }
                it = ItemCatalog.Create(jewel) with { Rarity = ItemRarity.Rare, Identified = true, Mods = [new ItemMod(ModSection.Explicit, row, [v])], NameWords = words };
            }
            if (it is null) continue;
            uint cid = Interlocked.Increment(ref _choiceIds);
            o.Choices.Add((cid, reward, v));
            built.Add((cid, it));
        }
        if (built.Count == 0)
        {
            await EndPrestigeTalk(player);
            await Say(player, "Prestige: no reward choice is left.", "Prestige");
            return;
        }
        player.InNpcTalk = false;   // her dialogue gives way to the window
        o.Open = true;
        o.Rank = rec.Rank;
        var ip = Program.PlayerOf(player);
        await ip.Send(InstanceInventories.AddInventory(0x600, NpcShops.Tab, NpcShops.Manager, QuestRewardCatalog.Arrange(built, items)), $"0x00c0 Endless Strand prestige: {built.Count} choices");
        await ip.Send(InstanceNpcs.OpenQuestReward(0x600, PickOfferRow), "0x0087 Endless Strand prestige window");
        _mod.Log($"endlessstrand {name}: prestige window rank {rec.Rank}: {string.Join(" | ", o.Choices.Select(c => $"{c.Reward} {c.Value}"))}");
    }

    async Task ClosePrestigeWindow(Player player, PrestigeOffer o, string why)
    {
        o.Open = false;
        var ip = Program.PlayerOf(player);
        await ip.Send(InstanceItems.InventoryChange(0x600, 1, [.. o.Choices.Select(c => c.Id)], [], NpcShops.Manager), $"0x00bf Endless Strand prestige: choices removed ({why})");
        player.InNpcTalk = false;
        Program.WorldOf(player).NpcEndTalk();
        await ip.Send(InstanceNpcs.Talk(0), "0x0084 Endless Strand prestige: dialogue ended");
    }

    Task EndPrestigeTalk(Player player)
    {
        player.InNpcTalk = false;   // core opened the interaction: clear it, or the client keeps re-trying (flashing, stuck)
        Program.WorldOf(player).NpcEndTalk();   // core's end-talk order (BreachHub): flag, world, client
        return Program.PlayerOf(player).Send(InstanceNpcs.Talk(0), "0x0084 Endless Strand prestige: dialogue ended");
    }

    async Task<bool> TakePrestige(Player player, PrestigeOffer o, uint itemId)
    {
        var c = o.Choices.FirstOrDefault(x => x.Id == itemId);
        if (c.Reward is null) return false;
        o.Picked = c.Reward; o.Value = c.Value; o.PickedAt = DateTime.UtcNow;
        await ClosePrestigeWindow(player, o, "taken");
        _mod.Log($"endlessstrand {Name(player)}: prestige pick rank {o.Rank + 1}: {c.Reward} {c.Value}");
        await Say(player, $"Prestige rank {o.Rank + 1}: {PrestigeWhat(c.Reward, c.Value)}. Talk to Navali again within 2 minutes to retire: your gear goes to a new stash tab, this life resets to level 1.", "Prestige");
        return true;
    }

    async Task PrestigeRetire(Player player, PrestigeOffer o, PrestigeRec rec)
    {
        string name = CharacterKey(player);
        string? why = PrestigeEligible(player, rec) ?? (o.Picked == RetirePick ? null : PrestigeRewardError(rec, o.Picked!));
        if (why is not null) { o.Picked = null; await EndPrestigeTalk(player); await Say(player, $"Prestige stopped: {why}", "Prestige"); return; }
        await EndPrestigeTalk(player);

        // Only this connection can complete a retirement. Leave gear untouched until Gateway
        // has saved the session and blocked a second login in CharacterAtRest.
        lock (_prestigeSaves)
        {
            if (rec.Pending.Length != 0) return;
            rec.Pending = $"{o.Picked}:{o.Value}";
            rec.Retiring = player.VitalsSessionId;
        }
        lock (_prestigeOffers) _prestigeOffers.Remove(name);
        try { await Program.EndAsync(player, "endless strand prestige", "Navali is recording this life. Select your character again."); }
        catch (Exception e)
        {
            lock (_prestigeSaves) rec.Pending = "";
            _mod.Log($"endlessstrand {name}: prestige session end: {e.GetBaseException().Message}");
        }
    }

    // After the session is saved: the character becomes a fresh level-1 start. Gear rows (CharacterBuildImports.Replaced) are
    // moved to a Prestige tab in the reset transaction and replaced by the class start kit.
    void ApplyPrestigeReset(Player player, PrestigeRec rec)
    {
        string name = CharacterKey(player);
        var parts = rec.Pending.Split(':');
        string reward = parts[0];
        int value = parts.Length > 1 && int.TryParse(parts[1], out int v) ? v : 0;
        var catalog = Game.ItemsFor(player);
        string character = Name(player);
        string tab = "";
        if (!player.Closed || player.TransferAccepted || player.PendingTransfer is not null || player.BuildFinalized
            || player.BuildImport.HasPending || player.BuildImport.Confirmed is not null || player.PlayerLife == 0
            || Program.InGame.Keys.Any(other => !ReferenceEquals(other, player) && !other.Closed && other.Character.Id == player.Character.Id))
            throw new InvalidOperationException("Character is not at rest");
        var progress = Of(player);
        SavePrestige();
        int kitItems = 0;
        Saves.Atomically(() =>
        {
            var store = new SqliteAccountStore(Saves.Db);
            var record = OwnedCharacter(store, player);
            var prev = CharacterSaves.Load(character) ?? throw new InvalidOperationException("Missing character save");
            if (CharacterSaves.LevelOf(prev, record.Level) < PrestigeLevelFor(rec.Rank + 1)
                || Game.SkillsFor(player).RowOfClass((int)record.Class) != player.Character.ClassRow)
                throw new InvalidOperationException("Character no longer qualifies for retirement");
            if (catalog.Error is not null || !ClientTables.Has("Characters") || !ClientTables.Has("SkillGems"))
                throw new InvalidOperationException("Missing starter item data");
            tab = MoveGearToTab(player, prev);
            if (reward == "Gold" && Game.PersonalStashOf(player).AddGold(value) == uint.MaxValue)
                throw new InvalidOperationException("Not enough room for the gold reward");
            var inv = prev.Inventories.Where(kv => !CharacterBuildImports.Replaced.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            uint next = inv.Values.SelectMany(l => l).Select(i => i.Id).DefaultIfEmpty(0u).Max();
            var (weapon, tutorial) = StartKit(catalog, player.Character.ClassRow, inv, ref next, ref kitItems);
            // v38.5: no intro beach after a prestige (the character is sent home): the start weapon goes straight into the
            // main hand with the start skill + support gems socketed. No StartWeapon / Tutorial record = no beach weapon,
            // no tutorial chest, and core starts the character with every tutorial flag (Progression: Tutorial null).
            if (weapon is not null)
            {
                var gems = new[] { tutorial?.SkillGem, tutorial?.SupportGem };
                var socks = (weapon.Sockets ?? []).Select((sk, i) => sk with { Gem = i < gems.Length ? gems[i] : null }).ToList();
                inv[PlayerInventories.Weapon1] = [new CharacterSaves.SavedPlacement(++next, 0, 0, weapon with { Sockets = socks })];
                kitItems++;
                weapon = null;
                tutorial = null;
            }
            var data = prev.ModuleData?.Where(kv => !PrestigeDroppedData.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            var fresh = new CharacterSaves.Save(inv, Experience: 0, Waypoints: prev.Waypoints, Gold: prev.Gold,
                StartWeapon: weapon, PortalCosmetic: prev.PortalCosmetic, Cosmetics: prev.Cosmetics, SkillCosmetics: prev.SkillCosmetics,
                SelectedHideout: prev.SelectedHideout, Tutorial: tutorial, HideoutPlacements: prev.HideoutPlacements,
                MonsterStatues: prev.MonsterStatues, Sulphite: prev.Sulphite, AtlasPassivePresets: prev.AtlasPassivePresets,
                AtlasPassivePoints: prev.AtlasPassivePoints, SelectedAtlasLayout: prev.SelectedAtlasLayout,
                ModuleData: data is { Count: > 0 } ? data : null) { Unknown = prev.Unknown };
            CharacterSaves.Write(character, fresh);
            store.UpdateCharacter(record with { Level = 1, AreaId = GameServer.Core.Accounts.AccountService.StartingArea });   // LastTown kept: hideout travel needs a reached town (v38.6)
            if (store.GetCharacter(record.Id)?.Level != 1) throw new InvalidOperationException("Account reset failed");
            Saves.FlushSession(character, player.Character.Account, record.League);
        });
        FinishRetirement(rec, progress, reward, tab);
        CharacterSaves.ForgetExperience(character);
        PlayerInventories.Invalidate(character);
        CharacterEquipmentState.Replaced(character);
        SavePrestige();
        _mod.Log($"endlessstrand {name}: prestige at rest: saved character reset to level 1 (rank {rec.Rank}, {reward} {value}, kit {kitItems} items, choices {rec.Life}/{rec.Mana}/{rec.Speed})");
    }

    void FinishRetirement(PrestigeRec rec, Progress progress, string reward, string tab)
    {
        lock (_prestigeSaves)
        {
            if (tab.Length > 0) rec.Tabs.Add(tab);
            rec.Lives.Add($"{rec.Rank + 1}:{progress.Best}:{string.Join(":", progress.LevelSeconds)}:{reward}");
            rec.Rank++;
            switch (reward) { case "Life": rec.Life++; break; case "Mana": rec.Mana++; break; case "MovementSpeed": rec.Speed++; break; }
            rec.Pending = "";
        }
    }

    // The class's start kit as core's PlayerInventories.StartKit builds it (private there): start weapon (pending on the
    // beach), tutorial gems, 2 life + 1 mana flask, 3 Scrolls of Wisdom (only if the main inventory is empty: it is carried).
    static (CharacterSaves.SavedItem? Weapon, CharacterSaves.OpeningTutorial? Tutorial) StartKit(ItemCatalog catalog, int classRow,
        Dictionary<byte, List<CharacterSaves.SavedPlacement>> inv, ref uint next, ref int count)
    {
        if (catalog.Error is not null || !ClientTables.Has("Characters") || !ClientTables.Has("SkillGems")) return (null, null);
        var g = ClientTables.Table("SkillGems");
        var row = ClientTables.Table("Characters")[classRow];
        CharacterSaves.SavedItem? weapon = null;
        CharacterSaves.OpeningTutorial? tutorial = null;
        if (row.Ints("StartWeapons") is [var w, ..] && catalog.Row(w) is { Supported: true } wt)
            weapon = CharacterSaves.ToSaved(ItemCatalog.Create(wt, [new ItemSocket(SocketColour.White), new ItemSocket(SocketColour.White)], [2]));
        ItemCatalog.BaseType? Gem(string column) => row.IntOrNull(column) is int k ? catalog.Row(g[k].Int("BaseItemTypesKey")) : null;
        if (Gem("StartSkillGem") is { Supported: true } skill && Gem("StartSupportGem") is { Supported: true } support)
            tutorial = new(CharacterSaves.ToSaved(ItemCatalog.Create(skill)), CharacterSaves.ToSaved(ItemCatalog.Create(support)), Id: Guid.NewGuid().ToString("N"));
        var flasks = new List<CharacterSaves.SavedPlacement>();
        foreach (var (x, path) in new[] { (0, "Metadata/Items/Flasks/FlaskLife1"), (1, "Metadata/Items/Flasks/FlaskLife1"), (4, "Metadata/Items/Flasks/FlaskMana1") })
            if (catalog.Find(path) is { Supported: true } f) { flasks.Add(new(++next, (byte)x, 0, CharacterSaves.ToSaved(ItemCatalog.Create(f)))); count++; }
        if (flasks.Count > 0) inv[PlayerInventories.Flask] = flasks;
        if ((!inv.TryGetValue(PlayerInventories.MainInventory, out var main) || main.Count == 0)
            && catalog.Find("Metadata/Items/Currency/CurrencyIdentification") is { Supported: true } wisdom)
        {
            inv[PlayerInventories.MainInventory] = [new(++next, 0, 0, CharacterSaves.ToSaved(ItemCatalog.Create(wisdom) with { StackSize = 3 }))];
            count++;
        }
        return (weapon, tutorial);
    }

    static AccountCharacter OwnedCharacter(SqliteAccountStore store, Player player)
    {
        if (player.Character.Id is not Guid id || store.GetCharacter(id) is not { } record
            || record.Name != Name(player) || record.League != player.Character.League
            || record.HardcoreDeath is not null || player.Character.HardcoreDeathRecorded
            || player.Character.Account is not { Length: > 0 } account
            || !(Guid.TryParse(account, out var accountId) && record.AccountId == accountId
                || string.Equals(store.GetAccount(record.AccountId)?.Name, account, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Character, league or account changed during retirement");
        return record;
    }

    static string MoveGearToTab(Player player, CharacterSaves.Save saved)
    {
        var items = Game.ItemsOf(player);
        var ids = new List<uint>();
        foreach (byte row in CharacterBuildImports.Replaced)
        {
            var live = items.Items(row);
            var expected = saved.Inventories.GetValueOrDefault(row) ?? [];
            if (live.Count != expected.Count || expected.Any(e => !live.Any(i => i.Id == e.Id && i.Item.TypeHash == e.Item.Type)))
                throw new InvalidOperationException("Equipment differs from saved inventory");
            ids.AddRange(live.Select(i => i.Id));
        }
        if (ids.Count == 0) return "";
        var stash = Game.PersonalStashOf(player);
        int tab = stash.AddTabs(GearTabType, 1, "Prestige", 0xd4, 0xaf, 0x37)[0];
        foreach (uint id in ids)
            if (ItemMoves.InventoryToStash(stash, items, tab, id, Game.ShapeOf, out string why) is null)
                throw new InvalidOperationException($"Cannot stash gear {id}: {why}");
        if (CharacterBuildImports.Replaced.Any(row => items.Items(row).Count != 0))
            throw new InvalidOperationException("Some equipment could not be moved");
        return stash.NameOf(tab);
    }

    void PrestigeReset(Player player, PrestigeRec rec)
    {
        string name = CharacterKey(player);
        var p = Of(player);
        int best = p.Best;
        p.Depth = p.Best = TreeValue(name, "headstart"); p.Kit = false; p.ClearedInstance = 0; p.Started = 0; p.LevelSeconds = new long[3];
        p.Uniques.Clear(); p.Supports.Clear(); p.Acts.Clear();
        lock (p.Rogue) p.Rogue.Offers = 0;
        lock (_runs) _runs.Remove(name);
        lock (_pendingCurrency) _pendingCurrency.Remove(name);
        WipeRogue(player);   // saves and pushes the tracker
        PactWipe(name);   // Pacts belong to one life
        lock (_prestigeSaves) rec.Seen = rec.Rank;
        SavePrestige();
        _mod.Log($"endlessstrand {name}: prestige reset to rank {rec.Rank} (last life best Depth {best}): Depth {p.Depth}, picks wiped, kit and milestones again");
        _ = Say(player, $"Prestige rank {rec.Rank}: a new life begins. Depth {p.Depth}.", "Prestige");
    }

    // /strand prestige status | ready | pick <life|mana|speed|gold> | undo (dev; nothing here counts toward records)
    async Task PrestigeDev(Player player, string[] args)
    {
        string name = CharacterKey(player);
        var rec = PrestigeRecOf(name);
        var o = OfferOf(name);
        string sub = args.Length > 0 ? args[0] : "status";
        switch (sub)
        {
            case "ready":
                await Say(player, $"Prestige (dev): rank {rec.Rank + 1} needs level {PrestigeLevelFor(rec.Rank + 1)}: run /set_level {PrestigeLevelFor(rec.Rank + 1)}, then talk to Navali.", "Prestige");
                break;
            case "pick":
                string reward = args.Length > 1 ? args[1].ToLowerInvariant() switch { "life" => "Life", "mana" => "Mana", "speed" => "MovementSpeed", "gold" => "Gold", _ => "" } : "";
                if (reward.Length == 0) { await Say(player, "Prestige (dev): /strand prestige pick <life|mana|speed|gold>", "Prestige"); return; }
                if ((PrestigeEligible(player, rec) ?? PrestigeRewardError(rec, reward)) is { } why) { await Say(player, $"Prestige (dev): {why}", "Prestige"); return; }
                o.Picked = reward; o.Value = PrestigeValue(reward, rec.Rank); o.Rank = rec.Rank; o.PickedAt = DateTime.UtcNow;
                _mod.Log($"endlessstrand {name}: prestige pick rank {rec.Rank + 1}: {reward} {o.Value} (dev)");
                await Say(player, $"Prestige (dev): {PrestigeWhat(reward, o.Value)} picked. Talk to Navali within 2 minutes to retire.", "Prestige");
                break;
            case "undo":
                o.Picked = null;
                lock (_prestigeSaves) rec.Pending = "";
                SavePrestige();
                _mod.Log($"endlessstrand {name}: prestige undo (dev)");
                await Say(player, "Prestige (dev): pick and pending retirement cleared.", "Prestige");
                break;
            default:
                string status = $"rank {rec.Rank} (seen {rec.Seen}), next at level {PrestigeLevelFor(rec.Rank + 1)}, choices life {rec.Life} mana {rec.Mana} speed {rec.Speed} ({rec.Choices}/{PrestigeMaxChoices}), "
                    + $"picked {o.Picked ?? "-"}, pending {(rec.Pending.Length > 0 ? rec.Pending : "-")}, tabs {(rec.Tabs.Count > 0 ? string.Join(", ", rec.Tabs) : "-")}";
                _mod.Log($"endlessstrand {name}: prestige status: {status}");
                await Say(player, $"Prestige (dev): {status}.{PrestigeLives(rec)}", "Prestige");
                break;
        }
    }

    async Task PlaceChronicler(Player player)
    {
        try
        {
            await Task.Delay(1500, _stopping);   // let the hideout finish entering
            if (player.Closed || player.LeavingArea || !Game.OwnHideout(player)) return;
            lock (player.Npcs) if (player.Npcs.Values.Any(n => n.Npc.Name == ChroniclerName)) return;
            if (Game.Npcs.Find(ChroniclerActor) is not { Supported: true } npc || npc.Id != ChroniclerActor)
            { _mod.Log("endlessstrand: prestige: stock Navali actor not found"); return; }
            var (px, py) = Program.PlayerOf(player).Position;
            (int X, int Y) at = (px - 20, py + 12);
            if (player.Layout.Walkable is { } walk && !walk(at.X, at.Y)) at = player.Layout.Near(at);
            uint oid = await Game.SpawnNpc(player, npc with { Name = ChroniclerName }, at.X, at.Y, 0f);
            _mod.Log($"endlessstrand {Name(player)}: prestige Navali placed at ({at.X}, {at.Y}), id {oid}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: prestige Navali not placed: {e.GetBaseException().Message}"); }
    }
}
