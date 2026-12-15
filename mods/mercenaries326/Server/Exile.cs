using GameServer.Modules.Mercenary;
using Result = MercenaryEncounterActionResult;

namespace LocalExile.Mods.Mercenaries326;

public sealed partial class Mercenaries326Mod
{
    const string OfferId = "exile";

    static ExileEntry[] ActiveExiles(Player player) =>
        [.. GameEvents.GetMercenaryExiledAttributes(player)
            .Where(e => e.RemainingEncounters > 0)
            .DistinctBy(e => e.AttributeMask)
            .Take(ExileRules.Limit)
            .Select(e => new ExileEntry(e.AttributeMask, e.RemainingEncounters))];

    static string Describe(ExileEntry[] entries) =>
        entries.Length == 0 ? "none" : string.Join(", ", entries.Select(e => e.ToString()));

    static string Refusal(Result result) => result switch
    {
        Result.NoEncounter => "No mercenary encounter in this area.",
        Result.WrongStage => "Open the encounter before choosing a duel. A duel already underway cannot be changed.",
        Result.NotOwner => "Only the owner of this encounter can choose the duel.",
        Result.PlayerDead => "You must be alive to start a duel.",
        Result.InsufficientGold => "You do not have enough gold for the wager.",
        Result.RosterFull => "Your permanent mercenary roster is full.",
        Result.Unavailable => "This offer is unavailable for this encounter.",
        Result.Busy => "The mercenary is busy. Try again shortly.",
        _ => $"Duel refused ({result})."
    };

    static Result CheckOffer(Player player, MercenaryEncounterInfo? info)
    {
        if (info is null) return Result.NoEncounter;
        if (info.Stage != MercenaryEncounterStage.Talk) return Result.WrongStage;
        if (player.PlayerLife <= 0) return Result.PlayerDead;
        if (!string.IsNullOrEmpty(info.OwnerName)
            && !string.Equals(info.OwnerName, Program.CharacterName(player), StringComparison.OrdinalIgnoreCase))
            return Result.NotOwner;
        if (info.WagerCost > 0 && Game.PersonalStashOf(player).Gold < info.WagerCost) return Result.InsufficientGold;
        return Result.Accepted;
    }

    Task RefreshState(Player player) => SyncState(player, enabled: true);

    Task SyncState(Player player, bool enabled)
    {
        if (player.Closed || player.LeavingArea || _bridge.StatusOf(player) != NativeBridgeProtocol.ClientStatus.Plugin)
            return Task.CompletedTask;
        var session = NativeBridgeProtocol.Session(player);
        string? nonce;
        long generation;
        lock (session)
        {
            if (_disposed && enabled) return Task.CompletedTask;
            nonce = session.Value.Nonce;
            generation = session.Value.Generation = NativeBridgeProtocol.NextGeneration();
        }
        if (nonce is null) return enabled ? _bridge.RequestSessionAsync(player) : Task.CompletedTask;

        ExileOffer? offer = null;
        if (enabled && GameEvents.InspectMercenaryEncounter(player) is { Stage: MercenaryEncounterStage.Talk } info)
        {
            var result = CheckOffer(player, info);
            offer = new(info.DisplayName, info.AttributeMask, info.WagerCost, info.IsWarrantCall,
                result == Result.Accepted ? null : Refusal(result));
        }

        // LECE has no selection API for the hired loadout. Only arm native placement when *all* possible
        // roster targets are permanent. A mixed roster can still use the explicit chat command.
        bool armour = enabled && _settings.AllowUniqueBodyArmour;
        bool permanent = armour && MercenaryModule.LoadRoster(player).Slots is { Count: > 0 } slots
            && slots.Keys.All(key => key <= 2);
        return _bridge.SendStateAsync(player, new(nonce, generation, enabled, armour, permanent, offer,
            enabled ? ActiveExiles(player) : []));
    }

    async Task OnEncounterSpawned(Player player, MercenaryEncounterInfo info)
    {
        if (!info.IsWarrantCall)
        {
            var entries = ActiveExiles(player);
            if (entries.Length > 0)
            {
                MercenaryExiledAttribute[] next = [.. entries.Where(e => e.RemainingEncounters > 1)
                    .Select(e => new MercenaryExiledAttribute(e.AttributeMask, (byte)(e.RemainingEncounters - 1)))];
                if (!await GameEvents.SetMercenaryExiledAttributes(player, next))
                    _log("Could not update the mercenary exile countdown.");
            }
        }
        await RefreshState(player);
    }

