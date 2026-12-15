using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>
/// Highlights dropped unique items missing from the player's Unique Stash Tab (or optionally all stash tabs and
/// character inventory) using native ground beam effects, invisible minimap icon markers, and chat alerts.
/// All three notifications are independently configurable and leave item data and loot filters untouched.
/// </summary>
public sealed class UniqueTrackerMod : IMod, IDisposable
{
    sealed record BeamSettings(bool Enabled, string Color);
    sealed record MinimapIconSettings(bool Enabled, string Color, string Shape, string Size);
    sealed record ChatSettings(bool Enabled, bool RevealName);
    sealed record CollectionSettings(bool CheckAllStashTabs, bool CheckInventory);
    sealed record Choices(string Language, BeamSettings Beam, MinimapIconSettings MinimapIcon, ChatSettings Chat, CollectionSettings Collection);

    // Minimal invisible, non-blocking, non-targetable object with components ["Positioned", "BaseEvents", "MinimapIcon"].
    const string MarkerTypePath = "Metadata/Terrain/Leagues/Necropolis/Objects/NecropolisCorpseMarker";
    const byte MarkerMinimapComponentIndex = 2;
    const double PreviewDurationSeconds = 8.0;

    static readonly byte[] CarriedInventories =
    [
        PlayerInventories.MainInventory,
        PlayerInventories.ExpandedInventory,
        PlayerInventories.Cursor,
    ];

    sealed class Marker(uint itemId, uint? beamId, uint? iconId, double? expiresAt = null, WeakReference<Player>? only = null)
    {
        public uint ItemId => itemId;
        public uint? BeamId => beamId;
        public uint? IconId => iconId;
        public double? ExpiresAt => expiresAt;
        public WeakReference<Player>? Only => only;
    }

    sealed class Watch(InstanceState instance, GameArea area)
    {
        public readonly WeakReference<InstanceState> Instance = new(instance);
        public readonly WeakReference<GameArea> Area = new(area);
        public uint Next;
        public bool Started;
        public readonly List<Marker> Active = [];
    }

    readonly ConditionalWeakTable<InstanceGround, Watch> _watches = new();
    Choices _choices = new(
        "auto",
        new(true, "Cyan"),
        new(true, "Cyan", "Star", "Large"),
        new(true, true),
        new(false, false));

