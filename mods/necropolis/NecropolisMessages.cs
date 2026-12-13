using System;
using System.Collections.Generic;

namespace Necropolis;

/// <summary>
/// Shared wire messages exchanged between <c>necropolis.dll</c> (Gateway) and
/// <c>necropolis.Client.dll</c> (LECE 1.6.0) over channel <c>"necropolis"</c>.
/// Compiled into both assemblies with zero external dependencies.
/// </summary>
public static class NecropolisProtocol
{
    public const string Channel = "necropolis";

    // Server -> Client message types
    public const string MsgOpenMorgue = "OpenMorgue";
    public const string MsgMorgueState = "MorgueState";
    public const string MsgCoffinToast = "CoffinToast";

    // Client -> Server message types
    public const string MsgRequestState = "RequestState";
    public const string MsgCollectFromInventory = "CollectFromInventory";
    public const string MsgWithdrawToInventory = "WithdrawToInventory";
    public const string MsgBuryCoffin = "BuryCoffin";
    public const string MsgUnburyCoffin = "UnburyCoffin";
    public const string MsgAutoBury = "AutoBury";
    public const string MsgExecuteCraft = "ExecuteCraft";
    public const string MsgClaimReward = "ClaimReward";
    public const string MsgSetAutoLoot = "SetAutoLoot";
    public const string MsgSetToastDuration = "SetToastDuration";
    public const string MsgSetAutoDeleteFilter = "SetAutoDeleteFilter";
    public const string MsgDeleteCoffins = "DeleteCoffins";
    public const string MsgEstimateCraftResult = "EstimateCraftResult";
}

// -------------------------------------------------------------------------
// Client -> Server requests
// -------------------------------------------------------------------------

public sealed record MorgueRequestStateMsg(string? ArchetypeOverride = null);

public sealed record MorgueCollectMsg();

public sealed record MorgueWithdrawMsg(long LockerId, List<long>? LockerIds = null);

public sealed record MorgueBuryMsg(int SlotId, long LockerId);

public sealed record MorgueUnburyMsg(int SlotId);

public sealed record MorgueAutoBuryMsg(int MaxCount = 64);

public sealed record MorgueCraftMsg(string? ArchetypeOverride = null);

public sealed record MorgueClaimMsg(long TrayId);

public sealed record MorgueSetAutoLootMsg(bool Enabled);

public sealed record MorgueSetToastDurationMsg(float DurationSec);

public sealed record MorgueSetAutoDeleteFilterMsg(bool Enabled, List<string> Rules, int MinItemLevel = 0);

public sealed record MorgueDeleteCoffinsMsg(List<long>? LockerIds = null, List<string>? FilterRules = null);

public sealed record MorgueEstimateCraftResultMsg(string? ArchetypeOverride = null);

// -------------------------------------------------------------------------
// Server -> Client state sync
// -------------------------------------------------------------------------

public sealed record MorgueOpenMsg(bool Open, string Mode = "craft");

public sealed record CoffinToastMsg(
    int ItemLevel,
    string Category,
    string Tag,
    string SummaryText,
    bool IsDeleted = false,
    int OwnedCount = 0);

public sealed record MorgueLockerItemDto(
    long Id,
    int CorpseLevel,
    string CorpseType,
    string ModId,
    string ModText,
    string MonsterName,
    bool IsAdjacencyBuffer);

public sealed record MorgueGraveDto(
    int SlotId,
    int CorpseLevel,
    string CorpseType,
    string ModId,
    string ModText,
    string MonsterName,
    double EffectMultiplier);

public sealed record MorgueBasePreviewDto(
    string Name,
    double ProbabilityPct);

public sealed record MorgueTagEffectDto(
    string Tag,
    double WeightBonusPct,
    double TierRating,
    double CondensingPct,
    string? TierCutHint = null);

public sealed record MorguePreviewDto(
    int CorpseCount,
    int AverageCorpseLevel,
    int FinalItemLevel,
    string TargetCraftItemTypeName,
    List<MorgueBasePreviewDto> TopBases,
    List<MorgueTagEffectDto> TagEffects,
    double GlobalTierRating,
    int ExplicitModDelta,
    int QualityBonus,
    double FractureChancePct,
    double AdditionalCopyChancePct,
    double SplitChancePct,
    double MirrorChancePct,
    bool CorruptItem,
    double CorruptedImplicitChancePct,
    bool AddShaperOrElderInfluence,
    bool AddConquerorInfluence,
    double UniqueCraftChancePct,
    string? UniqueFamily,
    double PrefixWeightBonusPct = 0,
    double SuffixWeightBonusPct = 0,
    int ExplicitValueRerolls = 0,
    int BaseDefenceRerolls = 0,
    int ImplicitRerolls = 0,
    int SocketRerolls = 0,
    int LinkRerolls = 0,
    int MinLinkedSockets = 0,
    int RollBaseHigherLevelCount = 0,
    List<string>? SpecialEffects = null,
    string? GlobalTierCutHint = null,
    int MaxPossibleBaseSockets = 6);

public sealed record MorgueTagSimOddsDto(
    string Tag,
    double Chance1PlusPct,
    double Chance2PlusPct,
    double Chance3PlusPct,
    double BaselineChance1PlusPct = 0);

public sealed record MorgueSimulationDto(
    int Iterations,
    double AvgExplicitMods,
    List<MorgueTagSimOddsDto> TagOdds);

public sealed record MorgueTrayItemDto(
    long Id,
    string Name,
    string BaseName,
    string Rarity,
    int ItemLevel,
    int Quality,
    int FracturedCount,
    bool Split,
    bool Mirrored,
    bool Corrupted,
    List<string> Mods,
    string ItemClass = "");

public sealed record MorgueStateSyncMsg(
    List<MorgueLockerItemDto> LockerCoffins,
    List<MorgueGraveDto> BuriedGraves,
    MorguePreviewDto? Preview,
    List<MorgueTrayItemDto> RewardTray,
    string SelectedArchetype,
    List<string> AvailableArchetypes,
    string? StatusToast = null,
    int InventoryCoffinCount = 0,
    bool IsInHideout = false,
    bool AutoCollectEnabled = true,
    float ToastDurationSec = 3.5f,
    bool ShowHideoutWidget = true,
    bool AutoDeleteEnabled = false,
    IReadOnlyList<string>? AutoDeleteRules = null,
    double AdjacencyEffectMultiplier = 1.0,
    int AutoDeleteMinItemLevel = 0,
    MorgueSimulationDto? Simulation = null);
