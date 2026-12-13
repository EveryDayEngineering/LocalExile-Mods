using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: scarab drops. The Strand opens as map tier 0 (StrandArea), and core only rolls scarabs when map tier > 0
// (ItemDrops.Roll), so regular kills never dropped one (Dec 8 audit: 0 in ~5,900 drops). Setting a tier would also add core's
// hidden monster life/damage per tier, so the Strand rolls scarabs itself on core's formula, with a level ramp (design, Dec 8:
// every level, rising toward 68 and past it). Scarabs feed the Forge (Melt = 10 Fuel each).
public sealed partial class EndlessStrandMod
{
    // ---- Scarab tuning ----
    static readonly bool ScarabsEnabled = false;      // off (design, Dec 8): dead drops turn into Fuel instead (EndlessStrand.DeadDrops.cs)
    const double ScarabBasePct = 0.2;        // core drop_scarab_chance_pct, per normal kill
    const double ScarabRampLow = 0.25;       // x at level 1, rising linearly to x1 at level 68
    const double ScarabRampPerLevel = 0.0625; // + per level past 68 (x2 at 84)
    const double ScarabMagic = 3.5, ScarabRare = 3.0, ScarabUnique = 5.9; // core's no-rarity share per monster rarity

    static double ScarabRamp(int level) => level < 68
        ? ScarabRampLow + (1 - ScarabRampLow) * Math.Max(0, level - 1) / 67.0
        : 1 + ScarabRampPerLevel * (level - 68);

    void HookScarabs(string id)
    {
        if (!ScarabsEnabled) return;
        GameEvents.Drops.Add(id, drops =>
        {
            if (!IsStrand(drops.Player)) return;
            var m = drops.Monster;
            double rar = m.Rarity switch { MonsterRarity.Magic => ScarabMagic, MonsterRarity.Rare => ScarabRare, MonsterRarity.Unique => ScarabUnique, _ => 1.0 };
            double expected = ScarabBasePct / 100.0 * rar * ScarabRamp(m.Level) * Math.Max(0, drops.Quantity);
            int count = (int)Math.Floor(expected) + (Random.Shared.NextDouble() < expected - Math.Floor(expected) ? 1 : 0);
            for (int i = 0; i < count; i++)
            {
                if (Game.DropsFor(drops.Player).Scarab(Random.Shared, m.Level) is not { } d) continue;
                drops.Made.Add(d.Item with { ItemLevel = (byte)Math.Clamp(m.Level, 1, 100) });
                _mod.Log($"endlessstrand {Name(drops.Player)}: scarab {d.Type.Name} from {m.Name}@{m.Level} ({m.Rarity}, chance {expected * 100:0.###}%)");
            }
        });
    }
}
