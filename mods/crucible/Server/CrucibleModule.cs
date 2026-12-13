using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Crucible;

/// <summary>
/// Crucible league (3.21): in-zone Crucible Forges, Weapon Passive Trees on weapons and shields,
/// Magmatic Ore, Igneous/Crystalline Geodes → Primeval/Primordial Remnants, and the Forge of the Titans.
/// </summary>
public sealed class CrucibleModule : IModule
{
    sealed record Choices(double ExperienceMultiplier, double GeodeDropRate);

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    // AreaObjectRecords replays shared objects to later arrivals. Remove the retained creates and
    // each player's collision blockers on the area frame, including when disabled from another thread.
    internal static void RemoveObjects(InstanceState instance, IEnumerable<uint> ids, Action<GameArea>? cleanup = null)
    {
        if (instance.World.Frames.Area is not { } world) return;
        void Remove(GameArea current)
        {
            var members = instance.World.Frames.Players();
            foreach (uint id in ids)
            {
                foreach (var member in members) member.RemoveBlocker(id);
                current.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
            }
            cleanup?.Invoke(current);
        }
        if (world.Driven && !world.Owned) world.Defer(Remove);
        else Remove(world);
    }

    public void Load(IModuleContext module)
    {
        var choices = module.Settings<Choices>();
        string id = module.Manifest.Id;
        module.Log($"Crucible loaded (XP ×{choices.ExperienceMultiplier:0.##}, geode drop rate ×{choices.GeodeDropRate:0.##})");

        module.Lifetime.Own(new Cleanup(() =>
        {
            CrucibleNativeBridge.Clear();
            CrucibleForgeOfTheTitans.Clear();
            CrucibleEncounter.Clear();
            CrucibleRemnants.Clear();
            CrucibleTreeStorage.Clear();
            CrucibleTables.Clear();
            CrucibleMonsters.Clear();
        }));
        (CrucibleEncounter.ExperienceMultiplier, CrucibleDrops.GeodeDropRate) = (choices.ExperienceMultiplier, choices.GeodeDropRate);

        // 1. Generic item hooks (#1718): bit-7 Mods wire record, allocated hidden mods, and granted passives.
        GameEvents.ItemModsWire.Add(id, CrucibleTreeStorage.ResolveWire);
        GameEvents.ItemExtraMods.Add(id, CrucibleTreeStorage.ResolveExtraMods);
        GameEvents.GrantedPassives.Add(id, CrucibleTreeStorage.CollectGrantedPassives);

        // 2. Register CrucibleLifeScalingPerLevel monster life scaling and the Forge's damage stats.
        module.Lifetime.Own(MonsterModEffects.HandOverMore([CrucibleTables.LevelMoreLifeStat],
            [CrucibleTables.MonsterMoreDamageStat], [CrucibleTables.MonsterDamageTakenStat]));

        // 3. Inject map_crucible_league (1-based stat 17912) so ExtraTerrainFeatures rolls "Crucible" rooms.
        InstanceEvents.AreaStats.Add(id, _ => new Dictionary<uint, int> { [CrucibleTables.LeagueStat] = 1 });

        // 4. Map Device: attach Remnant Domain 33 mods onto Forge of the Titans openings, handle 3.29 scarab-slot
        // activations without consuming any companion map, and provide /crucible open | device commands.
        GameEvents.MapOpening.Add(id, CrucibleRemnants.OnMapOpening);
        GameEvents.InventoryChanged.Add(id, CrucibleRemnants.OnInventoryChanged);
        GameEvents.Command(id, "crucible",
            "/crucible open | device (open Forge of the Titans from a Primeval/Primordial Remnant, or open the classic Map Device)",
            async (player, args) =>
            {
                string sub = args.Length == 1 ? args[0].ToLowerInvariant() : "";
                switch (sub)
                {
                    case "open":
                    case "remnant":
                        await CrucibleRemnants.TryOpenFromCommand(player);
                        break;
                    case "device":
                        await CrucibleRemnants.TryOpenClassicDevice(player);
                        break;
                    default:
                        await PlayerOf(player).Tell("Usage: /crucible open (opens Forge of the Titans from a Primeval/Primordial Remnant in the Map Device or inventory) | /crucible device (opens the classic 6-slot Map Device window).");
                        break;
                }
            });

        // 5. Right-click Geode -> Primeval/Primordial Remnant (C→S 0x58).
        GameEvents.ItemUse.Add(id, CrucibleRemnants.TryOpenGeode);

        // 6. Magmatic Ore currency application & Hinekora's Lock foresight (CurrencyUse) + Ancient Orb preservation (CurrencyCrafted).
        GameEvents.CurrencyUse.Add(id, CrucibleItemActions.OnCurrencyUse);
        GameEvents.CurrencyCrafted.Add(id, CrucibleItemActions.OnCurrencyCrafted);

        // 7. Crucible SellBonus vendor rewards (alongside normal vendor sale rewards).
        GameEvents.VendorRecipe.Add(id, CrucibleItemActions.OnVendorRecipe);

        // 8. C→S 0x0116 Orb of Scouring unallocation of deepest allocated weapon passive node.
        GameEvents.Packet(CrucibleProtocol.WeaponPassiveUnallocateId).Add(id, CrucibleItemActions.HandleUnallocate);

        // 9. Forge of the Titans: Combining Bench (0x299 -> 0x29a) and Antique/Scouring Furnace (0x29b -> 0x29c).
        GameEvents.Packet(CrucibleProtocol.CombineRequestId).Add(id, CrucibleForgeOfTheTitans.HandleCombine);
        GameEvents.Packet(CrucibleProtocol.FurnaceCraftRequestId).Add(id, CrucibleForgeOfTheTitans.HandleFurnaceCraft);

        // 10. In-zone Crucible Forge: native CrucibleChannel skill (0x1f29) + Forge stats & proximity/waves.
        GameEvents.Stats.Add(id, CrucibleEncounter.OnStats);
        GameEvents.GrantedSkills.Add(id, CrucibleEncounter.GrantedSkills);
        GameEvents.SkillBarBuilding.Add(id, CrucibleEncounter.OnSkillBarBuilding);
        GameEvents.Packet(InstanceProtocol.UseSkillAtLocationId).Add(id, (player, bytes) =>
        {
            var use = InstanceProtocol.ReadUseSkillAtLocation(bytes.AsSpan());
            return CrucibleEncounter.HandleChannelSkill(player, use.SkillId, use.Slot, use.Flags);
        });
        GameEvents.Packet(InstanceTransfer.UseSkillOnObjectId).Add(id, (player, bytes) =>
        {
            var use = InstanceTransfer.ReadUseSkillOnObject(bytes.AsSpan());
            return CrucibleEncounter.HandleChannelSkill(player, use.SkillId, use.Sequence, use.Flags);
        });
        // A channeller's aim updates (C→S 0x0197 / 0x0198) are taken while they hold.
        Task<bool> Holding(Player player, byte[] _) => Task.FromResult(CrucibleEncounter.IsHolding(player));
        GameEvents.Packet(InstanceProtocol.ChannelUpdateId).Add(id, Holding);
        GameEvents.Packet(InstanceProtocol.ChannelUpdateAltId).Add(id, Holding);
        GameEvents.Packet(InstanceProtocol.ChannelEndId).Add(id, (player, _) =>
            CrucibleEncounter.HandleChannelEnd(player));
        // Lockstep equivalents (0x018e/0x018f start, 0x0195/0x0196 release) for local/auto-lockstep clients.
        Task<bool> LockstepChannel(Player player, ushort opcode, ushort skillId, ushort flags)
        {
            // Another skill goes on to the game; the encounter only ends a hold on it.
            if (skillId != CrucibleProtocol.CrucibleChannelSkillHash) return CrucibleEncounter.HandleChannelSkill(player, skillId, 0, flags);
            player.Connection.NotePacket(player.Connection.Remote, opcode);
            // A held popup click repeats the start every frame: only a new channel takes a sequence.
            if (!CrucibleEncounter.IsHolding(player)) player.LockstepSequence = (ushort)((player.LockstepSequence + 1) & 0x7fff);
            return CrucibleEncounter.HandleChannelSkill(player, skillId, (ushort)(player.LockstepSequence | 0x8000), flags);
        }
        GameEvents.Packet(InstanceProtocol.LockstepMoveStartId).Add(id, (player, bytes) =>
        {
            var click = InstanceProtocol.ReadLockstepMoveStart(bytes);
            return LockstepChannel(player, InstanceProtocol.LockstepMoveStartId, click.SkillId, click.Flags);
        });
        GameEvents.Packet(InstanceProtocol.LockstepUseOnObjectId).Add(id, (player, bytes) =>
        {
            var use = InstanceProtocol.ReadLockstepUseOnObject(bytes);
            return LockstepChannel(player, InstanceProtocol.LockstepUseOnObjectId, use.SkillId, use.Flags);
        });
        // The releases are only watched: 0x0192 and 0x0195 are also those of a Move held since before the channel, so
        // the game still gets them.
        GameEvents.Packet(InstanceProtocol.LockstepMoveStopId).Add(id, async (player, _) =>
        {
            await CrucibleEncounter.HandleChannelEnd(player);
            return false;
        });
        GameEvents.Packet(InstanceProtocol.LockstepSkillStopId).Add(id, async (player, bytes) =>
        {
            if (InstanceProtocol.ReadLockstepSkillStop(bytes) == CrucibleProtocol.CrucibleChannelSkillHash)
                await CrucibleEncounter.HandleChannelEnd(player);
            return false;
        });

        // The pick in the Forge popup, from a client changed to send it (C→S 0x02ca for CrucibleRules).
        GameEvents.RulesetAction(CrucibleProtocol.CrucibleRulesetRow).Add(id, CrucibleEncounter.HandleRulesetAction);
        // Optional LECE HostRuleset (0xA0) bridge for native Forge popup restoration (graceful fallback on vanilla clients).
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, CrucibleEncounter.HandleHostRulesetPacket);

