using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Crucible;

/// <summary>
/// In-zone Crucible Forge encounter (placed in areas that rolled <c>ExtraTerrainFeatures</c> <c>"Crucible"</c>,
/// row 45, <c>crucible_encounter.arm</c>).
/// <para>
/// Drives native 3.29 client visuals, audio, and rulesets:
/// <c>CrucibleRules</c> (<c>0x89</c>) in the area header, <c>S→C 0x02c9</c> sub-messages <c>0x00</c>–<c>0x05</c>,
/// <c>CrucibleDevice</c> (<c>activated</c>, <c>channelling</c>, <c>in_zone</c>), <c>Fissure</c> (<c>crucible_fissure</c>,
/// <c>channelling</c>), <c>MoltenPool</c> (<c>crucible_pool</c>), the monsters' <c>crucible_frozen</c> buff and
/// <c>broken_out</c> state, and <c>ActiveSkills 1815</c> (<c>crucible_channel</c>).
/// The 3.29 client never tells the server which item or skill the player picked in the Forge popup (its page events
/// reach empty handlers, <c>0x1400f1180</c>), so <see cref="SelectTarget"/> takes the pick from a ruleset action a
/// changed client sends, and the server's default stands until one comes. No helper NPC stands beside the Forge:
/// creating <c>Metadata/NPC/Info/Crucible_GlyphRegular</c> stops the client ("Unknown object type serialized by server").
/// </para>
/// </summary>
public static class CrucibleEncounter
{
    const ushort CrucibleChannelSkillId = CrucibleProtocol.CrucibleChannelSkillHash;

    // Our own numbers: GGG never published them, and no client table holds them.
    const double ZoneEnterRadius = 18.0;
    const double ZoneLeaveRadius = 22.0;
    /// <summary>One player's channel from nothing to full charge; each further channeller adds as much.</summary>
    const double FullChargeSeconds = 10.0;
    /// <summary>Fallback for older popup plugins without explicit mouse-up reporting.</summary>
    const int StreamEndMs = 750;
    /// <summary>Steps of a full channel: each lengthens one fissure and forms a monster at a pool at its end.</summary>
    internal const int ChargeSteps = 32;
    /// <summary>The fissures: how many, where they start and how far a step takes the pools along one. Only the first
    /// step of each is drawn, as two Fissure objects: the model is about 4.5 cells long, and none showed further out
    /// (seen live).</summary>
    const int FissureArms = 8, FissurePieces = 2;
    const double FissureStart = 14.0, FissureStep = 7.0;
    /// <summary>This many held monsters of one tier become one of the next.</summary>
    internal const int MergeCount = 3;
    /// <summary>The tier of a new monster at full charge (its first is tier 1); merging reaches the second boss, tier 10.</summary>
    const int TopSpawnTier = 9;
    internal const int BossTier = 9, MaxTier = 10;
    /// <summary>Percent per tier that a monster below the bosses is magic, or rare.</summary>
    const int MagicChancePerTier = 8, RareChancePerTier = 3;
    /// <summary>More damage dealt and less damage taken by a monster formed at full charge, in percent.</summary>
    const int FullChargeMoreDamage = 50, FullChargeLessDamageTaken = 30;
    /// <summary>The sum of <c>MonsterVarieties.ExperienceMultiplier</c> over the monsters killed that pays the area
    /// level's Bar1: a full channel's monsters sum to about 1830 for most themes (Chaos and Demon about 2200), a little
    /// over it. Taking the area level's row of
    /// <c>WeaponPassiveTreeBalancePerItemLevel</c> as the curve is ours too.</summary>
    const double XpReferenceSum = 1650.0;
    /// <summary>Tiers per step of a released monster's <c>crystal_size</c> (0..3).</summary>
    const int TiersPerCrystalSize = 2;
    /// <summary>The channel animation by what the target is.</summary>
    const int OneHandAnimSet = 0, TwoHandAnimSet = 1, ShieldAnimSet = 2;

    /// <summary><c>CrucibleDevice.ot</c> plays <c>breakout_wave</c> 1.0 s after <c>activated = 1</c>.</summary>
    const int BreakoutDelayMs = 1000;

    /// <summary>The module's settings.</summary>
    public static double ExperienceMultiplier = 1;

    enum Phase { Idle, Channeling, Spawning, Active, Completed }

    sealed class WorldObj
    {
        public uint Id;
        public string Type = "";
        public int X, Y;
        public float Rotation;
        public bool Blocked;
        public Dictionary<string, int> States = [];
    }

    /// <summary>A molten monster waiting at its pool for the release.</summary>
    sealed record Held(uint Id, int Tier, WorldObj Pool, SpawnedMonster Body, ushort FrozenBuff);

    sealed class EncounterState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built;
        public volatile Phase Phase = Phase.Idle;
        public int AreaLevel = 1;
        public WorldObj? Device;
        public List<WorldObj> Fissures = [];
        public List<WorldObj> Pools = [];
        public List<WorldObj> AllObjects = [];

        /// <summary>Players inside the ring.</summary>
        public int InZone;
        public float Charge;
        public int Steps;
        public CrucibleMonsters.ThemePool? Theme;
        /// <summary>Everyone who channelled: each one's own target item gets the experience.</summary>
        public HashSet<Player> Channellers = [];
        public List<Held> Held = [];
        public long BreakoutAtMs;

