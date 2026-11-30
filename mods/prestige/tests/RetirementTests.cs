using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Storage;
using AccountCharacter = GameServer.Core.Accounts.Character;

public static class RetirementTests
{
    public static void Run()
    {
        if (!File.Exists("data/client.db") || !Directory.Exists("sql/updates/characters"))
            throw new InvalidOperationException("Run the prestige tests with the bootstrapped LocalExile server as the working directory.");
        string scratch = Path.Combine(Path.GetTempPath(), "prestige-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        string database = Path.Combine(scratch, "characters.db");
        Saves.Open(database);
        try
        {
            WorldLoader.Load();
            var settings = new PrestigeSettings();
            var accounts = new SqliteAccountStore(Saves.Db);
            var now = DateTimeOffset.UtcNow;
            var record = new AccountCharacter(Guid.NewGuid(), Guid.NewGuid(), "PrestigeTestWitch", CharacterClass.Witch,
                81, "Standard", "2_11_endgame_town", now, now, LastTown: "2_11_endgame_town");
            accounts.AddCharacter(record);
            var player = new Player(new(1, "2_11_endgame_town", 100, 100, 10, 10, null, []), 1, 1) { PlayerLife = 150 };
            player.Character.Name = record.Name;
            player.Character.Id = record.Id;
            player.Character.League = record.League;
            player.Character.Account = record.AccountId.ToString();
            player.Character.ClassRow = global::Program.Skills.RowOfClass((int)record.Class);
            var stash = Game.PersonalStashOf(player);
            stash.AddGold(742);
            string stashKey = AccountStash.Key(player.Character.Account, record.League);

            var valuable = CharacterSaves.ToSaved(ItemCatalog.Create(global::Program.Items.Find("Metadata/Items/Currency/CurrencyIdentification")!))
                with { StackSize = 17 };
            var save = new CharacterSaves.Save(new() { [PlayerInventories.MapDevice] = [new(1, 0, 0, valuable)] },
                Passives: [11], Waypoints: ["1_1_town"], Visited: ["2_11_endgame_town"], QuestFlags: [Quests.EndGameAvailable],
                Gold: 18, PortalCosmetic: 2, SelectedHideout: "HideoutCoastal",
                ModuleData: new() { ["other.example"] = "keep" });
            CharacterSaves.Write(record.Name, save with
            {
                Inventories = new(save.Inventories) { [PlayerInventories.Cursor] = [new(7, 0, 0, valuable)] }
            });
            Check(PrestigeRetirement.Check(player, settings, 0, PrestigeReward.Gold) is not null, "unbanked cursor blocks");
            CharacterSaves.Write(record.Name, save with { StartWeapon = valuable });
            Check(PrestigeRetirement.InventoryRefusal(player) is not null, "unclaimed nonstandard beach item is protected");
            CharacterSaves.Write(record.Name, save);
            var skipped = save with { ModuleData = new() { ["skip-campaign:applied"] = "1" } };
            Check(!PrestigeRetirement.HasEarnedKitava(skipped), "synthetic Kitava completion cannot qualify");
            var replay = PrestigeRetirement.NewLife(skipped, new([]), new());
            Check(!PrestigeRetirement.HasEarnedKitava(replay) &&
                PrestigeRetirement.HasEarnedKitava(replay with { QuestFlags = [Quests.EndGameAvailable] }) &&
                replay.ModuleData!.ContainsKey("skip-campaign:applied"), "a later genuine kill qualifies while the one-time skip stays consumed");
            Check(PrestigeRetirement.Check(player, settings, 0, PrestigeReward.Gold) is null, "preview allowed");
            stash.AddGold(uint.MaxValue);
            Check(PrestigeRetirement.Check(player, settings, 0, PrestigeReward.Gold) is not null, "gold overflow blocked");
            stash.AddGold(742L - uint.MaxValue);
            player.Closed = true;
            Saves.FailWrite = key => key == stashKey;
            try
            {
                PrestigeRetirement.Apply(player, settings, 0, PrestigeReward.Gold);
                throw new Exception("Expected a simulated stash write failure.");
            }
            catch (IOException) { }
            finally { Saves.FailWrite = null; }
            Check(accounts.GetCharacter(record.Id)?.Level == 81 && PrestigeRetirement.History(record.Name).Rank == 0 &&
                Game.PersonalStashOf(player).Gold == 742 && CharacterSaves.Load(record.Name)?.Passives?.Contains(11) == true,
                "failed gold write rolled back the character, rank and currency");

            // A second character may keep the account's stash pinned across the retiring character's logout.
            Saves.PinSession("PrestigeTestAlt", player.Character.Account, record.League);
            Check(PrestigeRetirement.Apply(player, settings, 0, PrestigeReward.Gold) is null, "retirement succeeded");
            using (var observer = new SaveDatabase(database))
                Check(SaveRows.LoadStash(observer, stashKey)?.Gold == 760 + settings.BaseGold, "gold committed despite another stash pin");
            Saves.UnpinAndFlushSession("PrestigeTestAlt", player.Character.Account, record.League);
            var fresh = CharacterSaves.Load(record.Name)!;
            var updated = accounts.GetCharacter(record.Id)!;
            Check(updated.Level == 1 && updated.LastTown is null && updated.AreaId == AccountService.StartingArea &&
                fresh.SelectedHideout is null && updated.Class == record.Class && updated.League == record.League, "normal beach admission");
            Check(fresh.Waypoints?.Contains("1_1_town") == true && fresh.PortalCosmetic == 2 &&
                fresh.ModuleData?.GetValueOrDefault("other.example") == "keep", "carried waypoints, cosmetics and mod data");
            Check(fresh.Experience == 0 && fresh.Passives is null && fresh.QuestFlags is null && fresh.Visited is null &&
                fresh.Tutorial is { Talked: false } && fresh.StartWeapon is not null, "fresh campaign and class tutorial");
            Check(fresh.Inventories[PlayerInventories.MapDevice].Single().Item.StackSize == 17 &&
                fresh.Inventories.Values.SelectMany(items => items).Select(item => item.Id).Distinct().Count() ==
                fresh.Inventories.Values.Sum(items => items.Count), "other inventory and item identities survived");
            Check(PrestigeRetirement.InventoryRefusal(player) is null, "unmodified starter items can be surrendered");
            Check(PrestigeRetirement.History(record.Name).Rank == 1 &&
                PrestigeRetirement.Apply(player, settings, 0, PrestigeReward.Gold) is not null &&
                Game.PersonalStashOf(player).Gold == 760 + settings.BaseGold, "the same confirmation cannot pay twice");
            BonusTests.Run(scratch, player, settings);
        }
        finally
        {
            Saves.FailWrite = null;
            Saves.Db.Dispose();
            foreach (string file in Directory.GetFiles(scratch)) File.Delete(file);
            Directory.Delete(scratch);
        }
    }

    static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Prestige retirement test failed: " + reason);
    }
}