        // 11. Area generation, per-player entry, world object interaction, ticks, kills and leaving.
        // The client looks up CrucibleRules when creating the Forge popup, so include it in the area header.
        GameEvents.AreaRuleset.Add(id, player => CrucibleEncounter.HasForgeInLayout(player)
            ? (CrucibleProtocol.CrucibleRulesetRow, null) : null);
        GameEvents.AreaGenerated.Add(id, async player =>
        {
            await CrucibleForgeOfTheTitans.OnAreaGenerated(player);
            await CrucibleEncounter.OnAreaGenerated(player);
        });
        var returning = new System.Runtime.CompilerServices.ConditionalWeakTable<Player, object>();
        foreach (var present in InGame.Keys)
            if (!present.Closed && !present.LeavingArea && present.Connection.PlayerSent)
                returning.Add(present, new object());
        async Task Enter(Player player)
        {
            returning.Remove(player);
            await CrucibleForgeOfTheTitans.OnPlayerEntered(player);
            await CrucibleEncounter.OnPlayerEntered(player);
        }
        GameEvents.PlayerEntered.Add(id, Enter);

        GameEvents.ObjectUse.Add(id, CrucibleForgeOfTheTitans.UseObject);
        GameEvents.AreaTick.Add(id, start =>
        {
            bool forge = CrucibleTables.IsForgeArea(start.Layout.Id);
            if (!forge && !CrucibleEncounter.HasForgeInLayout(start)) return null;
            // Reload rebinds area ticks, without repeating PlayerEntered for the current players.
            bool resume = returning.Remove(start);
            if (!resume) return forge ? null : CrucibleEncounter.Tick;
            return (player, dt) =>
            {
                if (resume)
                {
                    resume = false;
                    return module.Lifetime.IsActive ? Enter(player) : Task.CompletedTask;
                }
                return forge ? Task.CompletedTask : CrucibleEncounter.Tick(player, dt);
            };
        });
        GameEvents.Kill.Add(id, kill =>
        {
            CrucibleEncounter.OnKill(kill);
            CrucibleForgeOfTheTitans.OnKill(kill);
        });
        // 12. Crucible's own drops in the kill's loot: geodes, Crucible uniques and the Remnant's drop modifiers.
        GameEvents.Drops.Add(id, CrucibleDrops.Drops);
        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            CrucibleForgeOfTheTitans.OnPlayerLeaving(player);
            return CrucibleEncounter.OnPlayerLeaving(player);
        });
    }
}