        // The released monsters still alive, and the experience multipliers of those killed.
        public HashSet<uint> Monsters = [];
        public Dictionary<uint, SpawnedMonster> Bodies = [];
        public int KilledExperience;
        /// <summary>The kills whose loot is still to roll (<see cref="CrucibleDrops"/>), by object id.</summary>
        public readonly Dictionary<uint, CrucibleKill> Kills = [];
    }

    /// <summary>A released Forge monster's kill, as its loot rolls it: the charge is the encounter's. The body is kept
    /// because a shattered or consumed corpse is already gone from the area's monsters when the loot rolls.</summary>
    internal readonly record struct CrucibleKill(SpawnedMonster Body, MonsterRarity Rarity, int AreaLevel, float Charge);

    // Released monsters survive a reload, unlike the device, viewers and XP targets. Keep only the
    // full-charge flag per released id in the instance. The monster was spawned at the area's level.
    internal static void RecordRelease(InstanceState instance, uint id, float charge) =>
        instance.ContentState[$"crucible.drop.{id}"] = charge >= 1f ? "full" : "partial";

    /// <summary>Records the body until the loot roll, even if it was shattered or consumed.</summary>
    internal static void RecordKill(InstanceState instance, uint objectId, in CrucibleKill kill)
    {
        if (objectId == 0) return;
        var encounter = Instances.GetOrCreateValue(instance);
        lock (encounter.Kills) encounter.Kills[objectId] = kill;
    }

    /// <summary>Takes the kill <see cref="OnKill"/> recorded for this monster, if it was a released Forge monster.
    /// Allocates nothing.</summary>
    internal static bool TakeKill(Player player, uint objectId, out CrucibleKill kill)
    {
        kill = default;
        if (objectId == 0 || player.Instance is not { } instance || !Instances.TryGetValue(instance, out var encounter)) return false;
        lock (encounter.Kills) return encounter.Kills.Remove(objectId, out kill);
    }

    /// <summary>The tier a monster formed at this step of the channel takes (its first is tier 1).</summary>
    internal static int SpawnTier(int step) => 1 + step * TopSpawnTier / ChargeSteps;

    /// <summary>Higher tiers are more often magic or rare ("internal tiering system", GGG Q&amp;A); the two bosses are
    /// unique. <paramref name="roll"/> is 0..99.</summary>
    internal static MonsterRarity RarityFor(int tier, int roll) => tier >= BossTier ? MonsterRarity.Unique
        : roll < tier * RareChancePerTier ? MonsterRarity.Rare
        : roll < tier * (RareChancePerTier + MagicChancePerTier) ? MonsterRarity.Magic : MonsterRarity.Normal;

    sealed class PlayerView
    {
        public bool InZone;
        public bool WeaponLocked;
        public int LastPreviewXp;

        // The item this player channels for.
        public byte TargetRow;
        public uint TargetItemId;
        public ushort VisualHash;
        public int AnimSet;
        public int ThemeTag = -1;

        public bool Holding;
        public ChannelInput Input;
    }

    // Keep the first use's sequence through repeats. A legacy popup only gives us
    // skill uses, but once the plugin confirms the button we can wait for mouse-up.
    internal struct ChannelInput(ushort sequence, bool popup, long now)
    {
        public readonly ushort Sequence = sequence;
        public bool AwaitingButton { get; private set; } = popup;
        long lastUseMs = now;

        public void Repeat(long time) => lastUseMs = time;
        public readonly bool TimedOut(long time) => AwaitingButton && time - lastUseMs >= StreamEndMs;

        public bool Released(ushort inputSequence, bool held)
        {
            if (inputSequence != Sequence) return false;
            AwaitingButton = false;
            return !held;
        }
    }

    static readonly ConditionalWeakTable<InstanceState, EncounterState> Instances = new();
    static readonly ConditionalWeakTable<Player, PlayerView> Views = new();

    public static void Clear()
    {
        foreach (var (instance, encounter) in Instances)
        {
            if (encounter.Phase is Phase.Active or Phase.Completed)
                instance.ContentState["crucible.released"] = "1";
            encounter.Phase = Phase.Completed;
            CrucibleModule.RemoveObjects(instance, encounter.AllObjects.Select(o => o.Id), world =>
            {
                // These monsters are frozen indefinitely until this mod releases them.
                foreach (var held in encounter.Held)
                {
                    if (!world.Monsters.Remove(held.Id, out var body)) continue;
                    body.Dead = true;
                    body.Life = 0;
                    ++body.ActionGeneration;
                    instance.World.MonsterOrigins.TryRemove(held.Id, out _);
                    world.Delta.RemoveSharedObject(held.Id, InstanceProtocol.RemoveObject(held.Id));
                }
            });
        }
        Instances.Clear();
        Views.Clear();
    }

    internal static IEnumerable<Player> Members(Player player)
    {
        var framed = player.Frames.Players();
        if (framed.Length > 0)
            return framed.Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, player.Instance));
        return player.Closed || player.LeavingArea ? [] : [player];
    }

    /// <summary>Whether the player's current area layout placed an in-zone Crucible Forge.</summary>
    public static bool HasForgeInLayout(Player player) =>
        !CrucibleTables.IsForgeArea(player.Layout.Id)
        && player.Layout.Level?.RoomObjects.Any(o =>
            o.Type.Equals(CrucibleTables.DeviceType, StringComparison.OrdinalIgnoreCase)) == true;

    static bool HasForge(Player player, out EncounterState encounter)
    {
        encounter = null!;
        return player.Instance is not null && Instances.TryGetValue(player.Instance, out encounter!) && encounter.Device is not null;
    }

    /// <summary>Spawns the <c>CrucibleDevice</c> once on <see cref="GameEvents.AreaGenerated"/>.</summary>
    public static async Task OnAreaGenerated(Player player)
    {
        if (player.Instance is null || CrucibleTables.IsForgeArea(player.Layout.Id) || player.Layout.Level is not { } level)
            return;

        var devicePlacement = level.RoomObjects.FirstOrDefault(o =>
            o.Type.Equals(CrucibleTables.DeviceType, StringComparison.OrdinalIgnoreCase));
        if (devicePlacement is null) return;

        if (player.Instance.ContentState.ContainsKey("crucible.released")) return;
        var encounter = Instances.GetOrCreateValue(player.Instance);
        WorldObj? created = null;
        await encounter.Gate.WaitAsync();
        try
        {
            if (!encounter.Built)
            {
                Build(player, encounter, devicePlacement);
                encounter.Built = true;
                created = encounter.Device;
            }
        }
        finally { encounter.Gate.Release(); }

        if (created is not null)
            await CreateObject(player, created);
    }

    /// <summary>Syncs the Forge popup, sets the blocker, and catches late joiners up on <see cref="GameEvents.PlayerEntered"/>.</summary>
    public static async Task OnPlayerEntered(Player player)
    {
        if (player.Instance is null || !HasForgeInLayout(player))
            return;

        // Idempotent fallback if loaded mid-instance after AreaGenerated.
        await OnAreaGenerated(player);

        await CrucibleNativeBridge.SendStateAsync(player, enabled: true);

        if (!HasForge(player, out var encounter)) return;
        if (encounter.Device is { } device)
            ApplyBlocker(player, device);

        // Who arrives after the release missed the state's one send.
        if (encounter.Phase is Phase.Spawning or Phase.Active or Phase.Completed)
            await Send(player, CrucibleProtocol.ForgeState((byte)(encounter.Phase == Phase.Completed ? 3 : 2)),
                "0x02c9 CrucibleRules state for a late arrival");

        // Late joiner during channeling/breakout: show held monsters in stasis (AreaObjectRecords does not replay buffs).
        if (encounter.Phase is Phase.Channeling or Phase.Spawning && CrucibleTables.Current.FrozenBuff is ushort frozen)
        {
            Held[] heldSnapshot;
            await encounter.Gate.WaitAsync();
            try { heldSnapshot = [.. encounter.Held]; }
            finally { encounter.Gate.Release(); }

            foreach (var held in heldSnapshot)
            {
                if (held.FrozenBuff == 0) continue;
                await SendOwnWorldRecord(player,
                    InstanceEntities.AddBuff(held.Id, held.FrozenBuff, frozen,
                        visual: CrucibleTables.Current.StasisVisuals[(int)held.Body.Rarity]),
                    $"0x01c1 late joiner monster 0x{held.Id:x} crucible_frozen");
            }
        }
    }

    static void Build(Player player, EncounterState encounter, PlacedTileObject deviceAt)
    {
        int worldLevel = ClientTables.TableOrEmpty("WorldAreas")
            .FirstOrDefault(r => r.Text("Id") == player.Layout.Id) is { Table: not null } wa ? wa.Int("AreaLevel") : 1;
        encounter.AreaLevel = Math.Clamp(MapRunOf(player)?.Area.Level is > 0 ? MapRunOf(player)!.Area.Level : worldLevel, 1, 100);

        var device = new WorldObj
        {
            Id = player.Instance.World.TakeObjectId(),
            Type = CrucibleTables.DeviceType,
            X = deviceAt.X,
            Y = deviceAt.Y,
            Rotation = deviceAt.Rotation,
            Blocked = true,
            States = new() { ["activated"] = 0, ["channelling"] = 0, ["in_zone"] = 0 },
        };
        encounter.Device = device;
        encounter.AllObjects.Add(device);

        Console.WriteLine($"[crucible] In-zone Crucible Forge placed in {player.Layout.Id} (lvl {encounter.AreaLevel}) at ({device.X},{device.Y}), device=0x{device.Id:x}");
    }

    static (QuestObject Object, IReadOnlyList<string> Components, bool Blocking)? Describe(WorldObj obj)
    {
        if (CrucibleTables.Current.Objects.TryGetValue(obj.Type, out var info))
        {
            var states = info.States;
            if (states is not null)
            {
                foreach (var (k, v) in obj.States) states = states.Set(k, v);
            }
            var quest = new QuestObject(obj.X, obj.Y, info.Components, obj.Rotation, Blocked: obj.Blocked)
            {
                StateMachine = states,
            };
            return QuestObject.CanSerialize(info.Components, states is not null) ? (quest, info.Components, info.Blocking) : null;
        }

        return null;
    }

    static async Task CreateObject(Player player, WorldObj obj)
    {
        if (Describe(obj) is not var (quest, _, blocking)) return;
        byte[] blob = InstanceEntities.CreateObject(obj.Id, InstanceEntities.ObjectTypeHash(obj.Type), quest.Blob());
        await SendWorldCreate(player, obj.Id, () => blob, $"crucible {obj.Type.Split('/')[^1]} 0x{obj.Id:x} at ({obj.X},{obj.Y})",
            wake: true, awaitBirth: false);
        if (blocking)
        {
            foreach (var member in Members(player))
                ApplyBlocker(member, obj);
        }
    }

    static void ApplyBlocker(Player player, WorldObj obj)
    {
        if (!CrucibleTables.Current.Objects.TryGetValue(obj.Type, out var info) || !info.Blocking) return;
        if (!info.HasStationaryCollision)
        {
            player.SetBlocker(obj.Id, obj.X, obj.Y, Math.Max(0, info.Size - 1), null);
        }
        else
        {
            var (size, hull) = StationaryCollision.Resolve(obj.Type);
            if (size >= 0) player.SetBlocker(obj.Id, obj.X, obj.Y, size, hull);
        }
    }

    /// <summary>Broadcasts updated StateMachine states to the area via <c>SendWorldRecord</c> (<c>AreaDelta</c> + <c>Area.Objects</c>).</summary>
    static Task SendStates(Player player, IReadOnlyList<WorldObj> objects)
    {
        var sends = new List<Task>(objects.Count);
        foreach (var obj in objects)
        {
            if (Describe(obj) is not var (quest, components, _) || quest.StateMachine is null) continue;
            int smIndex = components.ToList().IndexOf("StateMachine");
            if (smIndex < 0) continue;
            sends.Add(SendWorldRecord(player, obj.Id,
                InstanceEntities.StateMachineUpdate(obj.Id, (byte)smIndex, quest.StateMachine), null));
        }
        return Task.WhenAll(sends);
    }

    static Task BroadcastRules(Player player, byte[] message, string? log = null) =>
        Task.WhenAll(Members(player).Select(member =>
            // A copy each: the wire encrypts a packet in place, so the second player would get noise.
            Send(member, [.. message], log)));

    /// <summary>Provides <c>in_crucible_zone</c> and channeling weapon visual/animation stats on <see cref="GameEvents.Stats"/>.</summary>
    public static void OnStats(StatSheet sheet)
    {
        var player = sheet.Player;
        if (!HasForge(player, out _) || !Views.TryGetValue(player, out var view) || !view.InZone) return;

        sheet.Add(CrucibleTables.InZoneStat, 1);
        if (view.VisualHash != 0)
            sheet.Add(CrucibleTables.ChannelWeaponVisualStat, view.VisualHash);
        sheet.Add(CrucibleTables.ChannelWeaponAnimStat, view.AnimSet);
    }

    /// <summary>Grants <c>ActiveSkills 1815</c> (<c>crucible_channel</c>) while in an area with an active Crucible Forge.</summary>
    public static IReadOnlyList<GrantedSkill> GrantedSkills(Player player)
    {
        if (!HasForge(player, out var encounter) || encounter.Phase is Phase.Completed) return [];
        var skill = SkillsFor(player).Find(CrucibleChannelSkillId, "CrucibleChannel", 1);
        return skill is not null ? [skill] : [];
    }

    /// <summary>Binds <c>crucible_channel</c> onto the first open skill-bar slot for vanilla clients without the LECE
    /// <c>crucible</c> client plugin. When the LECE plugin is active, channelling starts natively by click-and-hold in
    /// the restored Forge popup while <see cref="GrantedSkills"/> still grants <c>crucible_channel</c>.</summary>
    public static void OnSkillBarBuilding(Player player, ushort[] ids)
    {
        if (!HasForge(player, out var encounter) || encounter.Phase is Phase.Completed) return;
        if (CrucibleNativeBridge.HasClientPlugin(player)) return;
        if (Array.IndexOf(ids, CrucibleChannelSkillId) >= 0) return;
        for (int i = 3; i < ids.Length; i++)
        {
            if (ids[i] == 0) { ids[i] = CrucibleChannelSkillId; return; }
        }
    }

    /// <summary>Handles C→S <c>0x02ca</c> <c>HostRuleset 0xA0</c> frames for the optional LECE <c>crucible</c> client plugin.</summary>
    public static Task<bool> HandleHostRulesetPacket(Player player, byte[] message) =>
        CrucibleNativeBridge.TryHandleRulesetActionAsync(
            player,
            message,
            OnClientPluginReady,
            HandlePopupSelectItem,
            HandlePopupSelectNode,
            HandlePopupButton);

    static async Task HandlePopupButton(Player player, ushort sequence, bool held)
    {
        if (player.Connection.LockstepClient || !Views.TryGetValue(player, out var view)
            || !view.Holding || !HasForge(player, out var encounter)) return;
        if (view.Input.Released(sequence, held)) await Stop(player, view, encounter);
    }

    static async Task OnClientPluginReady(Player player)
    {
        await CrucibleNativeBridge.SendStateAsync(player, enabled: true);
        if (!HasForge(player, out var encounter) || encounter.Phase is Phase.Completed) return;

        // Remove the vanilla action-bar binding if initial SkillBarBuilding ran before the LECE handshake arrived.
        await SendSkillBar(player);

        if (Views.TryGetValue(player, out var view) && view.InZone)
        {
            await SendPopupItemSync(player, view);
            int previewXp;
            await encounter.Gate.WaitAsync();
            try { previewXp = ComputePreviewExperience(encounter); }
            finally { encounter.Gate.Release(); }
            view.LastPreviewXp = previewXp;
            await CrucibleNativeBridge.SendXpPreviewAsync(player, previewXp);
        }
    }

    static Task SendPopupItemSync(Player player, PlayerView view)
    {
        uint invId = view.TargetItemId != 0 ? PlayerInventories.InventoryId(view.TargetRow) : 0u;
        return CrucibleNativeBridge.SendItemSyncAsync(player, invId, view.TargetItemId);
    }

    static int ComputePreviewExperience(EncounterState encounter)
    {
        int heldExpSum = 0;
        foreach (var held in encounter.Held)
            heldExpSum += held.Body.Variety?.ExperienceMultiplier ?? 0;
        if (heldExpSum <= 0) return 0;
        return (int)Math.Round(CrucibleTables.Current.BalanceFor(encounter.AreaLevel).Bar1
            * (heldExpSum / XpReferenceSum) * ExperienceMultiplier);
    }

    /// <summary>Handles an item pick or Back (<c>(0, 0)</c>) from the LECE-restored Forge popup.</summary>
    public static async Task HandlePopupSelectItem(Player player, uint inventoryId, uint itemId)
    {
        if (!HasForge(player, out var encounter) || encounter.Phase is not (Phase.Idle or Phase.Channeling)) return;
        if (!Views.TryGetValue(player, out var view) || !view.InZone || view.WeaponLocked) return;

        if (inventoryId == 0 && itemId == 0)
        {
            view.TargetItemId = 0;
            view.VisualHash = 0;
            view.ThemeTag = -1;
            await WorldOf(player).RefreshStats();
            await CrucibleNativeBridge.SendItemSyncAsync(player, 0, 0);
            return;
        }

        if (PlayerInventories.Row(inventoryId) is byte itemRow
            && await SelectTarget(player, itemRow, itemId, column: -1, row: 0))
        {
            await CrucibleNativeBridge.SendItemSyncAsync(player, inventoryId, itemId);
            int previewXp;
            await encounter.Gate.WaitAsync();
            try { previewXp = ComputePreviewExperience(encounter); }
            finally { encounter.Gate.Release(); }
            view.LastPreviewXp = previewXp;
            await CrucibleNativeBridge.SendXpPreviewAsync(player, previewXp);
        }
    }

    /// <summary>Handles a passive tree branch click from the LECE-restored Forge popup.</summary>
    public static async Task HandlePopupSelectNode(Player player, int column, int row)
    {
        if (!HasForge(player, out var encounter) || encounter.Phase is not (Phase.Idle or Phase.Channeling)) return;
        if (!Views.TryGetValue(player, out var view) || !view.InZone || view.TargetItemId == 0) return;
        await SelectTarget(player, view.TargetRow, view.TargetItemId, column, row);
    }

    // ---- the player's target -------------------------------------------------------------------------------------------

    /// <summary>The pick of a changed client's Forge popup, as the action of ruleset 0x89 (little-endian). The 3.21
    /// client sent two: u8 0, u32 item id, u32 inventory id for the item (both 0 for Back: no item, so nothing changes),
    /// and u8 1, u8 column, u8 row for a skill of the item sent last.</summary>
    static (uint InventoryId, uint ItemId, int Column, int Row)? ReadSelection(ReadOnlySpan<byte> payload, PlayerView view) =>
        payload.Length switch
        {
            9 when payload[0] == 0 =>
                (BinaryPrimitives.ReadUInt32LittleEndian(payload[5..]), BinaryPrimitives.ReadUInt32LittleEndian(payload[1..]), -1, 0),
            3 when payload[0] == 1 && view.TargetItemId != 0 =>
                (PlayerInventories.InventoryId(view.TargetRow), view.TargetItemId, payload[1], payload[2]),
            _ => null,
        };

    /// <summary>Handles C→S <c>0x02ca</c> for <c>CrucibleRules</c> (<c>0x89</c>).</summary>
    public static async Task<bool> HandleRulesetAction(Player player, ReadOnlyMemory<byte> payload)
    {
        if (Views.TryGetValue(player, out var view) && ReadSelection(payload.Span, view) is var (inventory, item, column, row))
        {
            if (inventory == 0 && item == 0)
            {
                await HandlePopupSelectItem(player, 0, 0);
            }
            else if (PlayerInventories.Row(inventory) is byte itemRow
                && await SelectTarget(player, itemRow, item, column, row)
                && column < 0
                && CrucibleNativeBridge.HasClientPlugin(player))
            {
                await CrucibleNativeBridge.SendItemSyncAsync(player, inventory, item);
            }
        }
        return true;
    }

    static bool Eligible(Player player, byte itemRow, uint itemId, out InventoryItem found, out ItemCatalog.BaseType type)
    {
        var catalog = ItemsFor(player);
        found = ItemsOf(player).Items(itemRow).FirstOrDefault(i => i.Id == itemId)!;
        type = found is null ? null! : catalog.ByHash(found.Item.TypeHash)!;
        // The popup marks an item whose last bar is full "Max" (ClientStrings 6802).
        return type is not null && CrucibleTreeEngine.CanChannelInForge(found!.Item, type, catalog.Mods)
            && !(CrucibleTreeStorage.GetTree(found.Item, catalog.Mods) is { HasTree: true } tree
                && tree.Experience >= (uint)CrucibleTables.Current.BalanceFor((int)Math.Max(1, tree.BalanceItemLevel)).Bar5);
    }

    /// <summary>
    /// Makes an equipped item (ClientStrings 6749: "Select an equipped item:"; both weapon sets) this player's target at
    /// the Forge, and <c>(column, row)</c> the skill its experience goes towards. A negative column, or an item without
    /// a revealed tree, means "unlock the tree".
    /// </summary>
    public static async Task<bool> SelectTarget(Player player, byte itemRow, uint itemId, int column, int row)
    {
        if (!HasForge(player, out var encounter) || encounter.Phase is not (Phase.Idle or Phase.Channeling)) return false;
        if (!Views.TryGetValue(player, out var view) || !view.InZone) return false;
        // Equipped weapon sets, unique Crucible helmet (stat 18439), or the 3.21.0b Page 0 MainInventory slot.
        if (itemRow is not (PlayerInventories.Weapon1 or PlayerInventories.Offhand1 or PlayerInventories.Weapon2
            or PlayerInventories.Offhand2 or PlayerInventories.Helmet or PlayerInventories.MainInventory)
            || !Eligible(player, itemRow, itemId, out var found, out var type))
            return false;

        var catalog = ItemsFor(player);
        var item = found.Item;
        if (column < 0 || CrucibleTreeStorage.GetTree(item, catalog.Mods) is not { HasTree: true } tree)
            column = -1;
        else if (CrucibleTreeEngine.SelectOrAllocateNode(tree, column, row) is not { } chosen)
        {
            // A skill that cannot be chosen changes nothing on the target the player has.
            if (view.TargetItemId == itemId && view.TargetRow == itemRow) return false;
            column = -1;
        }
        // The same pick again (the popup repeats it) is no change to save.
        else if (chosen.Equals(tree))
        {
            if (view.TargetItemId == itemId && view.TargetRow == itemRow) return true;
        }
        else if (ItemsOf(player).Change(itemRow, itemId, i => CrucibleTreeStorage.WithTree(i, chosen, catalog.Mods)) is { } updated)
        {
            item = updated.Item;
            await Send(player,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(itemRow), ItemsOf(player).NextRevision(itemRow), [itemId], [updated]),
                $"0x00bf inventory {PlayerInventories.InventoryId(itemRow)}: Crucible skill ({column},{row}) chosen on {type.Name}");
        }

        view.TargetRow = itemRow;
        view.TargetItemId = itemId;
        view.VisualHash = type.VisualIdentity;
        view.AnimSet = CrucibleTreeEngine.CategoryOf(item, type, catalog.Mods) switch
        {
            CrucibleTreeEngine.WeaponCategory.TwoHand => TwoHandAnimSet,
            CrucibleTreeEngine.WeaponCategory.Shield => ShieldAnimSet,
            _ => OneHandAnimSet,
        };
        view.ThemeTag = ThemeTagOf(item, catalog);
        await WorldOf(player).RefreshStats();
        Console.WriteLine($"[crucible] {CharacterName(player)} target row={itemRow} item={itemId} ({type.Name}) node=" +
            (column < 0 ? "none (the tree's default)" : $"({column},{row})"));
        return true;
    }

    /// <summary>The player's target if it still stands, else the server's default: the first eligible of the main
    /// hand, the off hand and the second set's two (our own order), with no skill chosen.</summary>
    static async Task<bool> EnsureTarget(Player player, PlayerView view)
    {
        if (view.TargetItemId != 0 && Eligible(player, view.TargetRow, view.TargetItemId, out _, out _)) return true;
        view.TargetItemId = 0;
        view.VisualHash = 0;
        foreach (byte itemRow in (ReadOnlySpan<byte>)[PlayerInventories.Weapon1, PlayerInventories.Offhand1, PlayerInventories.Weapon2, PlayerInventories.Offhand2])
            foreach (var item in ItemsOf(player).Items(itemRow))
                if (Eligible(player, itemRow, item.Id, out _, out _))
                    return await SelectTarget(player, itemRow, item.Id, -1, 0);
        return false;
    }

    /// <summary>The <c>CrucibleTags</c> row most of the tree's skills carry ("light correlation" with the item, GGG
    /// Q&amp;A), -1 without a tree.</summary>
    static int ThemeTagOf(Item item, ItemCatalog catalog)
    {
        if (CrucibleTreeStorage.GetTree(item, catalog.Mods) is not { HasTree: true } tree) return -1;
        Span<int> counts = stackalloc int[CrucibleMonsters.Pools.Count];
        int best = -1;
        foreach (var node in tree.Nodes)
            if (catalog.Mods.ByHash(node.ModHash) is { } mod && CrucibleTables.Current.SkillByModRow.TryGetValue(mod.Row, out var skill))
                foreach (int tag in skill.CrucibleTagRows)
                    if ((uint)tag < (uint)counts.Length && ++counts[tag] > (best < 0 ? 0 : counts[best])) best = tag;
        return best;
    }

    // ---- channelling ---------------------------------------------------------------------------------------------------

    /// <summary>Handles C→S skill uses of <c>crucible_channel</c> (<c>0x1f29</c>): the start of a channel, or one more
    /// frame of the popup's click-and-hold.</summary>
    public static async Task<bool> HandleChannelSkill(Player player, ushort skillId, ushort sequence, ushort flags)
    {
        if (skillId != CrucibleChannelSkillId)
        {
            // Another action ends the client's channel, so it is a release here too; the game then gets the action.
            await HandleChannelEnd(player);
            return false;
        }
        if (!HasForge(player, out var encounter) || encounter.Device is not { } device) return true;
        var view = Views.GetOrCreateValue(player);
        if (view.Holding)
        {
            view.Input.Repeat(Environment.TickCount64);
            return true;
        }

        bool began = false, started = false;
        // Once the Forge is released a use does nothing more: a click-and-hold's last frame can come after its release.
        if (encounter.Phase is Phase.Idle or Phase.Channeling && view.InZone && await EnsureTarget(player, view))
        {
            await encounter.Gate.WaitAsync();
            try
            {
                if (encounter.Phase == Phase.Idle)
                {
                    encounter.Phase = Phase.Channeling;
                    encounter.Theme = CrucibleMonsters.ThemeFor(view.ThemeTag, Random.Shared);
                    device.States["channelling"] = 1;
                    began = true;
                }
                if (encounter.Phase == Phase.Channeling)
                {
                    lock (encounter.Channellers) encounter.Channellers.Add(player);
                    bool popup = CrucibleNativeBridge.HasClientPlugin(player) && !player.Connection.LockstepClient;
                    view.Input = new(sequence, popup, Environment.TickCount64);
                    view.Holding = true;
                    started = true;
                }
            }
            finally { encounter.Gate.Release(); }
        }
        if (!started)
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            return true;
        }

        // The client stands to channel. The walk the server still runs for it ends here, as for any skill used in
        // place, and nothing held in lockstep (a Move, an attack, an object click) starts again: else the server's
        // player walks on alone, out of the ring, or attacks under the channel.
        (int X, int Y) pos;
        lock (player.Area.Monsters)
        {
            double now = AreaTime(player);
            pos = player.Walk.Position(now);
            player.Walk.Order(pos.X, pos.Y, now);
            Interlocked.Increment(ref player.ActionCount);
            player.LockstepHold.Clear();
            player.LockstepSkill.Clear(finishChannel: true);
            player.LockstepUse = null;
        }
        view.WeaponLocked = true;
        await SendWorldRecord(player, player.Id,
            InstanceProtocol.ActionStarted(player.Id, pos.X, pos.Y, device.X, device.Y, skillId, sequence, flags),
            "0x01ab CrucibleChannel start");
        if (view.Input.AwaitingButton) await CrucibleNativeBridge.SendChannelAsync(player, sequence);
        await Send(player, CrucibleProtocol.ForgeLockWeapon(), "0x02c9 CrucibleRules lockWeapon");
        if (began)
        {
            await SendStates(player, [device]);
            await BroadcastRules(player, CrucibleProtocol.ForgeChannelling(true), "0x02c9 CrucibleRules channelling=1");
            await BroadcastRules(player, CrucibleProtocol.ForgeState(1), "0x02c9 CrucibleRules state=1");
            await BroadcastRules(player, CrucibleProtocol.ForgeCharge(0));
        }
        return true;
    }

    public static bool IsHolding(Player player)
    {
        if (!HasForge(player, out _) || !Views.TryGetValue(player, out var view) || !view.Holding) return false;
        view.Input.Repeat(Environment.TickCount64);
        return true;
    }

    /// <summary>Handles C→S <c>0x0199</c> (the skill bar key was let go).</summary>
    public static async Task<bool> HandleChannelEnd(Player player)
    {
        if (!HasForge(player, out var encounter) || !Views.TryGetValue(player, out var view) || !view.Holding) return false;
        await Stop(player, view, encounter);
        return true;
    }

    /// <summary>A channeller lets go: the others channel on, and the last one's release starts the wave. Ours: GGG only
    /// says that a channeller leaving the ring starts it and that a second of channelling is enough to take part.</summary>
    static async Task Stop(Player player, PlayerView view, EncounterState encounter)
    {
        // Under the gate: two who let go at once must not each take the other for still holding.
        bool last;
        await encounter.Gate.WaitAsync();
        try
        {
            if (!view.Holding) return;
            last = !Members(player).Any(m => !ReferenceEquals(m, player) && Views.TryGetValue(m, out var other) && other.Holding);
            if (!last) view.Holding = false;
        }
        finally { encounter.Gate.Release(); }
        if (last) await Release(player, encounter);
        else await EndChannel(player, view);
    }

    static async Task EndChannel(Player player, PlayerView view)
    {
        if (player.Connection.LockstepClient && view.Input.Sequence != 0)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ChannelFinished(player.Id, view.Input.Sequence), $"0x01ae CrucibleChannel end (seq 0x{view.Input.Sequence:x4})");
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), "0x01ac CrucibleChannel end");
    }

    /// <summary>Waits for sends to several players: one player's dead connection does not stop the others'.</summary>
    static async Task Settle(Task sends)
    {
        try { await sends; }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    /// <summary>Proximity, the channel's charge, the breakout and the wave's end (<see cref="GameEvents.AreaTick"/>).</summary>
    public static Task Tick(Player player, double dt)
    {
        if (player.Instance is null || !Instances.TryGetValue(player.Instance, out var encounter)
            || encounter.Device is not { } device || encounter.Phase == Phase.Completed)
            return Task.CompletedTask;
        (int X, int Y) pos;
        lock (player.Area.Monsters) pos = player.Walk.Position(AreaTime(player));
        long dx = pos.X - device.X, dy = pos.Y - device.Y;
        double distanceSquared = dx * dx + dy * dy;
        if (encounter.Phase == Phase.Idle && encounter.InZone == 0 && distanceSquared > ZoneEnterRadius * ZoneEnterRadius)
            return Task.CompletedTask;
        return TickNear(player, encounter, device, distanceSquared, dt);
    }

    static async Task TickNear(Player player, EncounterState encounter, WorldObj device, double distanceSquared, double dt)
    {
        var view = Views.GetOrCreateValue(player);
        // Who dies gets no experience, also when resurrected before the last kill. Ours: GGG only says "if you
        // complete the encounter" (Q&A).
        if (player.PlayerLife == 0)
            lock (encounter.Channellers) encounter.Channellers.Remove(player);

        if (encounter.Phase is Phase.Idle or Phase.Channeling)
        {
            if (!view.InZone && distanceSquared <= ZoneEnterRadius * ZoneEnterRadius)
            {
                view.InZone = true;
                if (Interlocked.Increment(ref encounter.InZone) == 1 && encounter.Phase == Phase.Idle)
                {
                    device.States["in_zone"] = 1;
                    await SendStates(player, [device]);
                }
                await Send(player, CrucibleProtocol.ForgeEnterZone(), "0x02c9 CrucibleRules inZone=1");
                // Who walks into a channel missed its start.
                if (encounter.Phase == Phase.Channeling)
                {
                    await Send(player, CrucibleProtocol.ForgeChannelling(true), "0x02c9 CrucibleRules channelling=1");
                    await Send(player, CrucibleProtocol.ForgeState(1), "0x02c9 CrucibleRules state=1");
                    await Send(player, CrucibleProtocol.ForgeCharge(encounter.Charge), null);
                }
                if (CrucibleNativeBridge.HasClientPlugin(player))
                {
                    if (!view.WeaponLocked)
                    {
                        view.TargetItemId = 0;
                        view.VisualHash = 0;
                        view.ThemeTag = -1;
                    }
                    await SendPopupItemSync(player, view);
                    int previewXp;
                    await encounter.Gate.WaitAsync();
                    try { previewXp = ComputePreviewExperience(encounter); }
                    finally { encounter.Gate.Release(); }
                    view.LastPreviewXp = previewXp;
                    await CrucibleNativeBridge.SendXpPreviewAsync(player, previewXp);
                }
                else
                {
                    await EnsureTarget(player, view);
                }
                await WorldOf(player).RefreshStats();
            }
            else if (view.InZone && distanceSquared > ZoneLeaveRadius * ZoneLeaveRadius)
            {
                // "Once anyone who has channelled steps outside of the molten ring" the wave starts (GGG Q&A).
                bool channelled;
                lock (encounter.Channellers) channelled = encounter.Channellers.Contains(player);
                if (channelled) await Release(player, encounter);
                else
                {
                    view.InZone = false;
                    view.LastPreviewXp = 0;
                    if (!view.WeaponLocked)
                    {
                        view.TargetItemId = 0;
                        view.VisualHash = 0;
                        view.ThemeTag = -1;
                    }
                    if (Interlocked.Decrement(ref encounter.InZone) == 0 && encounter.Phase == Phase.Idle)
                    {
                        device.States["in_zone"] = 0;
                        await SendStates(player, [device]);
                    }
                    await Send(player, CrucibleProtocol.ForgeLeaveZone(), "0x02c9 CrucibleRules inZone=0");
                    if (CrucibleNativeBridge.HasClientPlugin(player))
                        await CrucibleNativeBridge.SendXpPreviewAsync(player, 0);
                    await WorldOf(player).RefreshStats();
                }
            }
        }

        if (encounter.Phase == Phase.Channeling && view.Holding)
        {
            bool release = false, stop = false;
            float charge = -1;
            int previewXp = -1;
            var sends = new List<Task>();
            await encounter.Gate.WaitAsync();
            try
            {
                if (encounter.Phase != Phase.Channeling || !view.Holding) return;
                // The end of a click-and-hold, or a channeller who died.
                if (view.Input.TimedOut(Environment.TickCount64)) stop = true;
                else if (player.PlayerLife == 0) release = true;
                else
                {
                    charge = encounter.Charge = Math.Min(1f, encounter.Charge + (float)(dt / FullChargeSeconds));
                    while (encounter.Phase == Phase.Channeling && encounter.Steps < ChargeSteps
                        && encounter.Steps <= (int)(charge * ChargeSteps))
                        await Grow(player, encounter, device, sends);
                    previewXp = ComputePreviewExperience(encounter);
                    // The client's action ends itself at 1.0 (0x141341390).
                    release = charge >= 1f;
                }
            }
            finally { encounter.Gate.Release(); }

            // Sent after the gate: a player's stalled connection must not hold it.
            await Settle(Task.WhenAll(sends));
            if (charge >= 0) await Settle(BroadcastRules(player, CrucibleProtocol.ForgeCharge(charge)));
            if (previewXp >= 0)
            {
                foreach (var member in Members(player))
                {
                    if (!CrucibleNativeBridge.HasClientPlugin(member)) continue;
                    if (!Views.TryGetValue(member, out var mv) || !mv.InZone || mv.LastPreviewXp == previewXp) continue;
                    mv.LastPreviewXp = previewXp;
                    await Settle(CrucibleNativeBridge.SendXpPreviewAsync(member, previewXp));
                }
            }
            if (stop) await Stop(player, view, encounter);
            else if (release) await Release(player, encounter);
        }
        else if (encounter.Phase == Phase.Spawning)
        {
            if (Environment.TickCount64 >= encounter.BreakoutAtMs) await Breakout(player, encounter);
        }
        else if (encounter.Phase == Phase.Active)
        {
            // A kill OnKill did not see (a corpse consumed, a monster gone with its runner).
            bool allDead;
            lock (player.Area.Monsters)
            {
                foreach (uint id in encounter.Monsters.ToArray())
                {
                    bool alive = player.Area.Monsters.TryGetValue(id, out var live);
                    var body = live ?? encounter.Bodies.GetValueOrDefault(id);
                    if (alive && body is { Dead: false, Life: > 0 }) continue;
                    if (body is not null && (body.Dead || body.Life == 0)) encounter.KilledExperience += body.Variety?.ExperienceMultiplier ?? 0;
                    encounter.Monsters.Remove(id);
                    encounter.Bodies.Remove(id);
                }
                allDead = encounter.Monsters.Count == 0;
            }
            if (allDead) await Complete(player, encounter);
        }
    }

    /// <summary>One more step of the channel: a fissure grows outward from the Forge, a pool opens at its end and a
    /// molten monster forms there, held until the release (GGG's reveal video, 1:04). Under the gate: what goes to
    /// the players is collected in <paramref name="sends"/> for the caller to wait for after it.</summary>
    static async Task Grow(Player player, EncounterState encounter, WorldObj device, List<Task> sends)
    {
        int step = encounter.Steps++;
        // The arms take turns (3 and the arm count share no factor).
        int arm = step * 3 % FissureArms, ring = step / FissureArms;
        double angle = arm * (2 * Math.PI / FissureArms);
        (int X, int Y) At(double radius) =>
            (device.X + (int)Math.Round(Math.Cos(angle) * radius), device.Y + (int)Math.Round(Math.Sin(angle) * radius));
        double start = FissureStart + ring * FissureStep;

        // fissure.ot: 1 plays "start" at three times its speed, 2 the channelling loop, 3 "end".
        var grown = encounter.Fissures.Where(f => f.States["crucible_fissure"] == 1).ToList();
        foreach (var f in grown) f.States["crucible_fissure"] = 2;
        var created = new List<WorldObj>(FissurePieces + 1);
        for (int piece = 0; piece < FissurePieces && ring == 0; piece++)
        {
            var at = At(start + piece * FissureStep / FissurePieces);
            created.Add(new WorldObj
            {
                Id = player.Instance.World.TakeObjectId(),
                Type = CrucibleTables.FissureType,
                X = at.X,
                Y = at.Y,
                // The model lies across its facing (seen live).
                Rotation = (float)(angle + Math.PI / 2),
                States = new() { ["crucible_fissure"] = 1, ["channelling"] = 1 },
            });
        }
        encounter.Fissures.AddRange(created);
        var end = player.Layout.Near(At(start + FissureStep));
        var pool = new WorldObj
        {
            Id = player.Instance.World.TakeObjectId(),
            Type = CrucibleTables.MoltenPoolType,
            X = end.X,
            Y = end.Y,
            States = new() { ["crucible_pool"] = 1 },
        };
        encounter.Pools.Add(pool);
        created.Add(pool);
        encounter.AllObjects.AddRange(created);
        foreach (var obj in created)
            sends.Add(CreateObject(player, obj));
        if (grown.Count > 0)
            sends.Add(SendStates(player, grown));

        int tier = SpawnTier(step);
        await Hold(player, encounter, pool, tier, sends);
        // "As you spawn additional monsters, they combine together to create larger and more fearsome foes."
        for (; tier < MaxTier; tier++)
        {
            var same = encounter.Held.Where(h => h.Tier == tier).Take(MergeCount).ToList();
            if (same.Count < MergeCount) break;
            foreach (var merged in same)
            {
                encounter.Held.Remove(merged);
                Remove(player, merged.Id, sends);
                if (!ReferenceEquals(merged.Pool, same[^1].Pool)) merged.Pool.States["crucible_pool"] = 2;
            }
            sends.Add(SendStates(player, [.. same.Take(MergeCount - 1).Select(h => h.Pool)]));
            await Hold(player, encounter, same[^1].Pool, tier + 1, sends);
        }
    }

    /// <summary>Creates a monster of the theme's tier at a pool and holds it: out of the AI and taking no hits.</summary>
    static async Task Hold(Player player, EncounterState encounter, WorldObj pool, int tier, List<Task> sends)
    {
        if (encounter.Theme is not { } theme || CrucibleMonsters.VarietyForTier(theme, tier) is not { } variety) return;
        var rarity = RarityFor(tier, Random.Shared.Next(100));
        // Its damage is fixed when it is created, so it has the charge it formed at.
        int percent = (int)(encounter.Charge * 100);
        var scaling = CrucibleMonsters.ScalingMods(encounter.AreaLevel,
            percent * FullChargeMoreDamage / 100, -percent * FullChargeLessDamageTaken / 100);
        SpawnedMonster? body = null;
        // Held from birth, under the lock that adds it: the AI never has it free (one held a moment later swung, live).
        uint id = await SpawnMonster(player, variety, (byte)encounter.AreaLevel, rarity,
            pool.X, pool.Y, unrisen: false, alone: false, extraMods: scaling, owned: (_, born) =>
            {
                (born.BusyUntil, born.Aggro, born.EntranceGrace) = (double.PositiveInfinity, false, true);
                body = born;
            });
        if (id == 0 || body is null) return;

        ushort buff = 0;
        if (CrucibleTables.Current.FrozenBuff is ushort frozen)
        {
            buff = player.NextBuff++;
            sends.Add(SendWorldRecord(player, id,
                InstanceEntities.AddBuff(id, buff, frozen, visual: CrucibleTables.Current.StasisVisuals[(int)body.Rarity]),
                $"0x01c1 monster 0x{id:x} crucible_frozen (tier {tier})"));
        }
        lock (player.Area.Monsters) encounter.Held.Add(new(id, tier, pool, body, buff));
    }

    /// <summary>Takes a held monster out of the area without a death: it merged into a bigger one.</summary>
    static void Remove(Player player, uint id, List<Task> sends)
    {
        lock (player.Area.Monsters)
        {
            if (player.Area.Monsters.Remove(id, out var body)) { body.Dead = true; body.Life = 0; ++body.ActionGeneration; }
            player.Instance.World.MonsterOrigins.TryRemove(id, out _);
        }
        sends.Add(SendWorldRemoval(player, id, $"[crucible] held monster 0x{id:x} merged"));
    }

    /// <summary>A release, a channeller leaving the ring, or full charge: the channel ends for everyone and the
    /// monsters break out after <see cref="BreakoutDelayMs"/>.</summary>
    static async Task Release(Player player, EncounterState encounter)
    {
        if (encounter.Device is not { } device) return;
        var sends = new List<Task>();
        var ended = new List<(Player Member, PlayerView View, bool Held, bool InZone)>();
        await encounter.Gate.WaitAsync();
        try
        {
            if (encounter.Phase != Phase.Channeling) return;
            // The shortest channel still forms its first monster.
            if (encounter.Steps == 0) await Grow(player, encounter, device, sends);
            encounter.Phase = Phase.Spawning;
            encounter.BreakoutAtMs = Environment.TickCount64 + BreakoutDelayMs;
            encounter.InZone = 0;
            device.States["channelling"] = 0;
            device.States["activated"] = 1;
            foreach (var f in encounter.Fissures) { f.States["channelling"] = 0; f.States["crucible_fissure"] = 3; }
            // Everyone's state first: a send that fails must leave nobody holding.
            foreach (var member in Members(player))
                if (Views.TryGetValue(member, out var view) && (view.Holding || view.InZone))
                {
                    ended.Add((member, view, view.Holding, view.InZone));
                    (view.Holding, view.InZone) = (false, false);
                }
        }
        finally { encounter.Gate.Release(); }

        sends.AddRange(ended.Select(async end =>
        {
            if (end.Held) await EndChannel(end.Member, end.View);
            if (!end.InZone) return;
            // The popup goes as the fight starts, and with in_crucible_zone the channel skill.
            await Send(end.Member, CrucibleProtocol.ForgeLeaveZone(), "0x02c9 CrucibleRules inZone=0");
            await WorldOf(end.Member).RefreshStats();
        }));
        await Settle(Task.WhenAll(sends));
        await Settle(SendStates(player, [device, .. encounter.Fissures]));
        await Settle(BroadcastRules(player, CrucibleProtocol.ForgeChannelling(false), "0x02c9 CrucibleRules channelling=0"));
        await Settle(BroadcastRules(player, CrucibleProtocol.ForgeState(2), "0x02c9 CrucibleRules state=2 (combat)"));

        Console.WriteLine($"[crucible] {CharacterName(player)} released Forge at charge {encounter.Charge:0.00} (theme={encounter.Theme?.Tag}): " +
            $"{encounter.Held.Count} monsters, tiers {string.Join(",", encounter.Held.Select(h => h.Tier).Order())}");
    }

    /// <summary>The held monsters break out: the buff goes, <c>broken_out = 1</c> puts the crystals of their
    /// <c>crystal_size</c> on them (<c>CrucibleMonsterBase.ot</c>), and they fight.</summary>
    static async Task Breakout(Player player, EncounterState encounter)
    {
        var sends = new List<Task>();
        await encounter.Gate.WaitAsync();
        try
        {
            if (encounter.Phase != Phase.Spawning) return;
            lock (player.Area.Monsters)
            {
                double now = AreaTime(player);
                foreach (var held in encounter.Held)
                {
                    // crystals_0..3 are the small to large crystal packs of the theme's base type: ours by tier.
                    held.Body.States = held.Body.States?.Set("crystal_size", Math.Min(3, (held.Tier - 1) / TiersPerCrystalSize)).Set("broken_out", 1);
                    (held.Body.BusyUntil, held.Body.Aggro, held.Body.EntranceGrace) = (now, true, false);
                    encounter.Monsters.Add(held.Id);
                    encounter.Bodies[held.Id] = held.Body;
                    RecordRelease(player.Instance, held.Id, encounter.Charge);
                }
            }
            foreach (var held in encounter.Held)
            {
                var records = new List<byte[]>(2);
                if (held.FrozenBuff != 0) records.Add(InstanceEntities.RemoveBuff(held.Id, held.FrozenBuff));
                int machine = held.Body.Variety?.ComponentsOrBase.ToList().IndexOf("StateMachine") ?? -1;
                if (machine >= 0 && held.Body.States is { } states)
                    records.Add(InstanceEntities.StateMachineUpdate(held.Id, (byte)machine, states));
                if (records.Count > 0)
                    sends.Add(SendWorldRecords(player, held.Id, () => [.. records]));
            }
            encounter.Held.Clear();
            foreach (var pool in encounter.Pools) pool.States["crucible_pool"] = 2;
            encounter.Phase = Phase.Active;
        }
        finally { encounter.Gate.Release(); }
        await Task.WhenAll(sends);
        await SendStates(player, encounter.Pools);
    }

    /// <summary>Tracks encounter monster kills synchronously inside <see cref="GameEvents.Kill"/>.</summary>
    public static void OnKill(KillContext kill)
    {
        var player = kill.Player;
        var body = kill.Monster;
        if (body.ObjectId != 0 && player.Instance is { } instance
            && kill.VarietyId.StartsWith(CrucibleDrops.CrucibleMonsterPrefix, StringComparison.Ordinal)
            && instance.ContentState.TryRemove($"crucible.drop.{body.ObjectId}", out var charge))
            RecordKill(instance, body.ObjectId, new(body, body.Rarity, body.Level, charge == "full" ? 1f : 0f));

        if (!HasForge(player, out var encounter) || encounter.Phase != Phase.Active) return;
        bool finished;
        lock (player.Area.Monsters)
        {
            uint id = encounter.Monsters.FirstOrDefault(mid =>
                (encounter.Bodies.TryGetValue(mid, out var b) && ReferenceEquals(b, kill.Monster))
                || (player.Area.Monsters.TryGetValue(mid, out var m) && ReferenceEquals(m, kill.Monster)));
            if (id == 0) return;
            encounter.Monsters.Remove(id);
            encounter.Bodies.Remove(id);
            // "Larger and more fearsome foes that grant even more experience" (GGG's reveal video, 1:13).
            encounter.KilledExperience += kill.Monster.Variety?.ExperienceMultiplier ?? 0;
            finished = encounter.Monsters.Count == 0;
        }
        if (finished)
            kill.Later(() => Complete(player, encounter));
    }

    /// <summary>A channeller who leaves the area gets no experience; one who was channelling ends the channel for those
    /// who stay.</summary>
    public static async Task OnPlayerLeaving(Player player)
    {
        CrucibleNativeBridge.Remove(player);
        if (!Views.TryGetValue(player, out var view)) return;
        Views.Remove(player);
        if (player.Instance is null || !Instances.TryGetValue(player.Instance, out var encounter)) return;
        lock (encounter.Channellers) encounter.Channellers.Remove(player);
        if (encounter.Phase is not (Phase.Idle or Phase.Channeling)) return;
        if (view.InZone) Interlocked.Decrement(ref encounter.InZone);
        // Released by one who stays: the one leaving can no longer form the channel's first monster.
        if (view.Holding && Members(player).FirstOrDefault(m => !ReferenceEquals(m, player)) is { } other) await Release(other, encounter);
    }

    /// <summary>Every monster is dead: each channeller's target item gets the experience ("only on completion", GGG
    /// Q&amp;A), and the tree engine reveals the tree and allocates what the new total reaches.</summary>
    static async Task Complete(Player player, EncounterState encounter)
    {
        Player[] channellers;
        uint experience;
        await encounter.Gate.WaitAsync();
        try
        {
            if (encounter.Phase != Phase.Active) return;
            encounter.Phase = Phase.Completed;
            experience = (uint)Math.Round(CrucibleTables.Current.BalanceFor(encounter.AreaLevel).Bar1
                * (encounter.KilledExperience / XpReferenceSum) * ExperienceMultiplier);
            lock (encounter.Channellers)
            {
                channellers = [.. encounter.Channellers];
                encounter.Channellers.Clear();
            }
            if (encounter.Device is { } device)
            {
                device.States["activated"] = 2;
                device.States["channelling"] = 0;
                device.States["in_zone"] = 0;
            }
        }
        finally { encounter.Gate.Release(); }

        if (encounter.Device is { } forge) await Settle(SendStates(player, [forge]));
        await Settle(BroadcastRules(player, CrucibleProtocol.ForgeState(3), "0x02c9 CrucibleRules state=3 (complete)"));

        foreach (var channeller in channellers)
        {
            if (channeller.Closed || channeller.LeavingArea || !ReferenceEquals(channeller.Instance, player.Instance)
                || !Views.TryGetValue(channeller, out var view)) continue;
            var items = ItemsOf(channeller);
            var catalog = ItemsFor(channeller);
            bool hardMode = LeagueFor(channeller).HardMode;
            byte itemRow = view.TargetRow;
            uint itemId = view.TargetItemId;
            if (experience == 0 || items.Items(itemRow).FirstOrDefault(i => i.Id == itemId) is not { } found
                || catalog.ByHash(found.Item.TypeHash) is not { } type) continue;

            // On the item as it is now: this does not run on the channeller's own loop.
            bool revealedNow = false;
            int newlyAllocated = 0;
            if (items.Change(itemRow, itemId, current => CrucibleTreeEngine.AwardExperience(current, type, catalog.Mods,
                    experience, Random.Shared, out revealedNow, out newlyAllocated, hardMode)) is not { } updated) continue;
            await Settle(Send(channeller,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(itemRow), items.NextRevision(itemRow), [itemId], [updated]),
                $"0x00bf inventory {PlayerInventories.InventoryId(itemRow)}: Crucible Forge +{experience} XP on {type.Name}"));

            // 3.21 op 7 completion visuals: native MiscAnimated effect on the player (vanilla + LECE) and inventory highlight (LECE).
            bool leveledUp = revealedNow || newlyAllocated > 0;
            ushort? animRow = leveledUp ? CrucibleTables.Current.CompleteLevelUpAnimated : CrucibleTables.Current.CompleteXpAnimated;
            if (animRow is ushort anim)
            {
                await Settle(BroadcastRules(player,
                    InstanceEntities.MiscObjectSpawn(anim, miscAnimated: true, entityId: channeller.Id),
                    $"0x01ca Crucible completion effect (levelUp={leveledUp})"));
            }
            if (leveledUp && CrucibleNativeBridge.HasClientPlugin(channeller))
                await Settle(CrucibleNativeBridge.SendCompletedAsync(channeller, PlayerInventories.InventoryId(itemRow), itemId));

            Console.WriteLine($"[crucible] {CharacterName(channeller)} completed Forge: +{experience} XP on {type.Name} " +
                $"(killed {encounter.KilledExperience}, revealed={revealedNow}, allocated={newlyAllocated})");
        }

        // The channel skill goes with the completed Forge, and the items' new skills count.
        foreach (var member in Members(player))
        {
            member.MarkStatsDirty(StatInput.Items);
            await Settle(WorldOf(member).RefreshStats());
        }
    }
}
