using System;
using System.Collections.Generic;

namespace Necropolis;

/// <summary>
/// Shared granular tag and sub-tag filter definitions and matching logic for
/// <c>Coffin Auto-Delete Filter</c> and <c>Delete Coffins by Tags / Sub-tags</c>.
/// Compiled into both <c>necropolis.dll</c> and <c>necropolis.Client.dll</c>.
/// </summary>
public static class NecropolisCoffinFilter
{
    public sealed record SubTagOption(string RuleKey, string Label);

    public sealed record TagGroup(string GroupName, IReadOnlyList<SubTagOption> Options, string? WholeTagKey = null);

    public static readonly IReadOnlyList<TagGroup> Groups = BuildGroups();

    static IReadOnlyList<TagGroup> BuildGroups()
    {
        var list = new List<TagGroup>();

        string[] fullSubTags =
        [
            "Fire", "Cold", "Lightning", "Chaos", "Physical",
            "Life", "Mana", "Defences", "Speed", "Critical",
            "Caster", "Attack", "Gem", "Attribute", "Resistance", "Elemental"
        ];

        foreach (string tag in fullSubTags)
        {
            list.Add(new TagGroup(
                GroupName: tag,
                WholeTagKey: $"tag:{tag}",
                Options:
                [
                    new SubTagOption($"sub:{tag}:Weight", $"{tag} Weight (More)"),
                    new SubTagOption($"sub:{tag}:Tier", $"{tag} Tier Rating"),
                    new SubTagOption($"sub:{tag}:Scarcer", $"{tag} Scarcer"),
                ]));
        }

        // Minion has Weight and Scarcer in PoE 3.24 (no RarerMinionModWeighting)
        list.Add(new TagGroup(
            GroupName: "Minion",
            WholeTagKey: "tag:Minion",
            Options:
            [
                new SubTagOption("sub:Minion:Weight", "Minion Weight (More)"),
                new SubTagOption("sub:Minion:Scarcer", "Minion Scarcer"),
            ]));

        list.Add(new TagGroup(
            GroupName: "Prefix / Suffix & Global",
            Options:
            [
                new SubTagOption("sub:Global:Tier", "Global Modifier Tier Rating"),
                new SubTagOption("sub:Global:Prefix", "Prefix Weighting"),
                new SubTagOption("sub:Global:Suffix", "Suffix Weighting"),
                new SubTagOption("sub:Global:Explicit", "+/- Explicit Modifiers"),
                new SubTagOption("sub:Global:iLvl", "+1 Item Level"),
                new SubTagOption("sub:Global:Quality", "Quality Bonus"),
                new SubTagOption("sub:Global:Exclusive", "Exclusive / Haunted Mods"),
                new SubTagOption("sub:Global:Replace", "Replace With Random Mod"),
            ]));

        list.Add(new TagGroup(
            GroupName: "Rerolls",
            Options:
            [
                new SubTagOption("sub:Rerolls:Explicit", "Reroll Explicit Values (Keep Best)"),
                new SubTagOption("sub:Rerolls:Defences", "Reroll Base Defences"),
                new SubTagOption("sub:Rerolls:Implicits", "Reroll Implicits"),
                new SubTagOption("sub:Rerolls:HigherBase", "Roll Base Higher Level"),
            ]));

        list.Add(new TagGroup(
            GroupName: "Sockets & Links",
            Options:
            [
                new SubTagOption("sub:Sockets:Sockets", "Reroll Sockets"),
                new SubTagOption("sub:Sockets:Links", "Reroll Links"),
                new SubTagOption("sub:Sockets:MinLinks", "Minimum Linked Sockets"),
            ]));

        list.Add(new TagGroup(
            GroupName: "Special Outcomes",
            Options:
            [
                new SubTagOption("sub:Outcomes:Fracture", "Fracture"),
                new SubTagOption("sub:Outcomes:Split", "Split"),
                new SubTagOption("sub:Outcomes:Mirror", "Mirror"),
                new SubTagOption("sub:Outcomes:Copy", "Additional Copy"),
                new SubTagOption("sub:Outcomes:Corrupt", "Corrupt"),
                new SubTagOption("sub:Outcomes:Influence", "Shaper / Elder / Conqueror Influence"),
            ]));

        list.Add(new TagGroup(
            GroupName: "Unique",
            WholeTagKey: "tag:Unique",
            Options:
            [
                new SubTagOption("sub:Unique:Perandus", "Perandus"),
                new SubTagOption("sub:Unique:Veruso", "Veruso"),
                new SubTagOption("sub:Unique:Phrecia", "Phrecia"),
                new SubTagOption("sub:Unique:Nevalius", "Nevalius"),
                new SubTagOption("sub:Unique:Grattus", "Grattus"),
            ]));

        list.Add(new TagGroup(
            GroupName: "Special Bases & Requirements",
            Options:
            [
                new SubTagOption("sub:Bases:Rings", "Special Rings (Breach / Bone / Matching)"),
                new SubTagOption("sub:Bases:Armour", "Special Armour (Grasping / Ritual / Ward)"),
                new SubTagOption("sub:Bases:Weapons", "Special Weapons (Minion Wand / Heist)"),
                new SubTagOption("sub:Bases:Other", "Stygian Vise / Talisman / Sell Price"),
                new SubTagOption("sub:Bases:AttrReq", "Attribute Requirements (Str / Dex / Int)"),
            ]));

        list.Add(new TagGroup(
            GroupName: "Adjacency & Meta",
            Options:
            [
                new SubTagOption("sub:Adjacency:RowCol", "Row / Column Effect"),
                new SubTagOption("sub:Adjacency:CorpseEffect", "Adjacent Corpse Effect"),
                new SubTagOption("sub:Adjacency:NotConsumed", "Corpses Not Consumed"),
            ]));

        return list;
    }

