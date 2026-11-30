using System.Runtime.CompilerServices;

internal static class PrestigeBonuses
{
    sealed record Bonuses(int Life, int Mana, int Speed);

    internal static void Register(string owner)
    {
        var bySession = new ConditionalWeakTable<Player, Bonuses>();
        GameEvents.PlayerStatSources.Add(owner, (player, sources) =>
        {
            if (player.Character.Name is null) return sources;
            var bonuses = bySession.GetValue(player, Read);
            if (bonuses.Life == 0 && bonuses.Mana == 0 && bonuses.Speed == 0) return sources;
            var result = new Dictionary<uint, int>(sources);
            Add(Stat.BaseMaximumLife, bonuses.Life);
            Add(Stat.BaseMaximumMana, bonuses.Mana);
            Add(Stat.BaseMovementVelocityPlusPct, bonuses.Speed);
            return result;

            void Add(uint stat, int amount)
            {
                if (amount != 0) result[stat] = ActorScale.Saturate((long)result.GetValueOrDefault(stat) + amount);
            }
        });
    }

    // A retirement always ends this session before a new reward can affect the player.
    static Bonuses Read(Player player)
    {
        var history = PrestigeRetirement.History(player.Character.Name!);
        return new(history.Total(PrestigeReward.Life), history.Total(PrestigeReward.Mana), history.Total(PrestigeReward.MovementSpeed));
    }
}
