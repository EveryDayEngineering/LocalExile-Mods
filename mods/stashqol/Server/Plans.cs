using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LocalExile.Mods.StashQol;

internal sealed record PobPlan(ushort[] Nodes, Dictionary<ushort, ushort> Masteries, int? ClassId,
    int? AscendClassId, bool AutoApply, int ManualNodes = 0);

internal sealed partial class StashQolEngine
{
    private const string AffinityKey = "stashqol.affinities.v1";
    private static string PlanKey(Player player) => player.Character.Id is Guid id
        ? $"stashqol.plan.{id:N}" : throw new Refusal("Character unavailable.");

    private static PobPlan? Plan(Player player) =>
        Program.WorldOf(player).CharacterData.Get(PlanKey(player)) is string saved
            ? JsonSerializer.Deserialize(saved, QolJson.Default.PobPlan) : null;

    private static void SavePlan(Player player, PobPlan plan)
    {
        string saved = JsonSerializer.Serialize(plan, QolJson.Default.PobPlan);
        Require(Program.WorldOf(player).CharacterData.Change(PlanKey(player), _ => saved), "Could not save the passive plan.");
    }

    private IReadOnlyList<CustomAffinityRouteRule> ReadRoutes(string? value) => value is null
        ? settings.CustomAffinityRoutes ?? []
        : JsonSerializer.Deserialize(value, QolJson.Default.CustomAffinityRouteRuleArray) ?? [];

    public IReadOnlyList<CustomAffinityRouteRule> Routes(Player player) =>
        ReadRoutes(Program.WorldOf(player).AccountData.Get(AffinityKey));