    Dictionary<string, string> _dropEffects = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, ushort> _minimapIcons = new(StringComparer.OrdinalIgnoreCase);
    UniqueStashLayout _layout = new();
    bool _autoChinese;

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _choices = mod.Settings<Choices>();
        LoadClientTables();
        _autoChinese = DetectChineseEnvironment();
        mod.Log($"loaded (beam={(_choices.Beam.Enabled ? _choices.Beam.Color : "off")}, " +
            $"icon={(_choices.MinimapIcon.Enabled ? $"{_choices.MinimapIcon.Size} {_choices.MinimapIcon.Color} {_choices.MinimapIcon.Shape}" : "off")}, " +
            $"chat={(_choices.Chat.Enabled ? (_choices.Chat.RevealName ? "name" : "base") : "off")}, " +
            $"scope={(_choices.Collection.CheckAllStashTabs ? "all-stash" : "unique-tab")}" +
            $"{(_choices.Collection.CheckInventory ? "+inv" : "")}, lang={(_choices.Language == "auto" ? (_autoChinese ? "auto:zh" : "auto:en") : _choices.Language)})");

        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => Tick(player)));
        GameEvents.Command(id, "uniques",
            "/uniques (collection progress & status / 传奇收集进度与状态) | /uniques test (preview beam, icon & chat / 预览光柱图标与播报)",
            async (player, args) =>
            {
                if (args.Length > 0 && args[0].Equals("test", StringComparison.OrdinalIgnoreCase))
                {
                    await SpawnPreview(player);
                    return;
                }
                await ReplyStatus(player);
            });
    }

    public void Dispose()
    {
        List<(Player Viewer, Marker Marker)> cleanup = [];
        foreach (var (_, watch) in _watches)
        {
            List<Marker>? active = null;
            lock (watch)
            {
                if (watch.Active.Count > 0)
                {
                    active = [.. watch.Active];
                    watch.Active.Clear();
                }
            }
            if (active is null) continue;
            Player? viewer = watch.Instance.TryGetTarget(out var instance)
                ? instance.InGamePlayers()
                    .FirstOrDefault(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance) && p.Connection.PlayerSent)
                : null;
            if (viewer is not null)
            {
                foreach (var marker in active)
                    cleanup.Add((viewer, marker));
            }
            else if (watch.Area.TryGetTarget(out var area))
            {
                foreach (var marker in active)
                {
                    if (marker.Only is not null) continue;
                    if (marker.BeamId is uint beamId)
                        area.Objects.RecordDirect(beamId, InstanceProtocol.RemoveObject(beamId), AreaDelta.Kind.Remove, null!);
                    if (marker.IconId is uint iconId)
                        area.Objects.RecordDirect(iconId, InstanceProtocol.RemoveObject(iconId), AreaDelta.Kind.Remove, null!);
                }
            }
        }

        _watches.Clear();
        _dropEffects.Clear();
        _minimapIcons.Clear();
        _layout = new();

        if (cleanup.Count > 0)
            _ = DestroyMarkersOnUnloadAsync(cleanup);
    }

    static async Task DestroyMarkersOnUnloadAsync(List<(Player Viewer, Marker Marker)> cleanup)
    {
        foreach (var (viewer, marker) in cleanup)
        {
            try
            {
                await DestroyMarker(viewer, marker);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    void LoadClientTables()
    {
        var effects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("DropEffects"))
        {
            foreach (var r in ClientTables.Table("DropEffects"))
            {
                string? key = r.TextOrNull("Id");
                string? ao = r.TextOrNull("AOFile");
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(ao))
                    effects[key] = ao;
            }
        }
        _dropEffects = effects;

        var icons = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("MinimapIcons"))
        {
            var table = ClientTables.Table("MinimapIcons");
            for (int row = 0; row < table.Count; row++)
            {
                string? key = table[row].TextOrNull("Id");
                if (!string.IsNullOrWhiteSpace(key) && row + 1 <= ushort.MaxValue)
                    icons[key] = (ushort)(row + 1);
            }
        }
        _minimapIcons = icons;
        _layout = UniqueStashLayout.Load("data");
    }

    static bool DetectChineseEnvironment()
    {
        if (CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return true;
        try
        {
            string statDesc = Path.Combine("Client", "Metadata", "StatDescriptions", "stat_descriptions.txt");
            if (File.Exists(statDesc))
            {
                using var stream = File.OpenRead(statDesc);
                byte[] raw = new byte[Math.Min(stream.Length, 32768)];
                int read = 0;
                while (read < raw.Length)
                {
                    int n = stream.Read(raw, read, raw.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                string text = DecodeStatText(raw, read);
                bool hasHan = false;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if ((c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF))
                        return false; // Japanese Kana or Korean Hangul
                    if (c >= 0x4E00 && c <= 0x9FFF)
                        hasHan = true;
                }
                return hasHan;
            }
        }
        catch { }
        return false;
    }

    static string DecodeStatText(byte[] raw, int length)
    {
        if (length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            return Encoding.Unicode.GetString(raw, 2, (length - 2) & ~1);
        if (length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(raw, 2, (length - 2) & ~1);
        if (length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            return Encoding.UTF8.GetString(raw, 3, length - 3);
        int sample = Math.Min(length, 512);
        int evenNul = 0, oddNul = 0;
        for (int i = 0; i + 1 < sample; i += 2)
        {
            if (raw[i] == 0) evenNul++;
            if (raw[i + 1] == 0) oddNul++;
        }
        if (oddNul > sample / 8 && oddNul > evenNul * 2)
            return Encoding.Unicode.GetString(raw, 0, length & ~1);
        if (evenNul > sample / 8 && evenNul > oddNul * 2)
            return Encoding.BigEndianUnicode.GetString(raw, 0, length & ~1);
        return Encoding.UTF8.GetString(raw, 0, length);
    }

    bool UseChinese => (_choices.Language ?? "auto").ToLowerInvariant() switch
    {
        "zh" => true,
        "en" => false,
        _ => _autoChinese,
    };

    string? ResolveBeamAo()
    {
        if (!_choices.Beam.Enabled) return null;
        return _dropEffects.TryGetValue(_choices.Beam.Color, out string? ao)
            ? ao
            : _dropEffects.GetValueOrDefault("Cyan");
    }

    ushort ResolveMinimapIconWire()
    {
        if (!_choices.MinimapIcon.Enabled) return 0;
        string key = $"LootFilter{_choices.MinimapIcon.Size}{_choices.MinimapIcon.Color}{_choices.MinimapIcon.Shape}";
        if (_minimapIcons.TryGetValue(key, out ushort wire)) return wire;
        return _minimapIcons.GetValueOrDefault("LootFilterLargeCyanStar");
    }

    static bool SameUnique(Item candidate, Item owned, UniqueStashLayout.Cell? cell)
    {
        if (owned.Rarity != ItemRarity.Unique) return false;
        if (cell is not null)
            return owned.VisualIdentity == cell.Visual && owned.NameWords.Contains(cell.Word);
        return owned.TypeHash == candidate.TypeHash
            && owned.VisualIdentity == candidate.VisualIdentity
            && owned.NameWords.SequenceEqual(candidate.NameWords);
    }

    bool IsOwned(Player player, Item item, UniqueStashLayout.Cell? cell)
    {
        var stash = Game.PersonalStashOf(player);
        var scope = _choices.Collection;

        if (!scope.CheckAllStashTabs)
        {
            // Default: only track uniques that belong to the Unique Stash collection layout.
            if (cell is null) return true;
            for (int tab = 0; tab < stash.Count; tab++)
            {
                if (!stash.IsShownTab(tab) || stash.TabType(tab) != StashRules.Unique) continue;
                int child = stash.UniqueDestination(tab, item);
                if (child < 0) continue;
                var (_, items) = stash.Inventory(child);
                for (int i = 0; i < items.Count; i++)
                    if (SameUnique(item, items[i].Item, cell)) return true;
            }
        }
        else
        {
            // Fast path: check Unique Stash destination sub-tab first, then all visible tabs (and hidden children).
            var checkedTabs = new HashSet<int>();
            for (int tab = 0; tab < stash.Count; tab++)
            {
                if (!stash.IsShownTab(tab)) continue;
                byte? type = stash.TabType(tab);
                if (type == StashRules.Folder) continue;
                if (type == StashRules.Unique)
                {
                    int child = stash.UniqueDestination(tab, item);
                    if (child >= 0 && checkedTabs.Add(child))
                    {
                        var (_, cItems) = stash.Inventory(child);
                        for (int i = 0; i < cItems.Count; i++)
                            if (SameUnique(item, cItems[i].Item, cell)) return true;
                    }
                    continue;
                }
                if (checkedTabs.Add(tab))
                {
                    var (_, items) = stash.Inventory(tab);
                    for (int i = 0; i < items.Count; i++)
                        if (SameUnique(item, items[i].Item, cell)) return true;
                }
                if (type is StashRules.Map or StashRules.Breach)
                {
                    foreach (int child in stash.UniqueChildren(tab))
                    {
                        if (!checkedTabs.Add(child)) continue;
                        var (_, cItems) = stash.Inventory(child);
                        for (int i = 0; i < cItems.Count; i++)
                            if (SameUnique(item, cItems[i].Item, cell)) return true;
                    }
                }
            }
        }

        if (scope.CheckInventory)
        {
            var inv = Game.ItemsOf(player);
            foreach (byte row in CarriedInventories)
            {
                var carried = inv.Items(row);
                for (int i = 0; i < carried.Count; i++)
                    if (SameUnique(item, carried[i].Item, cell)) return true;
            }
        }

        return false;
    }

    async Task Tick(Player player)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;

        var ground = player.Instance.Ground;
        var watch = _watches.GetValue(ground, _ => new Watch(player.Instance, player.Area));
        List<(uint Id, WorldItemObject Obj)>? fresh = null;
        List<Marker>? expired = null;
        double now = player.Area.Time;
        bool anyEnabled = _choices.Beam.Enabled || _choices.MinimapIcon.Enabled || _choices.Chat.Enabled;

        lock (watch)
        {
            if (!watch.Started)
            {
                var all = ground.All();
                watch.Started = true;
                watch.Next = all.Count == 0 ? InstanceGround.FirstItemId : all.Max(e => e.Id) + 1;
                return;
            }

            // 1. Clean up markers whose ground items were picked up, or expired preview markers.
            for (int i = watch.Active.Count - 1; i >= 0; i--)
            {
                var m = watch.Active[i];
                bool gone = m.ExpiresAt is double exp ? now >= exp : ground.Get(m.ItemId) is null;
                if (!gone) continue;
                (expired ??= []).Add(m);
                watch.Active.RemoveAt(i);
            }

            // 2. Scan only newly dropped ground items since last tick.
            uint end = watch.Next;
            for (; ; end++)
            {
                var lying = ground.Get(end);
                if (lying is null && !ground.WasTaken(end)) break;
                if (anyEnabled && lying is not null && !lying.PlayerDropped && lying.Item.Rarity == ItemRarity.Unique)
                    (fresh ??= []).Add((end, lying));
            }
            watch.Next = end;
        }

        if (expired is not null)
        {
            foreach (var m in expired)
                await DestroyMarker(player, m);
        }

        if (fresh is null) return;

        var viewers = ActiveViewers(player);
        if (viewers.Count == 0) return;

        foreach (var (itemId, lying) in fresh)
        {
            var (by, shared) = ground.Origin(itemId);
            var eligible = shared ? viewers : viewers.Where(p => ReferenceEquals(p, by)).ToList();
            if (eligible.Count == 0) continue;

            var cell = _layout.Find(lying.Item);
            List<Player>? missing = null;
            foreach (var viewer in eligible)
            {
                if (!IsOwned(viewer, lying.Item, cell))
                    (missing ??= []).Add(viewer);
            }
            if (missing is null) continue;

            Player? only = shared ? null : eligible[0];
            await NotifyMissingUnique(missing[0], watch, itemId, lying, cell, missing, only);
        }
    }

    async Task NotifyMissingUnique(Player host, Watch watch, uint itemId, WorldItemObject lying,
        UniqueStashLayout.Cell? cell, List<Player> missing, Player? only)
    {
        uint? beamId = null;
        uint? iconId = null;

        if (ResolveBeamAo() is { } ao)
            beamId = await SpawnBeam(host, lying.GridX, lying.GridY, ao, only);

        ushort iconWire = ResolveMinimapIconWire();
        if (iconWire != 0)
            iconId = await SpawnMinimapIcon(host, lying.GridX, lying.GridY, iconWire, only);

        if (beamId is not null || iconId is not null)
        {
            lock (watch) watch.Active.Add(new Marker(itemId, beamId, iconId, only: only is null ? null : new WeakReference<Player>(only)));
        }

        if (_choices.Chat.Enabled)
        {
            string baseName = Game.ItemsFor(host).ByHash(lying.Item.TypeHash)?.Name ?? (UseChinese ? "传奇装备" : "Unique Item");
            string? uniqueName = cell?.Name ?? Game.UniquesFor(host).NameOf(lying.Item);
            string display = _choices.Chat.RevealName && !string.IsNullOrWhiteSpace(uniqueName)
                ? $"{uniqueName} ({baseName})"
                : baseName;
            string line = UseChinese
                ? $"★ [传奇图鉴] 未拥有传奇掉落: {display}"
                : $"* [Unique Tracker] Unowned unique dropped: {display}";
            foreach (var viewer in missing)
            {
                if (viewer.Closed || viewer.LeavingArea) continue;
                try { await Program.PlayerOf(viewer).Tell(line); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
    }

    static async Task<uint?> SpawnBeam(Player player, int x, int y, string ao, Player? only = null)
    {
        uint id = player.TakeObjectId();
        byte[] create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(x, y, ao).Blob());
        string log = $"uniquetracker: beam 0x{id:x} {ao} at ({x}, {y})";
        bool created = await ToViewers(player, peer => Game.SendWorldCreate(peer, id, () => create, log, awaitBirth: false,
            afterCreation: () => [InstanceProtocol.EnterWakeZone(id), InstanceProtocol.AnimationUpdate(id, 0, 0, 1)]), only);
        return created ? id : null;
    }

    static async Task<uint?> SpawnMinimapIcon(Player player, int x, int y, ushort iconWire, Player? only = null)
    {
        uint id = player.TakeObjectId();
        var w = new BlobWriter()
            .U8(0x02) // Awake (CreateInWakeZone)
            .U8(0x00) // 0 script variables
            .Positioned(x, y, blocksNoWalker: true) // component 0: Positioned (invisible & non-blocking)
            // component 1: BaseEvents (0 bytes)
            .U8(0x01).U16(iconWire) // component 2: MinimapIcon override (1-based MinimapIcons row)
            .U8(0x00); // 0 tasks
        byte[] create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MarkerTypePath), w.ToArray());
        string log = $"uniquetracker: minimap icon 0x{id:x} (row {iconWire}) at ({x}, {y})";
        bool created = await ToViewers(player, peer => Game.SendWorldCreate(peer, id, () => create, log, awaitBirth: false), only);
        return created ? id : null;
    }

    static async Task DestroyMarker(Player player, Marker marker)
    {
        Player? only = null;
        if (marker.Only is { } onlyRef)
        {
            if (!onlyRef.TryGetTarget(out only) || only.Closed || only.LeavingArea
                || !ReferenceEquals(only.Instance, player.Instance) || !only.Connection.PlayerSent)
                return;
        }

        var area = player.Area;
        if (marker.BeamId is uint beamId)
        {
            await ToViewers(player, peer => Game.SendWorldDestroy(peer, beamId, $"uniquetracker: remove beam 0x{beamId:x}"), only);
            if (only is null)
                area.Objects.RecordDirect(beamId, InstanceProtocol.RemoveObject(beamId), AreaDelta.Kind.Remove, player);
        }
        if (marker.IconId is uint iconId)
        {
            byte[] hide = InstanceEntities.HideMinimapIcon(iconId, MarkerMinimapComponentIndex);
            await ToViewers(player, async peer =>
            {
                await Game.SendWorldRecord(peer, iconId, hide, $"uniquetracker: hide minimap icon 0x{iconId:x}");
                return true;
            }, only);
            await ToViewers(player, peer => Game.SendWorldDestroy(peer, iconId, $"uniquetracker: remove minimap icon 0x{iconId:x}"), only);
            if (only is null)
                area.Objects.RecordDirect(iconId, InstanceProtocol.RemoveObject(iconId), AreaDelta.Kind.Remove, player);
        }
    }

    static List<Player> ActiveViewers(Player player)
    {
        var instance = player.Instance;
        return instance.PlayersExcept(player.Id).Prepend(player).Distinct()
            .Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance) && p.Connection.PlayerSent)
            .ToList();
    }

    static async Task<bool> ToViewers(Player player, Func<Player, Task<bool>> send, Player? only = null)
    {
        var instance = player.Instance;
        List<Player> viewers = only is not null
            ? (!only.Closed && !only.LeavingArea && ReferenceEquals(only.Instance, instance) && only.Connection.PlayerSent ? [only] : [])
            : ActiveViewers(player);
        var savedView = Program.ViewOf.Value;
        Program.ViewOf.Value = only;
        bool any = false;
        try
        {
            bool framedSent = false;
            foreach (var peer in viewers)
            {
                if (peer.Closed || peer.LeavingArea) continue;
                bool framed = peer.Area.Owned && peer.Connection.WorldOutput.Started;
                if (framed && (framedSent || peer.Connection.WorldOutput.Closed)) continue;
                try
                {
                    if (await send(peer))
                    {
                        any = true;
                        if (framed) framedSent = true;
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
        finally
        {
            Program.ViewOf.Value = savedView;
        }
        return any;
    }

    async Task SpawnPreview(Player player)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        double now = player.Area.Time;
        var pos = player.Walk.Position(now);
        int x = (int)pos.X, y = (int)pos.Y;
        var ground = player.Instance.Ground;
        var watch = _watches.GetValue(ground, _ => new Watch(player.Instance, player.Area));
        uint? beamId = ResolveBeamAo() is { } ao ? await SpawnBeam(player, x, y, ao) : null;
        ushort iconWire = ResolveMinimapIconWire();
        uint? iconId = iconWire != 0 ? await SpawnMinimapIcon(player, x, y, iconWire) : null;
        if (beamId is not null || iconId is not null)
        {
            lock (watch)
            {
                if (!watch.Started)
                {
                    var all = ground.All();
                    watch.Started = true;
                    watch.Next = all.Count == 0 ? InstanceGround.FirstItemId : all.Max(e => e.Id) + 1;
                }
                watch.Active.Add(new Marker(0, beamId, iconId, now + PreviewDurationSeconds));
            }
        }

        string msg = UseChinese
            ? $"★ [传奇图鉴] 预览效果已生成（{PreviewDurationSeconds:0} 秒后自动消失）— 光柱: {(_choices.Beam.Enabled ? _choices.Beam.Color : "关")} | 图标: {(_choices.MinimapIcon.Enabled ? $"{_choices.MinimapIcon.Size} {_choices.MinimapIcon.Color} {_choices.MinimapIcon.Shape}" : "关")} | 聊天: {(_choices.Chat.Enabled ? "开" : "关")}"
            : $"* [Unique Tracker] Preview spawned ({PreviewDurationSeconds:0}s) — Beam: {(_choices.Beam.Enabled ? _choices.Beam.Color : "off")} | Icon: {(_choices.MinimapIcon.Enabled ? $"{_choices.MinimapIcon.Size} {_choices.MinimapIcon.Color} {_choices.MinimapIcon.Shape}" : "off")} | Chat: {(_choices.Chat.Enabled ? "on" : "off")}";
        await Program.PlayerOf(player).Tell(msg);
    }

    async Task ReplyStatus(Player player)
    {
        var stash = Game.PersonalStashOf(player);
        var collected = new HashSet<(ulong Category, byte X, byte Y)>();
        int uniqueTabCount = 0;
        for (int tab = 0; tab < stash.Count; tab++)
        {
            if (!stash.IsShownTab(tab) || stash.TabType(tab) != StashRules.Unique) continue;
            uniqueTabCount++;
            foreach (int child in stash.UniqueChildren(tab))
            {
                var (_, items) = stash.Inventory(child);
                for (int i = 0; i < items.Count; i++)
                {
                    if (_layout.Find(items[i].Item) is { } c)
                        collected.Add((c.Category, c.X, c.Y));
                }
            }
        }
        int totalSlots = _layout.Cells.Select(c => (c.Category, c.X, c.Y)).Distinct().Count();
        double pct = totalSlots > 0 ? collected.Count * 100.0 / totalSlots : 0;

        string msg = UseChinese
            ? $"[传奇图鉴] 传奇仓库页收集进度: {collected.Count} / {totalSlots} ({pct:0.1}%)（传奇页: {uniqueTabCount}） | 光柱: {(_choices.Beam.Enabled ? _choices.Beam.Color : "关")} | 图标: {(_choices.MinimapIcon.Enabled ? $"{_choices.MinimapIcon.Size} {_choices.MinimapIcon.Color} {_choices.MinimapIcon.Shape}" : "关")} | 聊天: {(_choices.Chat.Enabled ? (_choices.Chat.RevealName ? "开(含名称)" : "开(仅基底)") : "关")} | 范围: {(_choices.Collection.CheckAllStashTabs ? "全仓库" : "仅传奇页")}{(_choices.Collection.CheckInventory ? "+背包" : "")}。输入 /uniques test 预览效果。"
            : $"[Unique Tracker] Unique Stash progress: {collected.Count} / {totalSlots} ({pct:0.1}%) (Unique tabs: {uniqueTabCount}) | Beam: {(_choices.Beam.Enabled ? _choices.Beam.Color : "off")} | Icon: {(_choices.MinimapIcon.Enabled ? $"{_choices.MinimapIcon.Size} {_choices.MinimapIcon.Color} {_choices.MinimapIcon.Shape}" : "off")} | Chat: {(_choices.Chat.Enabled ? (_choices.Chat.RevealName ? "on (name)" : "on (base)") : "off")} | Scope: {(_choices.Collection.CheckAllStashTabs ? "all stash" : "unique tab")}{(_choices.Collection.CheckInventory ? "+inv" : "")}. Use /uniques test to preview.";
        await Program.PlayerOf(player).Tell(msg);
    }
}