    Task HandleExileFallback(Player player, string[] args)
    {
        if (args.Length == 1) return StartExile(player, null);
        if (args.Length == 3 && args[1].Equals("replace", StringComparison.OrdinalIgnoreCase))
        {
            string name = args[2].Replace("/", "");
            for (byte mask = 0; mask <= 6; mask++)
                if (ExileRules.Name(mask).Replace("/", "").Equals(name, StringComparison.OrdinalIgnoreCase))
                    return StartExile(player, mask);
        }
        return player.Commands!.Reply("Usage: /merc326 exile [replace <attr>] (Str, Dex, Int, Str/Dex, Str/Int, Dex/Int or Str/Dex/Int).");
    }

    Task RequestExile(Player player, ExileRequest request) => StartExile(player, request.Replace, request);

    async Task StartExile(Player player, byte? replace, ExileRequest? confirmed = null)
    {
        var info = GameEvents.InspectMercenaryEncounter(player);
        var check = CheckOffer(player, info);
        if (info is null || check != Result.Accepted)
        {
            await player.Commands!.Reply(Refusal(check));
        }
        else if (confirmed is not null && (confirmed.WagerCost != info.WagerCost || confirmed.AttributeMask != info.AttributeMask))
        {
            await player.Commands!.Reply("The mercenary offer changed. Review the wager and choose again.");
        }
        else
        {
            var entries = ActiveExiles(player);
            bool full = ExileRules.NeedsReplacement(entries, info.AttributeMask);
            if (full && !entries.Any(e => e.AttributeMask == replace))
            {
                await player.Commands!.Reply($"All exile slots are full. Choose /merc326 exile replace <attr> from {Describe(entries)}.");
            }
            else if (!full && replace.HasValue)
            {
                await player.Commands!.Reply("No replacement needed. Use /merc326 exile to start the duel.");
            }
            else
            {
                var result = await GameEvents.RequestMercenaryEncounterAction(
                    new MercenaryEncounterRequest(player, MercenaryEncounterOfferKind.Custom)
                    {
                        CustomOfferId = OfferId,
                        CustomWinVoiceEvent = "Banish"
                    });
                if (result == Result.Accepted)
                {
                    var session = NativeBridgeProtocol.Session(player);
                    lock (session) session.Value.Replacement = replace;
                    await player.Commands!.Reply($"Exile duel accepted. Win to exclude {ExileRules.Name(info.AttributeMask)} for {ExileRules.Duration} natural encounters.");
                }
                else await player.Commands!.Reply(Refusal(result));
            }
        }
        await RefreshState(player);
    }

    async Task OnDuelResolved(MercenaryDuelOutcome outcome)
    {
        var player = outcome.Player;
        if (outcome.OfferKind == MercenaryEncounterOfferKind.Custom && outcome.CustomOfferId == OfferId)
        {
            var session = NativeBridgeProtocol.Session(player);
            byte? replace;
            lock (session)
            {
                replace = session.Value.Replacement;
                session.Value.Replacement = null;
            }
            string message = "Exile duel lost. Your exiled attributes are unchanged.";
            if (outcome.Won)
            {
                var next = ApplyVictory(ActiveExiles(player), outcome.AttributeMask, replace);
                message = await GameEvents.SetMercenaryExiledAttributes(player, next)
                    ? $"Exiled {ExileRules.Name(outcome.AttributeMask)} for the next {ExileRules.Duration} natural encounters."
                    : "Exile duel won, but the roster could not be saved.";
            }
            if (!player.Closed && !player.LeavingArea) await player.Commands!.Reply(message);
        }
        // Hiring or recruiting also changes native armour eligibility.
        await RefreshState(player);
    }

    internal static MercenaryExiledAttribute[] ApplyVictory(ExileEntry[] entries, byte mask, byte? replace)
    {
        // A refresh moves to the back. If a choice no longer exists, drop the oldest only when still full.
        var kept = entries.Where(e => e.AttributeMask != mask).ToList();
        if (kept.Count >= ExileRules.Limit)
        {
            int index = kept.FindIndex(e => e.AttributeMask == replace);
            kept.RemoveAt(Math.Max(0, index));
        }
        return [.. kept.Select(e => new MercenaryExiledAttribute(e.AttributeMask, e.RemainingEncounters)),
            new(mask, ExileRules.Duration)];
    }
}