    public static string NormalizeRule(string rule)
    {
        if (string.IsNullOrWhiteSpace(rule))
            return string.Empty;

        string trimmed = rule.Trim();
        if (trimmed.Equals("Rarer", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Tier", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("tag:Rarer", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("tag:Tier", StringComparison.OrdinalIgnoreCase))
        {
            return "Tier Rating";
        }
        if (trimmed.Equals("Cond", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("tag:Cond", StringComparison.OrdinalIgnoreCase))
        {
            return "Scarcer";
        }
        if (trimmed.StartsWith("sub:", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmed.EndsWith(":Rarer", StringComparison.OrdinalIgnoreCase))
                return trimmed[..^":Rarer".Length] + ":Tier";
            if (trimmed.EndsWith(":Cond", StringComparison.OrdinalIgnoreCase))
                return trimmed[..^":Cond".Length] + ":Scarcer";
        }
        return trimmed;
    }

    public static bool MatchesAnyRule(string modId, string modText, IReadOnlyCollection<string>? rules)
    {
        if (rules is null || rules.Count == 0)
            return false;

        foreach (string rule in rules)
        {
            if (MatchesRule(modId, modText, rule))
                return true;
        }
        return false;
    }

    public static bool MatchesRule(string modId, string modText, string rule)
    {
        if (string.IsNullOrWhiteSpace(rule))
            return false;

        ReadOnlySpan<char> ruleSpan = rule.AsSpan();
        if (ruleSpan.StartsWith("tag:", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> tag = ruleSpan["tag:".Length..];
            if (tag.Equals("Unique", StringComparison.OrdinalIgnoreCase))
            {
                return Has(modId, "Perandus") || Has(modId, "Veruso") || Has(modId, "Phrecia") ||
                       Has(modId, "Nevalius") || Has(modId, "Grattus") || Has(modText, "Unique");
            }
            return MatchesTagName(modId, modText, tag);
        }

        if (!ruleSpan.StartsWith("sub:", StringComparison.OrdinalIgnoreCase))
        {
            if (ruleSpan.Equals("Tier Rating", StringComparison.OrdinalIgnoreCase) ||
                ruleSpan.Equals("Rarer", StringComparison.OrdinalIgnoreCase) ||
                ruleSpan.Equals("Tier", StringComparison.OrdinalIgnoreCase))
            {
                return modId.Equals("ModCondensing", StringComparison.OrdinalIgnoreCase) ||
                       Has(modId, "Rarer") ||
                       Has(modText, "Tier Rating");
            }
            if (ruleSpan.Equals("Scarcer", StringComparison.OrdinalIgnoreCase) ||
                ruleSpan.Equals("Cond", StringComparison.OrdinalIgnoreCase))
            {
                return Has(modText, "Scarcer") ||
                       (Has(modId, "ModCondensing") && !modId.Equals("ModCondensing", StringComparison.OrdinalIgnoreCase));
            }
            return Has(modId, ruleSpan) || Has(modText, ruleSpan);
        }

        ReadOnlySpan<char> rest = ruleSpan["sub:".Length..];
        int colon = rest.IndexOf(':');
        if (colon <= 0 || colon >= rest.Length - 1)
            return false;

        ReadOnlySpan<char> category = rest[..colon];
        ReadOnlySpan<char> sub = rest[(colon + 1)..];

        if (category.Equals("Global", StringComparison.Ordinal))
        {
            if (sub.Equals("Tier", StringComparison.Ordinal))
                return modId.Equals("ModCondensing", StringComparison.OrdinalIgnoreCase) ||
                       (Has(modText, "to Modifier Tier Rating") && !Has(modText, "Fire ") && !Has(modText, "Cold "));
            if (sub.Equals("Prefix", StringComparison.Ordinal)) return Has(modId, "PrefixWeighting");
            if (sub.Equals("Suffix", StringComparison.Ordinal)) return Has(modId, "SuffixWeighting");
            if (sub.Equals("Explicit", StringComparison.Ordinal)) return Has(modId, "AdditionalExplicit") || Has(modId, "MinusExplicit");
            if (sub.Equals("iLvl", StringComparison.Ordinal)) return Has(modId, "ItemLevelPlus");
            if (sub.Equals("Quality", StringComparison.Ordinal)) return Has(modId, "Quality");
            if (sub.Equals("Exclusive", StringComparison.Ordinal)) return Has(modId, "ExclusiveMods");
            if (sub.Equals("Replace", StringComparison.Ordinal)) return Has(modId, "ReplaceWithRandomMod");
            return false;
        }
        if (category.Equals("Rerolls", StringComparison.Ordinal))
        {
            if (sub.Equals("Explicit", StringComparison.Ordinal)) return Has(modId, "RerollExplicitValues");
            if (sub.Equals("Defences", StringComparison.Ordinal)) return Has(modId, "RerollBaseDefences");
            if (sub.Equals("Implicits", StringComparison.Ordinal)) return Has(modId, "RerollImplicits");
            if (sub.Equals("HigherBase", StringComparison.Ordinal)) return Has(modId, "RollBaseTypeHigherLevel");
            return false;
        }
        if (category.Equals("Sockets", StringComparison.Ordinal))
        {
            if (sub.Equals("Sockets", StringComparison.Ordinal)) return Has(modId, "RerollSockets");
            if (sub.Equals("Links", StringComparison.Ordinal)) return Has(modId, "RerollLinks");
            if (sub.Equals("MinLinks", StringComparison.Ordinal)) return Has(modId, "MinSocketsUpTo");
            return false;
        }
        if (category.Equals("Outcomes", StringComparison.Ordinal))
        {
            if (sub.Equals("Fracture", StringComparison.Ordinal)) return Has(modId, "Fracture");
            if (sub.Equals("Split", StringComparison.Ordinal)) return Has(modId, "Split");
            if (sub.Equals("Mirror", StringComparison.Ordinal)) return Has(modId, "Mirror");
            if (sub.Equals("Copy", StringComparison.Ordinal)) return Has(modId, "AdditionalItemChance");
            if (sub.Equals("Corrupt", StringComparison.Ordinal)) return Has(modId, "Corrupt");
            if (sub.Equals("Influence", StringComparison.Ordinal)) return Has(modId, "Influence");
            return false;
        }
        if (category.Equals("Unique", StringComparison.Ordinal))
            return Has(modId, sub);
        if (category.Equals("Bases", StringComparison.Ordinal))
        {
            if (sub.Equals("Rings", StringComparison.Ordinal))
                return Has(modId, "BreachRing") || Has(modId, "BoneRing") || Has(modId, "RingIfMatchingMonster");
            if (sub.Equals("Armour", StringComparison.Ordinal))
                return Has(modId, "GraspingMail") || Has(modId, "SacrificialGarb") ||
                       Has(modId, "RitualArmour") || Has(modId, "WardArmour");
            if (sub.Equals("Weapons", StringComparison.Ordinal))
                return Has(modId, "MinionWand") || Has(modId, "HeistWeapon");
            if (sub.Equals("Other", StringComparison.Ordinal))
                return Has(modId, "StygianVise") || Has(modId, "Talisman") || Has(modId, "SellPriceImplicit");
            if (sub.Equals("AttrReq", StringComparison.Ordinal))
                return Has(modId, "RequiresStr") || Has(modId, "DoesntRequireStr") ||
                       Has(modId, "RequiresDex") || Has(modId, "DoesntRequireDex") ||
                       Has(modId, "RequiresInt") || Has(modId, "DoesntRequireInt");
            return false;
        }
        if (category.Equals("Adjacency", StringComparison.Ordinal))
        {
            if (sub.Equals("RowCol", StringComparison.Ordinal)) return Has(modId, "RowEffect") || Has(modId, "ColumnEffect");
            if (sub.Equals("CorpseEffect", StringComparison.Ordinal)) return Has(modId, "CorpseEffect");
            if (sub.Equals("NotConsumed", StringComparison.Ordinal)) return Has(modId, "CorpsesNotConsumed");
            return false;
        }

        return MatchesSubTagForElemental(modId, modText, category, sub);
    }

    static bool MatchesSubTagForElemental(string modId, string modText, ReadOnlySpan<char> tag, ReadOnlySpan<char> sub)
    {
        if (!MatchesTagName(modId, modText, tag))
            return false;

        if (sub.Equals("Weight", StringComparison.Ordinal))
            return modId.StartsWith("More", StringComparison.OrdinalIgnoreCase) && Has(modId, "ModWeighting");
        if (sub.Equals("Tier", StringComparison.Ordinal))
            return modId.StartsWith("Rarer", StringComparison.OrdinalIgnoreCase) && Has(modId, "ModWeighting");
        if (sub.Equals("Scarcer", StringComparison.Ordinal))
            return Has(modId, "ModCondensing");
        return true;
    }

    static bool MatchesTagName(string modId, string modText, ReadOnlySpan<char> tag)
    {
        // Avoid matching "MinionWand" as elemental Minion tag
        if (tag.Equals("Minion", StringComparison.OrdinalIgnoreCase) && Has(modId, "MinionWand"))
            return false;
        return Has(modId, tag) || Has(modText, tag);
    }

    static bool Has(string source, ReadOnlySpan<char> value) =>
        !string.IsNullOrEmpty(source) && source.AsSpan().Contains(value, StringComparison.OrdinalIgnoreCase);
}
