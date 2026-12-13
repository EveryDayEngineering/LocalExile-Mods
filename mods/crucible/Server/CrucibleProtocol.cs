using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Modules.Crucible;

/// <summary>
/// Wire messages for Crucible weapon passive tree operations, Forge rulesets, and Forge of the Titans combining UI
/// (verified against 3.29.3c/d). Packet headers/bodies are big-endian via <see cref="LoginWriter"/> / <see cref="LoginReader"/>;
/// ruleset payloads are little-endian via <see cref="BlobWriter"/>.
/// </summary>
public static class CrucibleProtocol
{
    /// <summary>Rulesets.dat row for the in-zone Forge, registered in the area header.</summary>
    public const byte CrucibleRulesetRow = 0x89;
    /// <summary>Rulesets.dat row for the Forge of the Titans area music.</summary>
    public const byte CrucibleMapRulesetRow = 0x8c;

    /// <summary>S→C 0x7b UI kind 0x4a (<c>CrucibleCombiningWindow</c>).</summary>
    public const byte CrucibleCombiningUi = 0x4a;
    /// <summary>S→C 0x7b UI kind 0x4b (<c>CrucibleAddWeaponTreeToItemWindow</c>: Antique Furnace / Scouring Furnace).</summary>
    public const byte CrucibleFurnaceUi = 0x4b;

    /// <summary>ActiveSkills row 1815 (<c>crucible_channel</c>, ActionTypes 1163 <c>CrucibleChannel</c>) action id
    /// (<c>HASH16 0x5f29 &amp; 0x3fff = 0x1f29</c>, matching <c>SkillCatalog</c>'s 14-bit action/skill id space).</summary>
    public const ushort CrucibleChannelSkillHash = 0x1f29;

    // ---- S→C 0x02c9 (CrucibleRules 0x89 sub-messages, 0x141682b90, LE payload) ------------------------------------------

    /// <summary>Sub-message 0x00: player entered the Crucible Forge zone (inZone = 1; plays CruciblePopup / shows KB/M popup).</summary>
    public static byte[] ForgeEnterZone() => InstanceRulesets.Data(CrucibleRulesetRow, [0x00]);

    /// <summary>Sub-message 0x01: player left the Crucible Forge zone (inZone = 0; plays CruciblePopupFade / hides popup).</summary>
    public static byte[] ForgeLeaveZone() => InstanceRulesets.Data(CrucibleRulesetRow, [0x01]);

    /// <summary>Sub-message 0x02: lock the selected weapon at the forge (weaponLocked = 1; hides Back button).</summary>
    public static byte[] ForgeLockWeapon() => InstanceRulesets.Data(CrucibleRulesetRow, [0x02]);

    /// <summary>Sub-message 0x03 + f32 LE charge (0.0..1.0): updates CrucibleDifficulty bar, CrucibleChannel action and CrucibleThreat shader.</summary>
    public static byte[] ForgeCharge(float charge) =>
        InstanceRulesets.Data(CrucibleRulesetRow, new BlobWriter().U8(0x03).F32(charge).ToArray());

    /// <summary>Sub-message 0x04 + u8 active: plays CrucibleChannelStart+Loop (true) or CrucibleChannelEnd (false).</summary>
    public static byte[] ForgeChannelling(bool active) =>
        InstanceRulesets.Data(CrucibleRulesetRow, [0x04, (byte)(active ? 1 : 0)]);

    /// <summary>Sub-message 0x05 + u8 state: updates forge FMOD state and threat fade (state == 2 closes gamepad popup; >= 3 decays fade).</summary>
    public static byte[] ForgeState(byte state) =>
        InstanceRulesets.Data(CrucibleRulesetRow, [0x05, state]);

    /// <summary>S→C 0x7b kind 0x4a (CrucibleCombiningWindow): arg1 = 0 normal, 1 uber (also takes unique and corrupted items).</summary>
    public static byte[] OpenCombiningUi(bool uber) =>
        InstanceWaypoints.OpenUi(CrucibleCombiningUi, uber ? 1u : 0u);

