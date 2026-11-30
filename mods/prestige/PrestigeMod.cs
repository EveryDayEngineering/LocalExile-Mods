using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Modding;

public sealed class PrestigeMod : IMod
{
    // A connection, not just a character id, owns its confirmation. Leaving the area cancels it.
    sealed class Selection
    {
        public int Rank;
        public PrestigeReward Reward;
        public bool Confirmed;
    }

    readonly ConditionalWeakTable<Player, Selection> selections = new();
    PrestigeSettings settings = new();
    Action<string> log = _ => { };

    public void Load(IModContext mod)
    {
        settings = mod.Settings<PrestigeSettings>();
        PrestigeRules.ValidateSettings(settings);
        log = mod.Log;
        var owner = mod.Manifest.Id;
        PrestigePanel.Register(owner, settings.RankShimmer);
        PrestigeChronicler.Register(owner, Interact);
        GameEvents.Command(owner, "prestige", "/prestige [history [page] | choose life/mana/speed/gold | confirm | cancel]", Command);
        GameEvents.CharacterAtRest.Add(owner, AtRest);
        PrestigeBonuses.Register(owner);
    }

    Task Command(Player player, string[] args)
    {
        var action = args.FirstOrDefault()?.ToLowerInvariant();
        if (action == "history") return History(player, args);
        if (args.Length == 0 || action is "status" or "preview") return Preview(player);
        if (action == "choose" && args.Length == 2 && ParseReward(args[1]) is { } reward)
            return Choose(player, reward);
        if (action == "confirm" && args.Length == 1)
            return settings.AllowChatConfirmation ? Confirm(player, npc: false)
                : Reply(player, "Speak to Navali in Karui Shores to confirm your chosen reward.");
        if (action == "cancel")
        {
            if (selections.TryGetValue(player, out var selected) && selected.Confirmed)
                return Reply(player, "Your confirmed retirement is being saved.");
            selections.Remove(player);
            return Reply(player, "Prestige choice cancelled.");
        }
        return Reply(player, "Use /prestige, /prestige history, /prestige choose life|mana|speed|gold, /prestige confirm, or /prestige cancel.");
    }

    Task Interact(Player player) => selections.TryGetValue(player, out _)
        ? Confirm(player, npc: true) : Preview(player);

    async Task Preview(Player player)
    {
        string? name = player.Character.Name;
        if (name is null) return;
        var history = PrestigeRetirement.History(name);
        int rank = history.Rank + 1;
        var save = CharacterSaves.Load(name);
        bool kitava = save is not null && PrestigeRetirement.HasEarnedKitava(save);
        int level = player.Pools.Level;
        await Reply(player, $"Navali, the Chronicler — prestige rank {history.Rank}. Next: rank {rank} at level {PrestigeRules.RequiredLevel(settings, rank)}. You are level {level}."
            + (settings.RequireKitava ? $" Act 10 Kitava this life: {(kitava ? "complete" : "required")}." : ""));
        var offers = Enum.GetValues<PrestigeReward>().Where(reward => PrestigeRules.RewardError(settings, history, reward) is null);
        await Reply(player, "Choose one: " + string.Join(", ", offers.Select(reward => Describe(reward, PrestigeRules.RewardValue(settings, rank, reward)))) + ".");
        await Reply(player, "Restart at level 1 on the Twilight Strand with new campaign quests, rewards, penalties, passives and ascendancy. Keep your identity, cosmetics, stash, gold, Atlas, prestige history and discovered waypoints.");
        if (PrestigeRetirement.InventoryRefusal(player) is { } why) await Reply(player, why);
        await Reply(player, "Use /prestige choose life|mana|speed|gold in town. View past lives with /prestige history.");
    }

