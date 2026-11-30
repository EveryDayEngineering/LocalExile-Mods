using System;
using System.IO;
using System.Linq;

public static class RulesTests
{
    public static void Run()
    {
        var settings = new PrestigeSettings();
        var history = PrestigeRules.Read(null);
        Check(PrestigeRules.Eligibility(settings, history, 79, true) is not null, "rank one needs level 80");
        Check(PrestigeRules.Eligibility(settings, history, 80, false) is not null, "Kitava is required each life");
        Check(PrestigeRules.Eligibility(settings with { RequireKitava = false }, history, 80, false) is null,
            "Kitava can be optional");

        history = PrestigeRules.Retire(settings, history, 100, true, "Occultist", PrestigeReward.Gold);
        Check(history.Lives[0] is { Rank: 1, ActualLevel: 100, RequiredLevel: 80, LevelHundredMilestone: false }
            && history.Lives[0].Value == settings.BaseGold, "retiring at 100 earns rank one and its gold");
        Check(PrestigeRules.RequiredLevel(settings, history.Rank + 1) == 82, "each retirement earns exactly one rank");
        var overrides = settings with { RankLevelOverrides = new() { ["2"] = 97, ["5"] = 100 } };
        PrestigeRules.ValidateSettings(overrides);
        Check(PrestigeRules.RequiredLevel(overrides, 2) == 97 && PrestigeRules.RequiredLevel(overrides, 3) == 99 &&
            PrestigeRules.RequiredLevel(overrides, 4) == 100, "later ranks advance from an override");
        var loweredCap = overrides with { LevelCap = 90 };
        PrestigeRules.ValidateSettings(loweredCap);
        Check(PrestigeRules.RequiredLevel(loweredCap, 2) == 90 && PrestigeRules.RequiredLevel(loweredCap, 5) == 90,
            "overrides exceeding the configured ceiling flatten at that ceiling");
        Check(PrestigeRules.RequiredLevel(settings, int.MaxValue) == 100, "high prestige ranks stay at level 100");
        RejectSettings(settings with { RankLevelOverrides = new() { ["02"] = 97 } });
        RejectSettings(settings with { RankLevelOverrides = new() { ["two"] = 97 } });
        RejectSettings(settings with { RankLevelOverrides = new() { ["3"] = 82 } });
        RejectSettings(overrides with { RankLevelOverrides = new() { ["2"] = 100, ["5"] = 99 } });
        RejectSettings(settings with { LevelsPerRank = 0 });

        while (history.Rank < 13)
            history = PrestigeRules.Retire(settings, history, 100, true, "Necromancer", PrestigeReward.Gold);
        Check(history.Lives.Where(life => life.HeirloomMilestone).Single().Rank == 5, "rank five unlock recorded once");
        Check(history.Lives.Where(life => life.LevelHundredMilestone).Single().Rank == 11, "first requirement 100 recorded once");
        var reloaded = PrestigeRules.Read(PrestigeRules.Write(history));
        Check(reloaded.Lives.SequenceEqual(history.Lives), "life snapshots survive a restart");
        var both = new PrestigeHistory { Lives = history.Lives.Take(4).ToArray() };
        both = PrestigeRules.Retire(overrides, both, 100, true, "Necromancer", PrestigeReward.Life);
        Check(both.Lives[4] is { HeirloomMilestone: true, LevelHundredMilestone: true }, "both reservations can coincide");
        var earlierMilestone = settings with { HeirloomRank = 2, LevelCap = 75 };
        var veteran = new PrestigeHistory { Lives = history.Lives.Take(3).ToArray() };
        veteran = PrestigeRules.Retire(earlierMilestone, veteran, 75, true, "Slayer", PrestigeReward.Gold);
        Check(veteran.Lives[^1] is { RequiredLevel: 75, HeirloomMilestone: true, LevelHundredMilestone: false } &&
            veteran.Lives[2].RequiredLevel == 84, "new gates apply to veterans and preserve retired lives");
        veteran = PrestigeRules.Retire(earlierMilestone with { HeirloomRank = 5 }, veteran, 75, true, "Slayer", PrestigeReward.Gold);
        Check(!veteran.Lives[^1].HeirloomMilestone, "config changes cannot grant the heirloom milestone twice");

        var capped = settings with { MaxBonusPicks = 2, MaxLifePicks = 1 };
        history = PrestigeRules.Retire(capped, history, 100, true, "Slayer", PrestigeReward.Life);
        Check(PrestigeRules.RewardError(capped, history, PrestigeReward.Life) is not null, "per-stat cap");
        history = PrestigeRules.Retire(capped, history, 100, true, "Slayer", PrestigeReward.MovementSpeed);
        Check(PrestigeRules.RewardError(capped, history, PrestigeReward.Mana) is not null, "total permanent choice cap");
        var manaSettings = settings with { MaxManaPicks = 1 };
        var manaLife = PrestigeRules.Retire(manaSettings, new PrestigeHistory(), 80, true, "Witch", PrestigeReward.Mana);
        Check(PrestigeRules.Read(PrestigeRules.Write(manaLife)).Total(PrestigeReward.Mana) == 5 &&
            PrestigeRules.RewardError(manaSettings, manaLife, PrestigeReward.Mana) is not null,
            "a permanent maximum mana choice grants the flat amount and obeys its own cap");
        Check(PrestigeRules.RewardError(capped, history, PrestigeReward.Gold) is null, "gold available after all permanent picks");
        var changed = capped with { LifePerPick = 60, BaseLevel = 65 };
        Check(history.Total(PrestigeReward.Life) == capped.LifePerPick && history.Lives[0].RequiredLevel == 80 &&
            PrestigeRules.RewardValue(changed, 1, PrestigeReward.Life) == 60, "balance changes preserve earned amounts and requirements");
        Check(PrestigeRules.RewardValue(settings, 3, PrestigeReward.Gold) == settings.BaseGold + 2 * settings.GoldPerRank,
            "gold scales by earned rank");
        Check(PrestigeRules.RewardValue(settings, int.MaxValue, PrestigeReward.Gold) == int.MaxValue, "very late gold remains representable");
        RejectUnreadable("{}");
        RejectUnreadable("[{}]");
        RejectUnreadable(PrestigeRules.Write(history).Replace("\"rank\":1,", "\"rank\":7,"));
    }

    static void RejectSettings(PrestigeSettings settings)
    {
        try { PrestigeRules.ValidateSettings(settings); }
        catch (FormatException) { return; }
        throw new Exception("Invalid rank settings should fail validation");
    }

    static void RejectUnreadable(string text)
    {
        try { PrestigeRules.Read(text); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid history should fail closed");
    }

    static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
    }
}