    /// <summary>S→C 0x7b kind 0x4b (Antique/Scouring Furnace): mode 0 = add tree to uncorrupted Unique,
    /// 1 = add tree to any Unique (corrupted ok), 2 = remove tree from non-Unique.</summary>
    public static byte[] OpenFurnaceUi(byte mode) =>
        InstanceWaypoints.OpenUi(CrucibleFurnaceUi, mode);

    // ---- C→S 0x0116: Orb of Scouring weapon passive node unallocation --------------------------------------------------

    public const ushort WeaponPassiveUnallocateId = 0x0116;
    public const int WeaponPassiveUnallocateLength = 26;

    /// <summary>
    /// C→S 0x0116 (0x1435ca4e0 / writer 0x141fa09e0, 26 bytes BE): unallocate the deepest allocated node of a weapon
    /// passive tree using an Orb of Scouring.
    /// </summary>
    public sealed record WeaponPassiveUnallocate(
        uint CurrencyInventoryId, uint CurrencyItemId,
        uint TargetInventoryId, uint TargetItemId,
        uint Column, uint Row);

    public static WeaponPassiveUnallocate ReadWeaponPassiveUnallocate(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32());
    }

    // ---- C→S 0x0299 / S→C 0x029a: Crucible Combining Bench -------------------------------------------------------------

    public const ushort CombineRequestId = 0x0299;
    public const int CombineRequestLength = 18;
    public const ushort CombineResultId = 0x029a;

    /// <summary>C→S 0x0299 (0x1403e2490 → 0x141fa43e0, 18 bytes BE): combine top (sacrificed) onto bottom (surviving) item.</summary>
    public sealed record CombineRequest(
        uint TopInventoryId, uint TopItemId,
        uint BottomInventoryId, uint BottomItemId);

    public static CombineRequest ReadCombineRequest(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32(), r.U32());
    }

    /// <summary>3-bit mutation flag mask on S→C 0x029a entries (0x14309f3a0 → 0x1403f0fc0).</summary>
    [Flags]
    public enum NodeMutationFlags : byte
    {
        None = 0,
        UpgradedTier = 0x01,
        DowngradedTier = 0x02,
        Mutated = 0x04,
    }

    public sealed record NodeMutation(uint Column, uint Row, NodeMutationFlags Flags);

    /// <summary>
    /// S→C 0x029a (0x1421b7790 → 0x14250a640 → 0x1403e2d60): combining result and node mutation visual list.
    /// Send alongside 0xbf removing the top item and updating the bottom item.
    /// </summary>
    public static byte[] CombineResult(uint resultInventoryId, uint resultItemId, IReadOnlyList<NodeMutation> list)
    {
        var w = new LoginWriter().U16(CombineResultId).U32(resultInventoryId).U32(resultItemId);
        InstanceProtocol.CompactUInt(w, (uint)list.Count);
        foreach (var m in list) w.U32(m.Column).U32(m.Row).U8((byte)m.Flags);
        return w.ToArray();
    }

    // ---- C→S 0x029b / S→C 0x029c: Crucible Antique Furnace / Scouring Furnace ------------------------------------------

    public const ushort FurnaceCraftRequestId = 0x029b;
    public const int FurnaceCraftRequestLength = 10;
    public const ushort FurnaceCraftResultId = 0x029c;

    /// <summary>C→S 0x029b (0x1403d7d70 → 0x141f98f90, 10 bytes BE): apply Antique/Scouring Furnace to one item.</summary>
    public sealed record FurnaceCraftRequest(uint InventoryId, uint ItemId);

    public static FurnaceCraftRequest ReadFurnaceCraftRequest(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32());
    }

    /// <summary>S→C 0x029c (0x1421b77f0 → 0x141fa51e0, 10 bytes BE): Antique/Scouring Furnace completion ack.</summary>
    public static byte[] FurnaceCraftResult(uint inventoryId, uint itemId) =>
        new LoginWriter().U16(FurnaceCraftResultId).U32(inventoryId).U32(itemId).ToArray();
}