    async Task Choose(Player player, PrestigeReward reward)
    {
        if (!Game.InTown(player)) { await Reply(player, "Choose your prestige reward in town."); return; }
        if (player.Character.Name is not { } name) return;
        int rank = PrestigeRetirement.History(name).Rank;
        if (PrestigeRetirement.Check(player, settings, rank, reward) is { } why) { await Reply(player, why); return; }
        var selection = selections.GetOrCreateValue(player);
        if (selection.Confirmed) return;
        selection.Rank = rank;
        selection.Reward = reward;
        await Reply(player, $"Rank {rank + 1}: {Describe(reward, PrestigeRules.RewardValue(settings, rank + 1, reward))}. Confirming ends this session and resets your level, XP, campaign and build. Select the same character to begin again. Your stash, waypoints and Book of Lives carry forward.");
        await Reply(player, settings.AllowChatConfirmation
            ? "Speak to Navali in Karui Shores or type /prestige confirm to retire. /prestige cancel keeps this life."
            : "Speak to Navali in Karui Shores to retire. /prestige cancel keeps this life.");
    }

    async Task Confirm(Player player, bool npc)
    {
        if (!Game.InTown(player) || (npc && !PrestigeChronicler.IsNearby(player)))
        { await Reply(player, "Return to town and stand beside Navali to confirm with her."); return; }
        if (!selections.TryGetValue(player, out var selection))
        { await Reply(player, "Choose a reward with /prestige choose before confirming."); return; }
        if (selection.Confirmed) return;
        string? why = PrestigeRetirement.Check(player, settings, selection.Rank, selection.Reward);
        if (why is not null) { selections.Remove(player); await Reply(player, why); return; }
        selection.Confirmed = true;
        // EndAsync waits for this command's connection loop. The final save invokes AtRest.
        _ = End(player);
    }

    async Task End(Player player)
    {
        try { await Program.EndAsync(player, "prestige retirement", "Navali is recording this life. Select your character again."); }
        catch (Exception error) { selections.Remove(player); log($"Could not finish retiring {player.Character.Name}: {error.Message}"); }
    }

    Task AtRest(Player player)
    {
        if (!selections.TryGetValue(player, out var selection) || !selection.Confirmed) return Task.CompletedTask;
        selections.Remove(player);
        string? why = PrestigeRetirement.Apply(player, settings, selection.Rank, selection.Reward);
        log(why is null ? $"{player.Character.Name} earned prestige rank {selection.Rank + 1} ({selection.Reward})."
            : $"{player.Character.Name} kept the previous life: {why}");
        return Task.CompletedTask;
    }

    async Task History(Player player, string[] args)
    {
        if (player.Character.Name is not { } name) return;
        int page = 1;
        if (args.Length > 2 || (args.Length == 2 && !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out page)))
        { await Reply(player, "Use /prestige history [page]."); return; }
        var history = PrestigeRetirement.History(name);
        if (history.Rank == 0) { await Reply(player, "Book of Lives: your first life is still in progress."); return; }
        int pages = 1 + (history.Rank - 1) / 5;
        if (page < 1 || page > pages) { await Reply(player, $"Choose a page from 1 to {pages}."); return; }
        await Reply(player, $"Book of Lives — {name}, rank {history.Rank}. Page {page}/{pages}.");
        foreach (var life in history.Lives.Reverse().Skip((page - 1) * 5).Take(5))
            await Reply(player, $"Rank {life.Rank}: level {life.ActualLevel} {life.Ascendancy} (required {life.RequiredLevel}), {Describe(life.Reward, life.Value)}."
                + (life.HeirloomMilestone ? " Heirloom milestone recorded." : "")
                + (life.LevelHundredMilestone ? " First level-100 prestige recorded." : ""));
    }

    static Task Reply(Player player, string line) => player.Commands!.Reply(line);
    static PrestigeReward? ParseReward(string word) => word.ToLowerInvariant() switch
    {
        "life" => PrestigeReward.Life, "mana" => PrestigeReward.Mana,
        "speed" => PrestigeReward.MovementSpeed, "gold" => PrestigeReward.Gold, _ => null
    };
    static string Describe(PrestigeReward reward, int value) => reward switch
    {
        PrestigeReward.Life => $"+{value} maximum life", PrestigeReward.Mana => $"+{value} maximum mana",
        PrestigeReward.MovementSpeed => $"+{value}% movement speed", _ => $"{value:N0} league gold"
    };
}
