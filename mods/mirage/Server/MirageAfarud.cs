using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The Afarud of a Mirage (poewiki Mirage: "Mirage areas also contain several Afarud monster packs that can drop Afarud
/// uniques or Restored Maraketh uniques"), and 3.30.0's "Restored Maraketh Unique items have a chance to drop from
/// Astral monsters or Ridan within a Mirage". The chances are estimates: the wiki publishes none.
/// </summary>
static class MirageAfarud
{
    public const int MaxPacks = 12;

    /// <summary>MonsterPacks 3141 and 3142: Afarud Shieldbearers and Bladedancers.</summary>
    public static readonly string[] Packs = ["FaridunOverworldHumanShieldPack", "FaridunOverworldHumanDaggerPack"];

    const int Shieldbearer = 10548, Bladedancer = 10543, AstralWarden = 10507, Ridan = 10489;

    /// <summary>The tainted uniques the Afarud carry.</summary>
    static readonly string[] Afarud = ["Fleshrender", "Khatal's Weeping", "Saresh's Darkness", "The Bane of Hope", "The Desecrated Chalice"];

    /// <summary>Their restored originals, from the Mirage's Astral monsters and Ridan.</summary>
    static readonly string[] Restored = ["Skysunder", "Khatal's Geyser", "Solerai's Radiance", "The Flame of Hope", "The Sacred Chalice"];

    const double RidanRestored = 0.5;

    static string? shieldId, bladeId, wardenId, ridanId;

    // Looked up again until found: the monster catalog may not be ready at the first kill.
    static void Know()
    {
        shieldId ??= Monsters.Find(Shieldbearer)?.Id;
        bladeId ??= Monsters.Find(Bladedancer)?.Id;
        wardenId ??= Monsters.Find(AstralWarden)?.Id;
        ridanId ??= Monsters.Find(Ridan)?.Id;
    }

    /// <summary>A kill's chance by its rarity (normal, magic, rare, unique).</summary>
    static double Chance(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => 0.006,
        MonsterRarity.Rare => 0.03,
        MonsterRarity.Unique => 0.25,
        _ => 0.002,
    };

    /// <summary>
    /// An Afarud's kill (anywhere: the mod brings them, around a captive djinn and in a Mirage) may drop an Afarud unique;
    /// in a Mirage, an Astral monster's (an anomaly's, an Astral Warden's) or Ridan's a Restored Maraketh unique.
    /// </summary>
    /// <param name="astral">The monster came from one of the Mirage's anomalies.</param>
    public static void Drops(DropRoll roll, bool mirage, bool astral)
    {
        Know();
        string variety = roll.Monster.VarietyId;
        var rng = Random.Shared;
        if (variety == shieldId || variety == bladeId)
        {
            if (rng.NextDouble() < Chance(roll.Monster.Rarity)) Add(roll, Afarud, rng);
            return;
        }
        if (!mirage) return;
        double chance = variety == ridanId ? RidanRestored
            : astral || variety == wardenId ? Chance(roll.Monster.Rarity)
            : 0;
        if (chance > 0 && rng.NextDouble() < chance) Add(roll, Restored, rng);
    }

    static void Add(DropRoll roll, string[] uniques, Random rng)
    {
        string name = uniques[rng.Next(uniques.Length)];
        roll.Items.Add(name);
        MirageMod.Log($"Mirage: {roll.Monster.Name} drops {name}");
    }
}
