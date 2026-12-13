using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public sealed class MinionsRebuffedMod : IMod
{
    sealed record Choices(bool Enabled = true, SpectreChoices? Spectres = null, MinionChoices? Minions = null, SupportChoices? Supports = null,
        KillChoices? Kills = null);
    sealed record KillChoices(bool MinionKillsAreYours = true);
    sealed record SpectreChoices(bool OldLevel = true, int ExtraLevels = 0, int MaxLevel = 100, int MoreDamage = 0, int MoreLife = 0,
        bool AnyCorpse = true, bool Uniques = true, bool Bosses = true, bool CommandIgnoresSpellEcho = true);
    sealed record MinionChoices(bool OldScaling = true, int MoreDamage = 25, int MoreLife = 25);
    sealed record SupportChoices(bool OldMinionDamage = true, bool NoLifePenalty = true);

    Choices _c = new();
    CancellationToken _stopping;
    SpectreChoices S => _c.Spectres ?? new();
    MinionChoices M => _c.Minions ?? new();
    SupportChoices G => _c.Supports ?? new();
    KillChoices K => _c.Kills ?? new();

    // The minion skills 3.19 left out: Raise Spectre wholly, and these for damage only (their damage comes from items).
    static readonly string[] ItemDamagePrefixes =
        ["AnimateGuardian", "AnimateWeapon", "VaalAnimateWeapon", "TriggeredAnimateWeapon", "BlinkArrow", "MirrorArrow"];

    static bool IsRaiseSpectre(string? effect) =>
        effect is "RaiseSpectre" or "RaiseSpectreAltX" or "RaiseSpectreAltY";

    static bool IsItemDamageMinion(string effect) =>
        ItemDamagePrefixes.Any(prefix => effect.StartsWith(prefix, StringComparison.Ordinal));

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _c = mod.Settings<Choices>();
        _stopping = mod.Lifetime.Stopping;
        if (!_c.Enabled) { mod.Log("off"); return; }
        Subscribe(id);
        // The client cannot target some unique monsters and bosses with Raise Spectre.
        GameEvents.Command(id, "spectre", "/spectre [name] (target the nearest eligible corpse within 80 units matching part of a name)", RaiseCommand);
        mod.Log($"spectre level {(S.OldLevel ? "as before 3.19" : "as now")}{(S.ExtraLevels != 0 ? $" {S.ExtraLevels:+#;-#} levels" : "")}; "
            + $"minions {(M.OldScaling ? $"+{M.MoreDamage}% more damage, +{M.MoreLife}% more life" : "as now")}; "
            + $"Minion Damage Support {(G.OldMinionDamage ? "as before 3.15" : "as now")}; any corpse as a spectre: {(S.AnyCorpse ? "yes" : "no")}; minion kills count as yours: {(K.MinionKillsAreYours ? "yes" : "no")}");
    }

    void Subscribe(string id)
    {
        GameEvents.GemLevelStats.Add(id, GemStats);
        GameEvents.CorpseRaisable.Add(id, Raisable);
        GameEvents.SpellRepeatCount.Add(id, CommandRepeats);
        GameEvents.OwnedKillCountsAsYours.Add(id, (_, _) => !_stopping.IsCancellationRequested && K.MinionKillsAreYours);
    }

    // ---- /spectre ----

    async Task RaiseCommand(Player player, string[] args)
    {
        if (_stopping.IsCancellationRequested || player.Closed || player.LeavingArea) return;
        var reply = player.Commands!.Reply;
        if (player.PlayerLife == 0) { await reply("You cannot raise a spectre while dead."); return; }
        if (!S.AnyCorpse) { await reply("Minions Rebuffed: \"Any monster can be a spectre\" is off."); return; }
        if (Game.InTown(player)) { await reply("You cannot raise a spectre in town."); return; }
        var skills = Game.SkillsFor(player);
        var gem = Game.GemSkillEffects(player).FirstOrDefault(g => IsRaiseSpectre(skills.EffectId(g.Effect))
            && Game.GemSkillInstanceDisabled(player, g.Effect, g.Id) is null
            && !Game.IsTotemSkill(player, g.Id) && Game.PlacedKind(Game.SupportedSkill(player, g.Id)) == (false, false));
        if (gem.Name is null) { await reply("You need a usable, self-cast Raise Spectre gem."); return; }
        string want = string.Join(' ', args).Trim();
        double now = Game.AreaTime(player);
        var here = player.Walk.Position(now);
        var corpse = player.Area.Monsters
            .Where(e => e.Value is { Hostile: true, Dead: true, CorpseConsumed: false, Variety: { } v } m
                && !m.Ailments.Shattered && v.Name.Contains(want, StringComparison.OrdinalIgnoreCase))
            .Select(e => (Id: e.Key, Monster: e.Value, Distance: Game.Dist(e.Value.Walk.Position(now), here)))
            .Where(c => c.Distance <= 80)
            .OrderBy(c => c.Distance)
            .FirstOrDefault(c => Raisable(player, c.Monster, "Spectre") == true
                && GameEvents.RunCorpseRaisable(player, c.Monster, "Spectre") == true);
        if (corpse.Monster is null)
        {
            await reply(want.Length == 0 ? "No eligible corpse near you." : $"No eligible corpse matching \"{want}\" near you.");
            return;
        }
        // Chat commands already run in the area's input frame. Dispatch before yielding to avoid
        // holding a target and gem slot across frames. The game rechecks the corpse at cast release.
        var bytes = new LoginWriter().U16(InstanceTransfer.UseSkillOnObjectId).U32(corpse.Id).U16(gem.Id).U16(0xffff).U16(0x0408).ToArray();
        if (_stopping.IsCancellationRequested || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var previous = _commandCast.Value;
        try
        {
            if (S.CommandIgnoresSpellEcho) _commandCast.Value = (new(player), gem.Id);
            await Game.OnClientMessages([(InstanceTransfer.UseSkillOnObjectId, bytes)], [], player);
        }
        finally { _commandCast.Value = previous; }
        if (!_stopping.IsCancellationRequested && !player.Closed && !player.LeavingArea && player.PlayerLife > 0)
            await reply($"Requested Raise Spectre on {corpse.Monster.Variety!.Name}.");
    }

    // The game's asynchronous cast inherits this context. A manual cast on the same slot does not.
    readonly AsyncLocal<(WeakReference<Player> Owner, ushort Skill)?> _commandCast = new();

    int? CommandRepeats(Player player, ushort skill, string effect, int repeats) =>
        repeats > 0 && !_stopping.IsCancellationRequested && IsRaiseSpectre(effect)
            && _commandCast.Value is { } cast && cast.Skill == skill
            && cast.Owner.TryGetTarget(out var owner) && ReferenceEquals(player, owner) ? 0 : null;

    // ---- gem stats ----

    void GemStats(string effect, int level, Dictionary<uint, int> stats)
    {
        if (_stopping.IsCancellationRequested) return;
        if (IsRaiseSpectre(effect))
        {
            if (stats.TryGetValue(Stat.RaisedSpectreLevel, out int spectre))
            {
                int target = S.OldLevel ? OldSpectreLevel(level) : spectre;
                stats[Stat.RaisedSpectreLevel] = Math.Clamp(target + S.ExtraLevels, 1, Math.Clamp(S.MaxLevel, 1, 100));
            }
            More(stats, Stat.ActiveSkillMinionDamagePlusPctFinal, S.MoreDamage);
            More(stats, Stat.ActiveSkillMinionLifePlusPctFinal, S.MoreLife);
            return;
        }
        if (effect is "SupportMinionDamage" or "SupportAwakenedMinionDamage")
        {
            if (effect == "SupportMinionDamage" && G.OldMinionDamage && stats.ContainsKey(Stat.SupportMinionDamagePlusPctFinal))
                stats[Stat.SupportMinionDamagePlusPctFinal] = 25 + (int)Math.Round((Math.Max(1, level) - 1) * 24 / 19.0);
            if (G.NoLifePenalty) stats.Remove(Stat.SupportMinionDamageMinionLifePlusPctFinal);
            return;
        }
        if (!M.OldScaling || !CreatesMinions(effect)) return;
        if (!IsItemDamageMinion(effect)) More(stats, Stat.ActiveSkillMinionDamagePlusPctFinal, M.MoreDamage);
        More(stats, Stat.ActiveSkillMinionLifePlusPctFinal, M.MoreLife);
    }

    // Before 3.19: level 28 at gem level 1 (unchanged), 76 at 20, 83 at 25 (about 1.4 a level past 20).
    static int OldSpectreLevel(int gem) => gem <= 20
        ? 28 + (int)Math.Round((Math.Max(1, gem) - 1) * 48 / 19.0)
        : Math.Min(100, 76 + (int)Math.Round((gem - 20) * 1.4));

    // Another "more" on a stat that may have one already: they multiply.
    static void More(Dictionary<uint, int> stats, uint stat, int percent)
    {
        if (percent == 0) return;
        double now = 1 + stats.GetValueOrDefault(stat) / 100.0;
        stats[stat] = (int)Math.Round((now * (1 + percent / 100.0) - 1) * 100);
    }

    static bool CreatesMinions(string effect)
    {
        int row = Program.Skills.EffectRow(effect);
        return row >= 0 && !Program.Skills.IsSupportEffect(row) && Program.Skills.HasType(row, "CreatesMinion");
    }

    // ---- any corpse ----

    bool? Raisable(Player player, SpawnedMonster corpse, string family)
    {
        if (_stopping.IsCancellationRequested || !S.AnyCorpse || family != "Spectre"
            || corpse.Variety is not { Supported: true } variety) return null;
        if (corpse.Rarity == MonsterRarity.Unique)
        {
            if (!S.Uniques) return null;
            if (!S.Bosses && (IsBoss(variety.Id) || AtlasKeystoneMechanics.IsMapBoss(player, corpse))) return null;
        }
        return true;
    }

    // Encounter paths supplement the game's map-specific check outside the boss's original map.
    static bool IsBoss(string id) =>
        id.Contains("/AtlasBosses/", StringComparison.Ordinal) || id.Contains("/AtlasExiles/", StringComparison.Ordinal)
        || id.Contains("/MavenBoss/", StringComparison.Ordinal) || id.Contains("/AtlasMemory/", StringComparison.Ordinal)
        || id.Contains("/Maven/", StringComparison.Ordinal) || id.Contains("/UberMaven", StringComparison.Ordinal)
        || id.Contains("/AtlasInvaders/", StringComparison.Ordinal) || id.Contains("/Cleansing/", StringComparison.Ordinal)
        || id.Contains("/Searing/", StringComparison.Ordinal) || id.Contains("/Labyrinth/", StringComparison.Ordinal) && id.Contains("Boss", StringComparison.Ordinal)
        || id.Contains("/MapBoss", StringComparison.Ordinal) || id.Contains("/Bosses/", StringComparison.Ordinal);
}
