using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: milestones. Passives, ascendancy, quest gem rewards at Lilly, level records.
public sealed partial class EndlessStrandMod
{
    const string LillyHideout = "Metadata/NPC/Epilogue/LillyHideout";

    const int FirstQuestOffer = 0;   // a1q1: the starting chest gives its gems

    static QuestRewardCatalog? _rewards;

    static HashSet<int>? _campaignOffers;

    // Campaign quest offers only (a1q2, a3q11b, a7q8_offer ...): not Tencent copies, Heist, Atlas or the bandit respec.
    static HashSet<int> CampaignOffers()
    {
        if (_campaignOffers is { } known) return known;
        var rows = new HashSet<int>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine("data", "tables", "QuestRewardOffers.json")));
            var list = doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array ? doc.RootElement : doc.RootElement.GetProperty("rows");
            int i = 0;
            foreach (var row in list.EnumerateArray())
            {
                string offerId = row.TryGetProperty("Id", out var v) ? v.GetString() ?? "" : "";
                if (System.Text.RegularExpressions.Regex.IsMatch(offerId, @"^a\d+q\d+[a-z]?(_offer)?$")) rows.Add(i);
                i++;
            }
        }
        catch { }
        return _campaignOffers = rows;
    }

    // Waiting quest gem rewards: offers with gem choices for the class, not taken, whose lowest gem requirement the character meets.
    // Off (design, Dec 10): the gem choices stacked up, fluff currency buys gems at Lilly anyway, and every prestige handed
    // them all out again. Lilly's shop, the ascendancy picker and waiting picks at Lilly stay.
    static readonly bool QuestGemRewardsEnabled = false;

    List<(int Row, int Level)> WaitingRewards(Player player)
    {
        if (!QuestGemRewardsEnabled) return [];
        _rewards ??= QuestRewardCatalog.Load();
        if (Game.ItemsFor(player) is not ItemCatalog items) return [];
        var skills = Game.SkillsFor(player);
        int cls = player.Character.ClassRow, level = player.Pools.Level;
        var list = new List<(int Row, int Level)>();
        foreach (var offer in _rewards.Offers)
        {
            if (!CampaignOffers().Contains(offer.Row)) continue;
            if (offer.Row == FirstQuestOffer || offer.TakenFlag is not { } taken || Game.ClientHasQuestFlag(player, taken)) continue;
            // Only offers whose choices the server can build: one with none would be marked taken with no window (lost).
            var choices = _rewards.Choices(offer.Row, cls).Where(c => QuestRewardCatalog.Create(c, items) is not null).ToList();
            var gems = choices.Select(c => items.Row(c.ItemRow)).OfType<ItemCatalog.BaseType>()
                .Select(t => items.Gem(t)).OfType<ItemCatalog.GemType>().Where(g => g.Variants.Count > 0).ToList();
            if (gems.Count == 0) continue;
            int req = gems.Min(g => skills.PlayerLevelReq(g.Variant(0).Effect, 1));
            if (req <= level) list.Add((offer.Row, req));
        }
        return [.. list.OrderBy(w => w.Level).ThenBy(w => w.Row)];
    }

    // Phase 5, milestones (GGG's Endless Delve): 3 passive points at levels 1, 10 ... 70 and refund points from 10, through
    // GGG's own EndlessDelvePassiveRewards flags (QuestStaticRewards). Kitava's -30% comes from the Kitava Boss Strands
    // (Phase 6: the campaign's own flags a5q6-CompletedBoss / EndGameAvailable, core ResistancePenaltyAct5/Act10). Ascendancy: 2 points at 33 / 55 / 68 / 75 (Labyrinth award tiers), the class chosen in
    // the hideout (core rule AscendancyChoiceInHideout): the selector opens on hideout entry and at Lilly until chosen.
    static readonly (int Level, string Flag, string Text)[] PassiveMilestones =
    [
        (1, "EndlessDelvePassiveRewardsStart", "+3 passive skill points"),
        (10, "EndlessDelvePassiveRewards1", "+3 passive skill points, +2 refund points"),
        (20, "EndlessDelvePassiveRewards2", "+3 passive skill points, +3 refund points"),
        (30, "EndlessDelvePassiveRewards3", "+3 passive skill points, +3 refund points"),
        (40, "EndlessDelvePassiveRewards4", "+3 passive skill points, +3 refund points"),
        (50, "EndlessDelvePassiveRewards5", "+3 passive skill points, +3 refund points"),
        (60, "EndlessDelvePassiveRewards6", "+3 passive skill points, +3 refund points"),
        (70, "EndlessDelvePassiveRewards7", "+3 passive skill points, +3 refund points"),
    ];

    static readonly (int Level, string Award)[] AscendancyMilestones = [(33, "normal"), (55, "cruel"), (68, "merciless"), (75, "eternal")];

    async Task GrantMilestones(Player player)
    {
        try
        {
            if (player.Closed) return;
            int level = player.Pools.Level;
            var world = Program.WorldOf(player);
            var due = PassiveMilestones.Where(m => level >= m.Level && !world.HasQuestFlag(m.Flag)).ToList();
            if (due.Count > 0)
            {
                await world.SetQuestFlagsAsync(due.Select(m => m.Flag).ToList());
                _mod.Log($"endlessstrand {Name(player)}: level {level} milestones {string.Join(", ", due.Select(m => m.Flag))}");
                foreach (var m in due) await Say(player, $"Level {m.Level} milestone: {m.Text}.", "Milestone", "Success");
            }
            var earned = player.Character.MainAscendancy.EarnedAwards;
            var awards = AscendancyMilestones.Where(m => level >= m.Level && !earned.Contains(m.Award)).ToList();
            if (awards.Count > 0)
            {
                int total = await world.AwardAscendancyAsync(awards.Select(m => m.Award).ToList());
                _mod.Log($"endlessstrand {Name(player)}: level {level} ascendancy awards {string.Join(", ", awards.Select(m => m.Award))} -> {total} points");
                foreach (var m in awards) await Say(player, $"Level {m.Level} milestone: +2 ascendancy points.", "Milestone", "Success");
                if (player.Character.MainAscendancy.Selection is null) await Say(player, "Choose your Ascendancy class in your hideout (or talk to Lilly there).");
            }
        }
        catch (Exception e) { _mod.Log($"endlessstrand: milestones failed: {e.GetBaseException().Message}"); }
    }

    // The league has no campaign, so Act 2's "Safe and Sound" (the normal hideout unlock) can never happen: without this a fresh
    // account has no hideout at all (/hideout, the clear portal and warp-home all refuse). The account keeps its current home
    // if it has one (another league's, an MTX one); else it gets the default. Account-wide unlock + this league's flags, so new
    // accounts and prestige resets are covered. Same steps as core NpcScripts.CreateHideoutForPlayer, minus its warp.
    async Task EnsureHideout(Player player)
    {
        if (Game.HasPersonalHideout(player) || Game.HardcoreProgressBlocked(player)) return;
        var hideout = Game.HomeHideout(player);
        if (hideout is null)
        {
            if (Game.CreateAccountHideout(player, HideoutCatalog.DefaultArea) is not { } area || HideoutCatalog.ByAreaId(area) is not { } made)
            {
                _mod.Log($"endlessstrand {Name(player)}: default hideout could not be created");
                return;
            }
            hideout = made;
        }
        await Game.SetLeagueQuestFlags(player, [Quests.League.UnlockedHideouts, Quests.League.HaveHideout]);
        if (player.Connection.PlayerSent && !player.Closed && !player.LeavingArea)
        {
            await Program.PlayerOf(player).Send(InstanceMicrotransactions.HideoutUnlocks(Game.AccountCampaignHideoutRows(player)),
                "0x01f6 hideout unlocks (Endless Strand)");
            await Game.SendWorldRecord(player, player.Id,
                InstanceEntities.PlayerHideoutsUpdate(player.Id, hideout.Hash16, GameEvents.ResolveGuildHideoutHash(player) ?? 0),
                $"0x02bc personal hideout: {hideout.Name} (Endless Strand)");
        }
        _mod.Log($"endlessstrand {Name(player)}: hideout granted: {hideout.AreaId}");
    }

    static bool AscendancyPending(Player player) =>
        player.Character.MainAscendancy.Selection is null && player.Character.MainAscendancy.EarnedAwards.Count > 0;

    async Task OfferAscendancy(Player player, int delayMs)
    {
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, _stopping);   // after the hideout has loaded on the client
            if (player.Closed || player.LeavingArea || !Game.OwnHideout(player) || !AscendancyPending(player)) return;
            await Program.PlayerOf(player).Send(InstanceWaypoints.OpenUi(InstanceWaypoints.AscendancySelectUi), "0x007b open the ascendancy class selector (Endless Strand)");
            _mod.Log($"endlessstrand {Name(player)}: ascendancy selector opened");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: ascendancy selector failed: {e.GetBaseException().Message}"); }
    }

    void HookMilestones(string id)
    {
        // Every crafting bench recipe from the start (design, Dec 10): no plaques to hunt in a Strand-only league. Unlocks are
        // league quest flags (core BenchCrafting.UnlockFlags); the recipes' own item level rules are unchanged. Checked on
        // every area entry, so new characters, prestige resets and older characters all get them once. Written silently (saved,
        // no flag packet): a live flag update makes the client show one "recipe unlocked" pop-up per recipe, while the next
        // area's player record (Player.cs: LeagueQuestFlags) carries them quietly. A new character is in the Strand first, so
        // its hideout already has every recipe.
        GameEvents.PlayerEntered.Add(id, player =>
        {
            if (Program.Bench is null || Game.HardcoreProgressBlocked(player)) return Task.CompletedTask;
            var missing = Program.Bench.UnlockFlags.Where(f => !player.Character.LeagueQuestFlags.Contains(f)).ToList();
            if (missing.Count == 0) return Task.CompletedTask;
            Game.PersonalStashOf(player).ChangeLeagueQuestFlags(missing);
            player.Character.LeagueQuestFlags.UnionWith(missing);
            _mod.Log($"endlessstrand {Name(player)}: crafting bench: {missing.Count} recipe(s) unlocked (silent)");
            return Task.CompletedTask;
        });

        // The client shows a "recipe unlocked" pop-up for every league flag that is new since its last player record, even when
        // the flags only arrive with the next area (tested Dec 12: 130 pop-ups at the first hideout). Flags it already has at
        // its first area never pop (logging in with them is silent), so a new character gets them in its league stash here,
        // before Auth assigns its first area. The area-entry write above stays for older characters and prestige resets.
        GameEvents.CharacterCreated.Add(id, ctx =>
        {
            if (Program.Bench is null) return Task.CompletedTask;
            string account = string.IsNullOrWhiteSpace(ctx.Account) ? ctx.Name : ctx.Account;
            if (AccountStash.For(AccountStash.Key(account, ctx.League), Program.Items).ChangeLeagueQuestFlags(Program.Bench.UnlockFlags))
                _mod.Log($"endlessstrand {ctx.Name}: crafting bench: every recipe unlocked at character creation");
            return Task.CompletedTask;
        });

        // Quest gem rewards at hideout Lilly: every campaign quest that rewards gems (the starting chest has a1q1's), unlocked
        // when the character meets the level of its lowest gem choice. Talking to her opens the next waiting reward window.
        GameEvents.NpcTalk.Add(id, async (player, npcId, npc) =>
        {
            if (!npc.Npc.Id.Equals(LillyHideout, StringComparison.OrdinalIgnoreCase)) return false;
            if (AscendancyPending(player)) { await OfferAscendancy(player, 0); return true; }
            var waiting = WaitingRewards(player);
            if (waiting.Count == 0) return false;
            if (!await Game.OfferNpcReward(player, waiting[0].Row)) { _mod.Log($"endlessstrand {Name(player)}: reward offer {waiting[0].Row} refused"); return false; }
            _mod.Log($"endlessstrand {Name(player)}: quest reward offer {waiting[0].Row} (level {waiting[0].Level}) opened, {waiting.Count - 1} more waiting");
            if (waiting.Count > 1) await Say(player, $"Quest rewards: {waiting.Count - 1} more waiting. Talk to Lilly again after picking.");
            return true;
        });

        GameEvents.PlayerLevelUp.Add(id, async (player, level) =>
        {
            await GrantMilestones(player);
            var pr = Of(player);
            int slot = Array.IndexOf(RecordLevels, level);
            if (slot >= 0 && pr.Started != 0 && pr.LevelSeconds[slot] == 0)
            {
                pr.LevelSeconds[slot] = (long)TimeSpan.FromTicks(DateTime.UtcNow.Ticks - pr.Started).TotalSeconds;
                Save();
                _mod.Log($"endlessstrand {Name(player)}: reached level {level} in {Span(pr.LevelSeconds[slot])}");
                await Say(player, $"Endless Strand record: level {level} in {Span(pr.LevelSeconds[slot])}.", "Record", "Success");
            }
            var waiting = WaitingRewards(player);
            if (waiting.Any(w => w.Level == level)) await Say(player, $"New quest reward at Lilly in your hideout ({waiting.Count} waiting).", "Lilly");
            _ = PushState(player);
        });
    }
}