    public void EditRoutes(Player player, string? pattern, ushort? tab)
    {
        Require(Program.WorldOf(player).AccountData.Change(AffinityKey, value =>
        {
            var routes = ReadRoutes(value).ToList();
            if (pattern is null) routes.Clear();
            else
            {
                var name = CustomAffinityMatcher.NormalizePattern(pattern);
                Require(name.Length is > 0 and <= 256, "Invalid affinity pattern.");
                routes.RemoveAll(r => r.Pattern.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (tab.HasValue) routes.Add(new(name, tab.Value));
            }
            return JsonSerializer.Serialize(routes.ToArray(), QolJson.Default.CustomAffinityRouteRuleArray);
        }), "Could not save affinity routes.");
    }

    public CustomAffinitySyncNotification Sync(Player player)
    {
        var plan = Plan(player);
        var routes = Routes(player);
        var classes = Game.ItemsFor(player).All.Where(t => t.ClassRow >= 0 && routes.Count > 0)
            .DistinctBy(t => t.ClassRow).ToDictionary(t => (uint)(t.ClassRow + 1), t => t.Class);
        return new(routes, classes, settings.MaxRegexRolls, settings.VendorAllRequiresConfirmation,
            settings.BulkUseMaxActions, settings.PobAutoApplyOnLevelUp, settings.UpgradeCorruptedMaps,
            plan?.Nodes.Length ?? 0, settings.PobAutoApplyOnLevelUp && (plan?.AutoApply ?? true));
    }

    public string Toggle(Player player, bool enabled)
    {
        Require(!enabled || settings.PobAutoApplyOnLevelUp, "Auto-apply is disabled by the server.");
        var plan = Plan(player) ?? throw new Refusal("Import a plan first.");
        SavePlan(player, plan with { AutoApply = enabled });
        return enabled ? "Auto-apply enabled." : "Auto-apply disabled.";
    }

    public static string ClearPlan(Player player, PobClearPlanRequest request)
    {
        Require(request.Confirmed, "Confirm clearing the passive plan.");
        Require(Program.WorldOf(player).CharacterData.Remove(PlanKey(player)), "No saved plan.");
        return "Passive plan cleared. Allocated points are unchanged.";
    }

    public async Task<string> Import(Player player, PobImportRequest request)
    {
        var plan = ParsePlan(request.Payload, settings.PobAutoApplyOnLevelUp && request.AutoApplyOnLevelUp);
        ValidateClass(player, plan);
        Require(plan.Nodes.Any(n => Game.PassivesFor(player).Find(n) is { IsStart: false }), "No known passive nodes.");
        SavePlan(player, plan);
        return request.ApplyImmediately ? await Apply(player, plan) : $"Saved {plan.Nodes.Length} planned nodes.";
    }

    public async Task<string?> LevelUp(Player player, int previous, int current)
    {
        if (current <= previous || !settings.PobAutoApplyOnLevelUp || Plan(player) is not { AutoApply: true } plan)
            return null;
        return await Apply(player, plan);
    }

    private static byte ValidateClass(Player player, PobPlan plan)
    {
        byte baseClass = (byte)Game.SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
        Require(plan.ClassId is null || plan.ClassId == baseClass, "This plan belongs to another class.");
        var selection = player.Character.MainAscendancy.Selection;
        if (plan.AscendClassId is > 0)
        {
            Require(Game.Ascendancies.Choices(baseClass).Any(d => d.ClassNo == plan.AscendClassId &&
                (selection is null || AscendancyCatalog.SameChoice(selection, d.Identity))),
                "This plan belongs to another ascendancy.");
        }
        return baseClass;
    }

    private async Task<string> Apply(Player player, PobPlan plan)
    {
        var character = player.Character;
        byte baseClass = ValidateClass(player, plan);
        var tree = Game.PassivesFor(player);
        var remaining = plan.Nodes.Where(n => tree.Find(n)?.IsStart != true && !character.Passives.Contains(n)
            && !character.MainAscendancy.Allocated.Contains(n) && !character.DescendancyNodes.Contains(n)).ToList();
        var refused = new HashSet<ushort>();
        string? error = null;
        int done = 0;
        while (remaining.Count > 0 && !stopping.IsCancellationRequested && !player.Closed && !player.LeavingArea)
        {
            var asc = character.MainAscendancy;
            var family = asc.Selection?.Family ?? AscendancyFamily.Normal;
            var frontier = Game.OrdinaryPassives.Frontier(baseClass, family, character.Passives).ToHashSet();
            int budget = GameServer.Core.World.Progression.PassivePoints(player.Pools.Level) +
                character.ExtraPassivePoints + Game.QuestPassivePoints(player) + tree.PointsGranted(character.Passives)
                + Game.AscendancyOrdinaryPoints(player) - character.Passives.Count - character.ClusterPassives.Count;
            bool advanced = false;
            foreach (ushort id in remaining)
            {
                if (refused.Contains(id) || tree.Find(id) is not { } node) continue;
                ushort? mastery = null;
                if (node.IsAscendancy)
                {
                    if (asc.Selection is null || node.DescendancyKey != 0) continue;
                    try { Game.AscendancyRules.Allocate(baseClass, asc, [id]); }
                    catch (AscendancyRuleException) { continue; }
                }
                else
                {
                    if (budget <= 0) continue;
                    if (node.IsMastery)
                    {
                        if (!plan.Masteries.TryGetValue(id, out ushort effect)) continue;
                        mastery = effect;
                        try { Game.ValidateOrdinaryPassives(player, character.Passives.Append(id), asc); }
                        catch (AscendancyRuleException) { continue; }
                    }
                    else if (!frontier.Contains(id)) continue;
                }
                string? reason = await Program.WorldOf(player).AllocatePassivesAsync([id], mastery, "Stash QoL plan");
                if (reason is not null)
                {
                    error ??= reason;
                    refused.Add(id);
                    continue;
                }
                remaining.Remove(id);
                done++;
                advanced = true;
                break;
            }
            if (!advanced) break;
        }
        string manual = plan.ManualNodes > 0 ? $" {plan.ManualNodes} cluster nodes need manual allocation." : "";
        if (remaining.Count == 0) return $"Allocated {done} nodes." + (manual.Length == 0 ? " Plan complete." : manual);
        string detail = error ?? "Check points, paths and ascendancy.";
        return $"Allocated {done}. {remaining.Count} pending ({string.Join(", ", remaining.Take(3))}). {detail}" + manual;
    }

    internal static PobPlan ParsePlan(string payload, bool autoApply)
    {
        Require(!string.IsNullOrWhiteSpace(payload) && payload.Length <= StashQolProtocol.MaxPobCharacters,
            "Enter a PoB code, XML or a node list (up to 1 MiB).");
        string input = payload.Trim();
        int? cls = null, asc = null;
        var masteries = new Dictionary<ushort, ushort>();
        try
        {
            if (!input.StartsWith('<') && input.Any(char.IsLetter))
            {
                var code = input.Replace('-', '+').Replace('_', '/');
                using var source = new MemoryStream(Convert.FromBase64String(code.PadRight((code.Length + 3) / 4 * 4, '=')));
                using var zlib = new ZLibStream(source, CompressionMode.Decompress);
                using var output = new MemoryStream();
                byte[] buffer = new byte[8192];
                int count;
                while ((count = zlib.Read(buffer)) > 0)
                {
                    Require(output.Length + count <= 4 * 1024 * 1024, "PoB export is too large.");
                    output.Write(buffer, 0, count);
                }
                input = Encoding.UTF8.GetString(output.ToArray()).Trim();
            }
            if (input.StartsWith('<'))
            {
                using var reader = XmlReader.Create(new StringReader(input), new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 4 * 1024 * 1024 });
                var doc = XDocument.Load(reader);
                var tree = doc.Descendants("Tree").FirstOrDefault();
                int active = (int?)tree?.Attribute("activeSpec") ?? 1;
                var specs = (tree?.Elements("Spec") ?? doc.Descendants("Spec")).ToList();
                Require(active >= 1 && active <= specs.Count, "Invalid active PoB tree.");
                var spec = specs[active - 1];
                cls = (int?)spec.Attribute("classId");
                asc = (int?)spec.Attribute("ascendClassId");
                Require((cls is null or >= 0 and <= 6) && (asc is null or >= 0 and <= 3), "Invalid class or ascendancy.");
                input = (string?)spec.Attribute("nodes") ?? "";
                string effects = (string?)spec.Attribute("masteryEffects") ?? "";
                foreach (Match match in Regex.Matches(effects, @"\{(\d+),\s*(\d+)\}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
                    masteries.Add(ushort.Parse(match.Groups[1].Value), ushort.Parse(match.Groups[2].Value));
            }
            var nodes = new HashSet<ushort>();
            var manual = new HashSet<uint>();
            foreach (string token in input.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = token.Split(':');
                Require(uint.TryParse(parts[0], out uint raw) && raw > 0 && parts.Length <= 2, "Invalid passive node.");
                if (raw > ushort.MaxValue)
                {
                    manual.Add(raw); // Synthetic PoB cluster ids cannot be sent as ordinary passive ids.
                    continue;
                }
                nodes.Add((ushort)raw);
                if (parts.Length == 2) masteries.Add((ushort)raw, ushort.Parse(parts[1]));
            }
            Require(nodes.Count > 0 && nodes.Count + manual.Count <= 1024, "Expected 1 to 1024 passive nodes.");
            return new([.. nodes], masteries, cls, asc, autoApply, manual.Count);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException or ArgumentException
            or FormatException or OverflowException or RegexMatchTimeoutException)
        {
            throw new Refusal("Invalid PoB code, XML or mastery selection.");
        }
    }
}
