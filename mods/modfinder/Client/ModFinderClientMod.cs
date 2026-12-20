using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ModFinder.Client;

/// <summary>Mod Finder: a green border on identified magic and rare gear in the inventory and the open stash tab that has
/// enough of the picked stats, and colours on the matching lines of item tooltips. No key hooks, no game control created or
/// moved: the only thing written is the text of tooltip labels, which is put back. The borders are a click-through layer under every overlay window; the picker sits between the stash and the inventory,
/// behind every other mod's window.</summary>
public sealed class ModFinderClientMod : IClientMod
{
    const string Version = "1.0.0";
    const uint MainInventory = 1, FirstStashInventory = 2048;   // the server numbers a personal tab 2048 + its index
    const uint ItemViewTag = 0xC004;
    const double TogetherSeconds = 0.3, PatienceSeconds = 0.6;   // how long borders wait for the last item to be read, so they all change at once
    const double WorkSeconds = 0.0015;   // the most any one frame spends on reading mods and looking for the grid
    // LECE checks that each piece of memory is readable before it reads an item. A check can take 0.5 ms, is remembered for some
    // seconds, and a whole panel's checks running out together is a hitch of tens of ms. So a panel is read only when something in it
    // changed, again a moment later, and once in a while; and one item a frame is looked at to renew its checks one by one.
    static readonly double[] ReadAgain = [0.12, 0.3];
    const double RereadSeconds = 60;
    const ushort InventoryChange = 0xbf;   // the server's message for items put in, taken out or replaced
    const int GhostFrames = 12, MaxPopups = 150, MaxMatchLines = 250;
    static readonly double[] LocateAfter = [0, 0.15, 0.4, 0.8, 1.5];   // a stash page fills a moment after its tab is picked
    const double LocateRetry = 3;
    // UI units. The picker sits in the gap between the stash and the inventory; the button is measured from the inventory's corner.
    const float StashRight = 986f, PickerY = 24f, OpenerX = 24f, OpenerY = 682f, OpenerW = 230f, OpenerH = 42f;
    const OverlayWindowFlags Plain = OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoScrollbar
        | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground | OverlayWindowFlags.NoSavedSettings
        | OverlayWindowFlags.NoFocusOnAppearing | OverlayWindowFlags.NoBringToFrontOnFocus | OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus;
    static readonly string[] FontPaths = ["Art/2DArt/Fonts/Fontin-Regular.ttf", "Art/2DArt/Fonts/FrizQuadrataITC.ttf", "Art/2DArt/Fonts/hkyt.ttf"];
    const string TitleFontPath = "Art/2DArt/Fonts/Fontin-SmallCaps.ttf";
    const string TierTag = "<rgb(235, 225, 205)>", GreenTag = "<rgb(90, 245, 110)>", OrangeTag = "<rgb(255, 160, 60)>";
    static readonly uint Gold = OverlayColors.Rgba(255, 205, 90), Glow = OverlayColors.Rgba(255, 190, 60, 70), Dark = OverlayColors.Rgba(4, 4, 8, 150);
    static readonly uint Green = OverlayColors.Rgba(70, 235, 90), Shade = OverlayColors.Rgba(0, 0, 0, 170);

    enum Mark { Full, Partial, Other }
    readonly record struct Box(float X, float Y, float W, float H, Mark Mark, int Have, float Cell);
    readonly record struct Fit(float X, float Y, float Cell, int Score, int Of, string How);
    readonly record struct Stat(byte[] Groups, int Tier, bool Implicit, string Id);
    sealed record View(UiRect Rect, nint Grid, UiRect GridRect);

    /// <summary>An unfinished walk over a panel's controls, carried on a little each frame.</summary>
    sealed class Search
    {
        public readonly Stack<(IUiControl Node, IUiControl? Parent, int Depth)> Todo = [];
        public readonly List<View> Views = [];
        public int Seen;
    }

    sealed class Area(string name, GamePanel panel)
    {
        public readonly string Name = name;
        public readonly GamePanel Panel = panel;
        public long Signature;
        public uint Inventory;
        public double ChangedAt, LocatedAt;
        public int Attempts, Count;
        public nint Cursor;
        public double ReadNext = double.MaxValue, ReadAt, OpenedAt, WaitSince;
        public int ReadStep, Stamp, Warm;
        public bool Waiting, Told;
        public volatile bool Replaced;
        public int Recheck;
        public Fit? Where;
        public UiRect PanelRect;
        public int Tab = -1;
        public InventorySnapshot? Items;
        public Search? Search;
        public readonly Queue<HoveredItemInfo> Unread = [];
        public List<Box> Boxes = [];
        public int Full, Partial;
        public string LastLine = "";
        public void Clear()
        {
            Signature = 0; Inventory = 0; Where = null; Attempts = 0; Boxes = []; Tab = -1; Items = null; Search = null; Full = Partial = Count = 0; Cursor = 0; ReadNext = double.MaxValue; ReadAt = 0; Stamp = -1; Waiting = Told = Replaced = false; Recheck = 0;
            Unread.Clear();
        }
    }

    /// <summary>A tooltip whose mod lines were coloured: what each label said before.</summary>
    sealed class Painted(nint item, int choice)
    {
        public readonly nint Item = item;
        public readonly int Choice = choice;
        public readonly List<(nint Label, string Was, string Put)> Labels = [];
        public bool Checked;
        public int Looks;
    }

    readonly Area _inventory = new("inventory", GamePanel.Inventory), _stash = new("stash", GamePanel.Stash);
    readonly Dictionary<(uint Inventory, uint Item), (nint Entity, Stat[] Stats)> _items = [];
    readonly List<(nint Handle, nint Item, double At)> _popups = [];
    readonly HashSet<(uint, uint, int)> _logged = [];
    readonly OverlayFontHandle[] _fonts = new OverlayFontHandle[Texts.Codes.Length];
    Area[] _areas = [];
    ModTable? _table;
    Choices? _choices;
    Picker? _picker;
    Art? _art;
    OverlayFontHandle _titleFont;
    IClientContext? _ctx;
    readonly Dictionary<nint, Painted> _painted = [];
    readonly List<double> _reads = [], _works = [];
    // Where a panel's grid is, from the panel's corner: for each tab seen, and for any tab of the same size.
    readonly Dictionary<(uint Id, int, int, UiRect Panel), Fit> _grids = [];
    readonly Dictionary<(int, int, UiRect), Fit> _alike = [];
    readonly List<double> _warms = [];
    int _stamp, _readyLines;
    bool _stashTurn;
    int _reports;
    nint _hover;
    double _hoverAt, _askAt;
    bool _trace;
    const int IdleTicks = 8;
    int _idle, _searchIdle;
    IDisposable? _listener;
    (uint, uint) _size;
    int _asked, _popupLines, _paintLines, _roomLines;
    (nint, int) _redo;
    Painted? _tags;
    bool _open, _popupLogged, _typing;
    int _ghost = GhostFrames, _choice, _pointer;

    static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public void Load(IClientContext context)
    {
        _ctx = context;
        using (var data = new StreamReader(typeof(ModFinderClientMod).Assembly.GetManifestResourceStream("modfinder.mods.tsv")!))
            _table = new ModTable(data);
        _areas = [_inventory, _stash];
        _trace = File.Exists(Path.Combine(context.ModDataDirectory, "trace.txt"));
        _choices = new Choices(Path.Combine(context.ModDataDirectory, "choices.txt"));
        string from = "new";
        try { if (_choices.Load()) from = "loaded"; }
        catch (Exception e) { from = $"not readable ({e.Message})"; }
        _art = new Art(context.Game.Overlay, Note);
        _picker = new Picker(_choices, _art, OnChanged, OnLanguage);
        OnLanguage();
        context.TrackDisposable(context.Game.Overlay.RegisterRenderer("modfinder", Draw, priority: 1, drawWhenHidden: true));
        // Adds nothing to tooltips: it only tells which popup control is the hovered item's, so borders stay off it.
        context.TrackDisposable(context.Game.Tooltips.RegisterItemTooltipAugmenter(OnTooltip));
        context.Game.Lifecycle.Frame += OnFrame;
        context.Game.Lifecycle.AreaLeft += OnAreaLeft;
        Log($"loaded {Version}: {_table.Count} mods, choices {from}, profile {_choices.Active + 1} with {_choices.Now.Picks.Count} picks, language {Texts.Codes[Texts.Language]}");
    }

    public void Unload()
    {
        if (_ctx is { } ctx)
        {
            ForgetTooltips(ctx);
            ctx.Game.Tooltips.InvalidateHoveredItemTooltip();   // the one on screen also gets its own size back
            Listen(ctx, false);
            ctx.Game.Lifecycle.Frame -= OnFrame;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            foreach (var font in _fonts) if (font.IsValid) ctx.Game.Overlay.DestroyFont(font);
            if (_titleFont.IsValid) ctx.Game.Overlay.DestroyFont(_titleFont);
        }
        _ctx = null;
    }

    void OnAreaLeft(string _)
    {
        _inventory.Clear();
        _stash.Clear();
        _items.Clear();
        if (_ctx is { } ctx) ForgetTooltips(ctx);
        ClosePicker();
    }

    // The game keeps an item's tooltip and shows it again later, so every coloured one gets its own text back.
    void ForgetTooltips(IClientContext ctx)
    {
        foreach (nint popup in _painted.Keys.ToArray()) Unpaint(ctx, popup);
        _popups.Clear();
        _tags = null;
    }

    // While a panel is open: a sort or an identify can replace items without changing how many there are.
    void Listen(IClientContext ctx, bool on)
    {
        if (on == _listener is not null) return;
        _listener?.Dispose();
        // LECE copies every message for a listener, so there is none while nothing is open. It keeps a small note of each one until the mod unloads.
        _listener = on ? ctx.Game.PacketObserver.ObserveServerPackets(InventoryChange, e => Replaced(e.Payload.Span)) : null;
    }

    // The message: manager (1 byte), inventory id (4, big-endian), and what changed. Flasks charging send it too, for their own inventory.
    void Replaced(ReadOnlySpan<byte> message)
    {
        if (message.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(message) == InventoryChange) message = message[2..];
        uint id = message.Length >= 5 ? BinaryPrimitives.ReadUInt32BigEndian(message[1..]) : 0;
        foreach (var area in _areas) if (id == 0 || id == area.Inventory) area.Replaced = true;
    }

    void ClosePicker() { _picker?.FinishEdit(); _picker?.CloseAdding(); _open = false; }

    void OnChanged(string what)
    {
        _choice++;
        _stamp++;
        Note($"picker: {what} (profile {_choices!.Active + 1}: {string.Join(", ", _choices.Now.Picks.Select(p => ModTable.Keys[p.Key] + (p.Value > 0 ? $" T{p.Value}" : "")))}; need {_choices.Now.NeedNow})");
        try { _choices.Save(); }
        catch (Exception e) { Log($"choices not saved: {e.Message}"); }
    }

    void OnLanguage()
    {
        if (_ctx is not { } ctx || _picker is null) return;
        int l = Texts.Language;
        if (!_fonts[l].IsValid)
        {
            try { _fonts[l] = ctx.Game.Overlay.LoadFontFromFile(FontPaths[l], 32f); }
            catch (Exception e) { Log($"font {FontPaths[l]} failed: {e.Message}"); }
            Note($"font {FontPaths[l]}: {(_fonts[l].IsValid ? "loaded" : "not loaded, default font")}");
        }
        if (l == 0 && !_titleFont.IsValid)
        {
            try { _titleFont = ctx.Game.Overlay.LoadFontFromFile(TitleFontPath, 32f); }
            catch (Exception e) { Log($"title font failed: {e.Message}"); }
        }
        _picker.Font = _fonts[l];
        _picker.TitleFont = l == 0 ? _titleFont : default;   // small caps exist only for the Latin letters
        _ghost = GhostFrames;
    }

    // Called when the game builds an item's tooltip. It keeps that popup and shows it again on later hovers without a new call,
    // and the call can come before the hover is seen: so popups are remembered per item, not per hover.
    IReadOnlyList<TooltipSection> OnTooltip(ItemTooltipContext tip)
    {
        if (tip.PopupHandle != 0)
        {
            _painted.Remove(tip.PopupHandle);   // rebuilt: its labels are new
            _popups.RemoveAll(p => p.Handle == tip.PopupHandle);
            _popups.Add((tip.PopupHandle, tip.Item.EntityHandle, Now));
            if (_ctx is not { } ctx) return [];
            if (_popups.Count > MaxPopups) { Unpaint(ctx, _popups[0].Handle); _popups.RemoveAt(0); }
            // Now, before the game lays the tooltip out: it then makes room for the tiers.
            TryPaint(ctx, tip.Item, tip.PopupHandle, building: true);
        }
        return [];
    }

    // ---- reading ----

    void OnFrame(float _)
    {
        if (_ctx is not { } ctx) return;
        double now = Now;
        var screens = ctx.Game.Screens;
        bool inventory = screens.IsPanelOpen(GamePanel.Inventory), stash = screens.IsPanelOpen(GamePanel.Stash);
        if (!inventory && _inventory.Inventory != 0) { _inventory.Clear(); ClosePicker(); }
        if (!stash && _stash.Inventory != 0) _stash.Clear();
        Listen(ctx, inventory || stash);
        if (!inventory && !stash) { _hover = default; Report(); return; }
        try { Hovered(ctx); }   // only here: asking what is hovered costs the game frame time
        catch (Exception e) { if (_paintLines++ < 80) Log($"hover failed: {e.GetType().Name} {e.Message}"); }
        foreach (var area in _areas)
            if (area.Replaced) (area.Replaced, area.ReadNext, area.ReadStep, area.Recheck) = (false, now, 0, area.Items?.Items.Count ?? 0);

        // The two panels take turns, so no frame reads both. The slower work waits for a frame without a read.
        _stashTurn = !_stashTurn && stash || !inventory;
        bool read = false;
        if (!_stashTurn) read = Poll(ctx, _inventory, MainInventory, -1);
        // Only tabs laid out as a plain grid hold gear: the others (currency, maps, fragments...) are not read at all.
        else if (screens.ActiveStashTab is { IsGuild: false, Mode: StashMode.Personal, Type: StashTabType.Normal or StashTabType.Premium or StashTabType.Quad } tab)
            read = Poll(ctx, _stash, FirstStashInventory + (uint)tab.Index, tab.Index);
        else if (_stash.Inventory != 0) _stash.Clear();
        if (read) { Count(_reads, now); return; }
        double until = now + WorkSeconds, start = Now;
        if (Work(ctx, _inventory, until) | Work(ctx, _stash, until)) { Count(_works, start); return; }
        if (KeepWarm(ctx, _stashTurn ? _stash : _inventory)) Count(_warms, start);
    }

    void Count(List<double> times, double start) { if (_trace && times.Count < 20000) times.Add((Now - start) * 1000); }

    // Once the panels are closed: what this visit cost.
    void Report()
    {
        if (_warms.Count >= 60 && _reports++ < 40) Note($"time used: reads {Sum(_reads)}; work {Sum(_works)}; keeping fresh {Sum(_warms)}");
        _warms.Clear();
        _reads.Clear();
        _works.Clear();

        static string Sum(List<double> t)
        {
            if (t.Count == 0) return "none";
            int slow = t.Count(v => v > 8);
            string at = slow == 0 ? "" : $" (turns {string.Join(",", t.Select((v, i) => (v, i)).Where(x => x.v > 8).Take(8).Select(x => $"{x.i}:{F(x.v)}"))})";
            double mean = t.Average(), worst = t.Max();
            t.Sort();
            return $"{t.Count}, middle {F(t[t.Count / 2])} ms, mean {F(mean)}, 99% under {F(t[(int)(t.Count * 0.99)])}, worst {F(worst)}, {slow} over 8 ms{at}";
        }
    }

    // Looks after one panel. True when its items were read again.
    bool Poll(IClientContext ctx, Area area, uint id, int tab)
    {
        double now = Now;
        if (area.Inventory != id) { area.Clear(); area.Inventory = id; area.Tab = tab; area.OpenedAt = now; }
        // How many items there are and what the cursor holds: cheap to ask, and one of them changes with every item moved.
        if (ctx.Game.Inventory.GetInventoryInfo(id) is not { } info) { area.Items = null; area.Boxes = []; return false; }   // the tab's contents are still on their way
        nint cursor = ctx.Game.Hover.CursorItem?.EntityHandle ?? 0;
        if (info.ItemCount != area.Count || cursor != area.Cursor || area.Items is null)
            (area.Count, area.Cursor, area.ReadNext, area.ReadStep) = (info.ItemCount, cursor, now, 0);
        bool read = area.Items is null || now >= area.ReadNext || now - area.ReadAt > RereadSeconds;
        if (read)
        {
            if (ctx.Game.Inventory.GetInventory(id) is not { } fresh) { area.Items = null; area.Boxes = []; return true; }
            area.Items = fresh;
            area.ReadAt = now;
            area.ReadNext = area.ReadStep < ReadAgain.Length ? now + ReadAgain[area.ReadStep++] : double.MaxValue;
        }
        var inv = area.Items!;
        if (area.PanelRect.Width <= 0f || area.Where is null && area.Search is null)
        {
            if (ctx.Game.Screens.GetPanelControl(area.Panel) is { } panel) area.PanelRect = panel.Rect;
            // Seen before: at once. Another tab of the same size: there too, until the search has looked.
            if (_grids.TryGetValue((id, inv.Width, inv.Height, area.PanelRect), out var seen)) area.Where = seen;
            else if (_alike.TryGetValue((inv.Width, inv.Height, area.PanelRect), out var alike)) area.Where = alike with { Score = 0, Of = 1, How = "like another tab" };
        }
        if (read) Changed(area, inv, id, now);
        Seek(ctx, area, inv, now);
        if (read || area.Stamp != _stamp)
        {
            // Items whose mods are not known yet.
            area.Stamp = _stamp;
            area.Unread.Clear();
            foreach (var i in inv.Items)
                if (Wanted(i) && (!_items.TryGetValue((id, i.ItemId), out var item) || item.Entity != i.EntityHandle)) area.Unread.Enqueue(i);
            if (!area.Waiting) (area.Waiting, area.WaitSince) = (true, now);
        }
        Show(area);
        return read;
    }

    // Puts the borders up once every item is known, so they come and change all together.
    void Show(Area area)
    {
        if (!area.Waiting || area.Items is null) return;
        bool late = Now - area.WaitSince > PatienceSeconds;
        if (!late && (area.Unread.Count > 0 || area.Where is null && area.Items.Items.Count > 0)) return;
        if (area.Unread.Count == 0) area.Waiting = false;
        MarkItems(area);
        if (area.Waiting || area.Told || area.Where is null) return;
        area.Told = true;
        if (_readyLines++ < 40) Note($"{area.Name}{(area.Tab >= 0 ? $" tab {area.Tab}" : "")}: borders ready {F((Now - area.OpenedAt) * 1000)} ms after it opened");
    }

    // One item a frame, in turn: see ReadAgain. After a change in the panel all of them, as far as the time goes: the same item can
    // come back with other mods.
    bool KeepWarm(IClientContext ctx, Area area)
    {
        if (area.Items is not { Items.Count: > 0 } inv) return false;
        double until = Now + WorkSeconds;
        bool changed = false;
        do
        {
            var item = inv.Items[area.Warm++ % inv.Items.Count];
            if (area.Recheck > 0) area.Recheck--;
            if (item.EntityHandle == 0) continue;
            ctx.Game.Inventory.GetItemExtra(item.EntityHandle);
            if (!Wanted(item)) continue;
            var stats = Read(ctx, item);
            var key = (area.Inventory, item.ItemId);
            changed |= !_items.TryGetValue(key, out var was) || !was.Stats.AsSpan().SequenceEqual(stats);
            _items[key] = (item.EntityHandle, stats);
        }
        while (area.Recheck > 0 && Now < until);
        if (changed) { (area.Waiting, area.WaitSince) = (true, Now); Show(area); }
        return true;
    }

    static void Changed(Area area, InventorySnapshot inv, uint id, double now)
    {
        var hash = new HashCode();
        foreach (var i in inv.Items) { hash.Add(i.ItemId); hash.Add(i.EntityHandle); hash.Add(i.GridX); hash.Add(i.GridY); }
        long signature = ((long)id << 32) | (uint)hash.ToHashCode();
        if (signature != area.Signature)
        {
            area.Signature = signature;
            area.ChangedAt = now;
            if (area.Where is null) { area.Attempts = 0; area.Search = null; }
        }
    }

    void Seek(IClientContext ctx, Area area, InventorySnapshot inv, double now)
    {
        // Where the grid is never changes while the panel stays on the same tab: look for it only until it is found.
        bool found = area.Where is { } f && (f.Score >= f.Of || area.Attempts >= LocateAfter.Length);
        if (inv.Items.Count > 0 && !found && area.Search is null)
        {
            double due = area.Attempts < LocateAfter.Length ? area.ChangedAt + LocateAfter[area.Attempts] : area.LocatedAt + LocateRetry;
            if (now >= due && ctx.Game.Screens.GetPanelControl(area.Panel) is { } panel)
            {
                area.Attempts++;
                area.LocatedAt = now;
                area.PanelRect = panel.Rect;
                area.Search = new Search();
                area.Search.Todo.Push((panel, null, 18));
            }
        }
    }

    bool Wanted(HoveredItemInfo i) => i.IsIdentified && (i.Rarity is ItemRarity.Magic or ItemRarity.Rare) && _table!.IsEquipment(i.ItemClassId);

    // Goes on with the grid search and the unread items until the frame's time is used up.
    bool Work(IClientContext ctx, Area area, double until)
    {
        bool did = false;
        if (area.Items is not { } inv) return false;
        while (area.Search is { } search && Now < until)
        {
            did = true;
            try { if (Step(search)) { area.Search = null; Locate(area, search.Views, inv); (area.Waiting, area.WaitSince) = (true, Now); Show(area); } }
            catch (Exception) { area.Search = null; }   // a control went away between two frames: the next try starts over
        }
        bool read = false;
        while (Now < until && area.Unread.TryDequeue(out var item))
        {
            did = read = true;
            _items[(area.Inventory, item.ItemId)] = (item.EntityHandle, Read(ctx, item));
        }
        if (read) Show(area);
        return did;
    }

    // Decides each item's border from what is known about it so far.
    void MarkItems(Area area)
    {
        var boxes = new List<Box>();
        int full = 0, partial = 0;
        if (area.Items is { } inv && _choices is { Borders: true } choices && choices.Now.Picks.Count > 0)
            foreach (var i in inv.Items)
            {
                if (!Wanted(i) || !_items.TryGetValue((area.Inventory, i.ItemId), out var item) || item.Entity != i.EntityHandle) continue;
                int have = Matches(choices.Now, item.Stats, _trace, out string why);
                bool yes = have >= choices.Now.NeedNow;
                LogMatch(area.Inventory, i, yes, why);
                var mark = !yes ? Mark.Other : have == choices.Now.Picks.Count ? Mark.Full : Mark.Partial;
                if (mark == Mark.Full) full++;
                else if (mark == Mark.Partial) partial++;
                if (area.Where is { } w) boxes.Add(new Box(w.X + i.GridX * w.Cell, w.Y + i.GridY * w.Cell, i.Width * w.Cell, i.Height * w.Cell, mark, have, w.Cell));
            }
        (area.Boxes, area.Full, area.Partial) = (boxes, full, partial);
    }

    Stat[] Read(IClientContext ctx, HoveredItemInfo item)
    {
        var stats = new List<Stat>();
        foreach (var m in ctx.Game.Inventory.GetItemMods(item.EntityHandle))
            if (m.Kind != ItemModKind.Hidden && _table!.TryGet(m.Id, item.ItemClassId, m.Values, out byte[] groups, out int tier))
                stats.Add(new Stat(groups, tier, m.Kind != ItemModKind.Explicit, m.Id));
        return [.. stats];
    }

    static int Matches(Profile profile, Stat[] stats, bool explain, out string why)
    {
        int have = 0;
        why = "";
        foreach (var (group, lowest) in profile.Picks)
        {
            Stat? best = null;
            foreach (var s in stats)
                if ((profile.Implicits || !s.Implicit) && Array.IndexOf(s.Groups, (byte)group) >= 0 && (lowest == 0 || s.Tier <= lowest) && (best is null || s.Tier < best.Value.Tier))
                    best = s;
            if (best is not { } b) continue;
            have++;
            if (explain) why += $" {ModTable.Keys[group]}={b.Id}/{(b.Tier == ModTable.NoTier ? "no tier" : $"T{b.Tier}")}";
        }
        if (explain) why = $"{have} of {profile.Picks.Count}, need {profile.NeedNow}:{why}";
        return have;
    }

    void LogMatch(uint inventory, HoveredItemInfo i, bool yes, string why)
    {
        if (_trace && _logged.Count < MaxMatchLines && _logged.Add((inventory, i.ItemId, _choice)))
            Note($"{(yes ? "MATCH" : "no")} {inventory}/{i.ItemId} {i.Rarity} \"{i.BaseName}\" ({i.GridX},{i.GridY}): {why}");
    }

    // Finds where the grid's cell (0, 0) is and how big a cell is, from the item controls the game itself drew.
    void Locate(Area area, List<View> views, InventorySnapshot inv)
    {
        int cols = inv.Width, rows = inv.Height;
        UiRect pr = area.PanelRect;
        Fit? best = null;
        if (cols > 0 && rows > 0 && inv.Items.Count > 0)
            foreach (var group in views.GroupBy(v => v.Grid))
            {
                List<View> list = [.. group];
                UiRect g = list[0].GridRect;
                float cw = g.Width / cols, ch = g.Height / rows;
                if (cw > 8f && MathF.Abs(cw - ch) < cw * 0.04f) Try(g.X, g.Y, cw, "grid", list);
                if (best is { } sure && sure.Score >= 0.6f * sure.Of) continue;   // the grid's own size already explains the items
                foreach (var v in list.Take(6))
                    foreach (var i in inv.Items.Take(60))
                    {
                        float a = v.Rect.Width / Math.Max(1, i.Width), b = v.Rect.Height / Math.Max(1, i.Height);
                        if (a > 8f && MathF.Abs(a - b) < a * 0.04f) Try(v.Rect.X - i.GridX * a, v.Rect.Y - i.GridY * a, a, "items", list);
                    }
            }
        bool good = best is { } f && f.Score >= Math.Max(1, (int)(0.6f * f.Of));
        if (good)
        {
            area.Where = best;
            if (best!.Value.Score >= best.Value.Of)
            {
                if (_grids.Count > 300) _grids.Clear();
                _grids[(area.Inventory, cols, rows, pr)] = _alike[(cols, rows, pr)] = best.Value;
            }
        }
        else if (area.Where is not { How: "like another tab" }) area.Where = null;
        string line = $"{area.Name}{(area.Tab >= 0 ? $" tab {area.Tab}" : "")}: {cols}x{rows}, {inv.Items.Count} items, {views.Count} item controls, " +
            (best is { } w ? $"{(good ? "FIT" : "POOR FIT")} by {w.How} {w.Score}/{w.Of}, cell {F(w.Cell)} at ({F(w.X)}, {F(w.Y)})" : "NO FIT");
        if (line != area.LastLine) { area.LastLine = line; Note(line); }

        void Try(float x, float y, float cell, string how, List<View> list)
        {
            if (x < pr.X - 8f || y < pr.Y - 8f || x + cols * cell > pr.X + pr.Width + 8f || y + rows * cell > pr.Y + pr.Height + 8f) return;
            // Some 80 items, spread over the tab, tell as much as all 576 of a full one.
            int score = 0, step = inv.Items.Count / 80 + 1, asked = 0;
            for (int n = 0; n < inv.Items.Count; n += step, asked++)
            {
                var i = inv.Items[n];
                float mx = x + (i.GridX + i.Width / 2f) * cell, my = y + (i.GridY + i.Height / 2f) * cell;
                foreach (var v in list)
                    if (MathF.Abs(v.Rect.X + v.Rect.Width / 2f - mx) < cell * 0.25f && MathF.Abs(v.Rect.Y + v.Rect.Height / 2f - my) < cell * 0.25f) { score++; break; }
            }
            if (best is null || score > best.Value.Score) best = new Fit(x, y, cell, score, Math.Min(asked, list.Count), how);
        }
    }

    // One control of the search. True when the whole panel has been seen.
    static bool Step(Search s)
    {
        if (!s.Todo.TryPop(out var at) || ++s.Seen > 6000) return true;
        var (node, parent, depth) = at;
        if (!node.Visible) return s.Todo.Count == 0;
        if (node.Tag == ItemViewTag)
        {
            if (parent is not null) s.Views.Add(new View(node.Rect, parent.NativeHandle, parent.Rect));
        }
        else if (depth > 0)
            foreach (var child in node.GetChildren()) s.Todo.Push((child, node, depth - 1));
        return s.Todo.Count == 0;
    }

    // Every frame, before the tooltip is drawn: has the hovered item's tooltip written again when it is not coloured for the picks.
    void Hovered(IClientContext ctx)
    {
        if (ctx.Game.Hover.HoveredItem is not { } h) { _hover = default; return; }
        if (_hover != h.EntityHandle) { _hover = h.EntityHandle; _hoverAt = Now; _asked = 0; _askAt = 0; _popupLogged = false; }
        double built = -1;
        nint own = 0;
        foreach (var p in _popups) if (p.Item == h.EntityHandle && p.At > built) (built, own) = (p.At, p.Handle);
        if (built < 0)
        {
            // Built while this mod was not looking (before it loaded): built again, it is announced.
            // The tooltip can come some frames after the hover: asked every frame until it is there to be written again.
            if (_asked >= 3 || Now < _askAt || Now - _hoverAt > 3) return;
            if (ctx.Game.Tooltips.InvalidateHoveredItemTooltip()) { _asked++; _askAt = Now + 0.25; }
            return;
        }
        if (_painted.TryGetValue(own, out var done) && done.Choice == _choice && done.Item == h.EntityHandle) return;
        if (ctx.Game.Ui.WrapControl(own) is not { ControlType: "ItemPopup" }) return;
        // Kept from before the picks changed: coloured as it stands, so it never shows plain, and written anew once for its size.
        if (TryPaint(ctx, h, own) is null || _redo == (own, _choice)) return;
        _redo = (own, _choice);
        ctx.Game.Tooltips.InvalidateHoveredItemTooltip();
    }

    // Where the hovered item's tooltip is, with the comparison ones built along with it. Colours its mod lines on the way.
    List<UiRect> PopupRects(IClientContext ctx)
    {
        var rects = new List<UiRect>();
        _tags = null;
        if (ctx.Game.Hover.HoveredItem is not { } h) return rects;

        double built = -1;
        nint own = 0;
        foreach (var p in _popups) if (p.Item == h.EntityHandle && p.At > built) (built, own) = (p.At, p.Handle);
        if (built >= 0)
            foreach (var p in _popups)
                if (p.Item == h.EntityHandle || Math.Abs(p.At - built) < TogetherSeconds) Add(p.Handle);
        if (!_popupLogged && (rects.Count > 0 ? _asked > 0 : built < 0 && Now - _hoverAt > 1.2) && _popupLines < 60)
        {
            _popupLogged = true;
            _popupLines++;
            Note($"tooltip \"{h.BaseName}\": {(rects.Count == 0 ? "NOT FOUND" : $"found after asking {_asked} time(s), {F((built - _hoverAt) * 1000)} ms after the hover")}");
        }
        if (rects.Count > 0 && own != 0)
        {
            if (_painted.TryGetValue(own, out var done) && done.Choice == _choice && done.Item == h.EntityHandle) _tags = done;
            if (_tags is { Labels.Count: > 0, Checked: false } tags) CheckRoom(ctx, h, own, tags);
        }
        return rects;

        void Add(nint handle)
        {
            if (ctx.Game.Ui.WrapControl(handle) is { ControlType: "ItemPopup", Visible: true } c && c.Rect is { Width: > 60f and < 2000f, Height: > 30f } r) rects.Add(r);
        }
    }

    Painted? TryPaint(IClientContext ctx, HoveredItemInfo item, nint popup, bool building = false)
    {
        try { return Paint(ctx, item, popup, building); }
        catch (Exception e)
        {
            Log($"tooltip colours failed: {e.GetType().Name} {e.Message}");
            return _painted[popup] = new Painted(item.EntityHandle, _choice);   // left as the game wrote it
        }
    }

    // Once per coloured tooltip: its lines, longer by the tier, must still be inside it.
    void CheckRoom(IClientContext ctx, HoveredItemInfo h, nint popup, Painted tags)
    {
        tags.Looks++;
        float Out()
        {
            if (ctx.Game.Ui.WrapControl(popup) is not { } root) return 0f;
            UiRect box = root.Rect;
            float most = 0f;
            foreach (nint handle in tags.Labels.Select(l => l.Label))
                if (ctx.Game.Ui.WrapControl(handle) is { Visible: true } label && label.Rect is { Height: > 5f } r && r.Y >= box.Y && r.Y < box.Y + box.Height)
                    most = MathF.Max(most, MathF.Max(box.X - r.X, r.X + r.Width - box.X - box.Width));
            return most;
        }
        if (tags.Looks < 3) return;   // laid out by now
        tags.Checked = true;
        float before = Out();
        if (before > 1f) ctx.Game.Ui.WrapControl(popup)?.UpdateLayout();
        if (_roomLines++ < 40 && (before > 1f || _roomLines < 6)) Note($"room \"{h.BaseName}\": {(before > 1f ? $"lines stuck out by {F(before)}, after a new layout {F(Out())}" : "lines fit")}");
    }

    // Colours the hovered item's mod lines: green = a pick, orange = a picked stat whose tier is too low. Done once per tooltip and
    // choice of picks, with the tier written behind the line; a tooltip coloured for other picks is first put back.
    Painted Paint(IClientContext ctx, HoveredItemInfo h, nint popup, bool building)
    {
        if (_painted.TryGetValue(popup, out var done))
        {
            if (done.Choice == _choice && done.Item == h.EntityHandle) return done;
            Unpaint(ctx, popup);
        }
        double began = Now;
        var made = _painted[popup] = new Painted(h.EntityHandle, _choice);
        if (_choices is not { Borders: true } choices || choices.Now.Picks.Count == 0 || !Wanted(h) || ctx.Game.Ui.WrapControl(popup) is not { } root) return made;

        var plain = new List<(IUiControl Label, string Text, List<TooltipInk.Segment> Lines)>();
        var details = new List<(IUiControl Label, string Text, TooltipInk.Detail Detail)>();
        int budget = 400;
        Gather(root, 8, ref budget);

        if (plain.Count + details.Count == 0 && (building || Now - _hoverAt < 0.5)) { _painted.Remove(popup); return made; }   // still being written

        // Each Alt label to the item's mod it describes: by the mod's name, or in order for the nameless ones.
        var mods = ctx.Game.Inventory.GetItemMods(h.EntityHandle).Where(m => m.Kind != ItemModKind.Hidden).ToList();
        var lines = new List<(string Text, string Shape, bool Good, int Tier, int Own, ItemModKind Kind)>();
        var texts = new Dictionary<ItemModKind, HashSet<string>>();   // what each kind but the explicit says, coloured or not
        foreach (var (label, text, d) in details)
        {
            int at = mods.FindIndex(m => d.Name.Length > 0 ? m.Name == d.Name : m.Kind != ItemModKind.Explicit);
            if (at < 0) continue;
            var mod = mods[at];
            mods.RemoveAt(at);
            if (mod.Kind != ItemModKind.Explicit)
            {
                if (!texts.TryGetValue(mod.Kind, out var said)) texts[mod.Kind] = said = [];
                foreach (string one in d.Lines) said.Add(TooltipInk.Plain(one));
            }
            if (!_table!.TryGet(mod.Id, h.ItemClassId, mod.Values, out _, out int tier, out int rank)) continue;
            if (!mod.IsCrafted && mod.Kind == ItemModKind.Explicit && _table.Learn(mod.Id, h.ItemClassId, mod.Values, d.Tier, rank))
            {
                Note($"tier of {mod.Id} on class {h.ItemClassId}: {(rank == ModTable.NoTier ? "unknown" : $"T{rank}")} -> the game says T{d.Tier}");
                _table.TryGet(mod.Id, h.ItemClassId, mod.Values, out _, out tier, out rank);
                _items.Clear();   // read again with the right tier
                _stamp++;
            }
            string[] body = d.Lines;
            bool any = false;
            for (int i = 0; i < body.Length; i++)
            {
                var groups = _table.GroupsOf(mod.Id, mod.Values, i, body.Length, TooltipInk.Values(body[i]));
                if (Judge(choices.Now, groups, tier, mod.Kind != ItemModKind.Explicit) is not { } good) continue;
                lines.Add((TooltipInk.Plain(body[i]), TooltipInk.Shape(body[i]), good, tier, rank, mod.Kind));
                body[i] = $"{(good ? GreenTag : OrangeTag)}{{{body[i]}}}";
                any = true;
            }
            if (any) Put(label, text, d.Head + "\n" + string.Join("\n", body));
        }
        if (lines.Count == 0) return made;
        int tiers = 0;

        foreach (var (label, text, segments) in plain)
        {
            // Implicit and enchant lines stand in labels of their own: such a line never takes the colour of an explicit one like it.
            var kind = ItemModKind.Explicit;
            foreach (var (other, said) in texts)
                if (segments.TrueForAll(s => said.Contains(TooltipInk.Plain(s.Text)))) { kind = other; break; }
            texts.Remove(kind);
            bool any = false;
            for (int i = 0; i < segments.Count; i++)
            {
                string line = TooltipInk.Plain(segments[i].Text), shape = TooltipInk.Shape(segments[i].Text);
                // The same text; else the same stat with another number, which two mods add up to.
                var hits = lines.Where(l => l.Kind == kind && l.Text == line).ToList();
                if (hits.Count == 0) hits = [.. lines.Where(l => l.Kind == kind && l.Shape == shape)];
                if (hits.Count > 0)
                {
                    bool good = hits.Any(l => l.Good);
                    var (_, _, _, tier, rank, _) = hits.Where(l => l.Good == good).MinBy(l => l.Tier);
                    string shown = tier == ModTable.NoTier ? "" : rank != tier && rank != ModTable.NoTier ? $"{TierTag}{{ (T{rank} > T{tier})}}" : $"{TierTag}{{ (T{tier})}}";
                    segments[i] = segments[i] with { Tag = good ? GreenTag : OrangeTag, After = shown };
                    if (shown.Length > 0) tiers++;
                    any = true;
                }
            }
            if (any) Put(label, text, TooltipInk.Join(segments));
        }
        if (_paintLines++ < 80)
            Note($"coloured \"{h.BaseName}\": {string.Join(" | ", lines.Select(l => $"{l.Text} {(l.Tier == ModTable.NoTier ? "no tier" : $"T{l.Tier}{(l.Own != l.Tier ? $" (mod is T{l.Own})" : "")}")} {(l.Good ? "green" : "orange")}"))}; {tiers} tiers, {made.Labels.Count} labels, {F((Now - began) * 1000)} ms");
        return made;

        void Gather(IUiControl c, int depth, ref int budget)
        {
            if (--budget <= 0) return;
            if (c.ControlType == "Label")
            {
                string text = c.Text ?? "";
                if (TooltipInk.Read(text) is { } d) details.Add((c, text, d));
                else if (TooltipInk.Split(text) is { } s) plain.Add((c, text, s));
            }
            if (depth <= 0) return;
            foreach (var k in c.GetChildren()) Gather(k, depth - 1, ref budget);
        }

        void Put(IUiControl label, string was, string put)
        {
            label.Text = put;
            made.Labels.Add((label.NativeHandle, was, put));
        }
    }

    // True: wanted and good enough. False: a picked stat with too low a tier. Null: not picked.
    static bool? Judge(Profile profile, byte[] groups, int tier, bool isImplicit)
    {
        if (isImplicit && !profile.Implicits) return null;
        bool? best = null;
        foreach (byte g in groups)
            if (profile.Picks.TryGetValue(g, out int lowest)) best = best == true || lowest == 0 || tier <= lowest;
        return best;
    }

    void Unpaint(IClientContext ctx, nint popup)
    {
        if (!_painted.Remove(popup, out var p)) return;
        foreach (var (handle, was, put) in p.Labels)
            try { if (ctx.Game.Ui.WrapControl(handle) is { ControlType: "Label" } label && label.Text == put) label.Text = was; }   // still ours
            catch (Exception) { }
    }

    // ---- drawing ----

    void Draw(IOverlayDraw ui)
    {
        if (_ctx is not { } ctx || _picker is not { } picker || _choices is null) return;
        var st = ui.State;
        if (st.DisplayHeight == 0) return;
        if (_size != (st.DisplayWidth, st.DisplayHeight))
        {
            // Another window size: the panels are somewhere else now.
            _size = (st.DisplayWidth, st.DisplayHeight);
            foreach (var area in _areas) area.Clear();
            return;
        }
        float k = st.DisplayHeight / 1600f;   // UI units to pixels
        _art!.LoadNext();
        if (_ghost > 0)   // the text is built and measured before the window is first opened
        {
            _ghost--;
            ui.BeginScreenDraw(OverlayDrawLayer.Background);
            try { picker.Paint(ui, default, 0f, 0f, k, 0, 0, ghost: true); picker.PaintOpener(ui, default, 0f, 0f, k, OpenerW, OpenerH, false, 0, ghost: true); }
            finally { ui.EndScreenDraw(); }
        }
        var screens = ctx.Game.Screens;
        bool inventory = screens.IsPanelOpen(GamePanel.Inventory) && !screens.IsPanelOpen(GamePanel.Cosmetics) && !screens.IsPanelOpen(GamePanel.EscapeMenu);
        bool stash = screens.IsPanelOpen(GamePanel.Stash) && !screens.IsPanelOpen(GamePanel.EscapeMenu) && screens.ActiveStashTab?.Index == _stash.Tab;
        if (!inventory && _open) ClosePicker();

        if (_inventory.Inventory == 0 && _stash.Inventory == 0) { _tags = null; return; }
        var popups = PopupRects(ctx);
        if (_inventory.Boxes.Count + _stash.Boxes.Count > 0)
        {
            ui.BeginScreenDraw(OverlayDrawLayer.Background);
            try
            {
                if (inventory) foreach (var b in _inventory.Boxes) Border(ui, b, k, popups);
                if (stash) foreach (var b in _stash.Boxes) Border(ui, b, k, popups);
            }
            finally { ui.EndScreenDraw(); }
        }
        if (!inventory || _inventory.PanelRect.Width <= 0f) return;

        UiRect panel = _inventory.PanelRect;
        int full = _inventory.Full + (stash ? _stash.Full : 0), partial = _inventory.Partial + (stash ? _stash.Partial : 0);
        if (_open)
        {
            // Between the stash and the inventory: the game still sees the mouse under an overlay window, so no gear may be behind it.
            UiRect at = new(MathF.Max(0f, (StashRight + panel.X - Picker.W) / 2f), PickerY, Picker.W, picker.Height);
            if (_pointer > 0) _pointer--;
            // The tooltip of an item in the bag or stash needs the room, but a text box in use stays: without it the game gets the keys.
            bool aside = _pointer == 0 && picker.Editing < 0 && !picker.Searching && Covered(at, popups);
            if (!aside) PaintPicker(ui, picker, at, k, full, partial);
        }
        UiRect button = new(panel.X + OpenerX, panel.Y + OpenerY, OpenerW, OpenerH);
        if (Covered(button, popups)) return;
        var press = Clicks(ui, "modfinder_opener", button, k);
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            if (picker.PaintOpener(ui, press, MathF.Round(button.X * k), MathF.Round(button.Y * k), k, OpenerW, OpenerH, _open, full + partial))
            {
                if (_open) ClosePicker(); else _open = true;
                Note(_open ? "picker opened" : "picker closed");
            }
        }
        finally { ui.EndScreenDraw(); }
    }

    void PaintPicker(IOverlayDraw ui, Picker picker, UiRect at, float k, int full, int partial)
    {
        var input = Clicks(ui, "modfinder_picker", at, k);
        if (input.IsHovered) _pointer = 10;
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try { picker.Paint(ui, input, MathF.Round(at.X * k), MathF.Round(at.Y * k), k, full, partial); }
        finally { ui.EndScreenDraw(); }
        if (picker.Editing >= 0) NameInput(ui, picker, input, at, k);
        else _typing = false;
        if (picker.Adding) SearchInput(ui, picker, at, k);
        if (picker.CloseAsked) { picker.CloseAsked = false; ClosePicker(); Note("picker closed"); }
    }

    static bool Covered(UiRect r, List<UiRect> popups)
    {
        foreach (var p in popups)
            if (p.X < r.X + r.Width && p.X + p.Width > r.X && p.Y < r.Y + r.Height && p.Y + p.Height > r.Y) return true;
        return false;
    }

    // An empty window that only takes the mouse. What it shows is drawn on the background layer, which every mod's windows
    // cover: an Endless Strand window opened over the picker hides it whole, and takes the clicks.
    static OverlayCanvasInput Clicks(IOverlayDraw ui, string id, UiRect at, float k)
    {
        float w = MathF.Round(at.Width * k), h = MathF.Round(at.Height * k);
        ui.SetNextWindowPos(MathF.Round(at.X * k), MathF.Round(at.Y * k), OverlayCond.Always);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowMinSize, 1f, 1f);
        ui.BeginWindow($"Mod Finder###{id}", Plain);
        try
        {
            var input = ui.BeginCanvas(id + "_canvas", w, h, 0u);
            ui.EndCanvas();
            return input;
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleVar(3);
        }
    }

    // The box a tab's new name is typed in. Enter, Done, or a click outside the picker ends it.
    void NameInput(IOverlayDraw ui, Picker picker, OverlayCanvasInput input, UiRect at, float k)
    {
        bool first = picker.EditFresh;
        picker.EditFresh = false;
        if (first) _typing = false;
        var (submitted, active) = TextBox(ui, "name", at, Picker.NameBox, k, picker.Font, ref picker.EditName, null, OverlayInputTextFlags.AutoSelectAll | OverlayInputTextFlags.EnterReturnsTrue, first, first);
        // Whether the box is active comes with the frames shown, not with every tick: some ticks in a row without it, and no click in the
        // picker just now, mean that the player clicked elsewhere.
        if (active) (_typing, _idle) = (true, 0);
        else if (input.LeftClicked || input.RightClicked) _idle = -IdleTicks;
        else _idle++;
        if (submitted || _typing && _idle > IdleTicks) { picker.FinishEdit(); _typing = false; }
    }

    // The search box of the stat list. It takes the keyboard only once it is clicked.
    void SearchInput(IOverlayDraw ui, Picker picker, UiRect at, float k)
    {
        UiRect box = Picker.SearchBox with { Width = Picker.SearchBox.Width - 42f };
        string was = picker.Search;
        bool fresh = picker.SearchFresh;
        picker.SearchFresh = false;
        (_, bool active) = TextBox(ui, "search", at, box, k, picker.Font, ref picker.Search, Texts.T("search"), OverlayInputTextFlags.None, false, fresh);
        _searchIdle = active ? 0 : _searchIdle + 1;
        picker.Searching = active || picker.Searching && _searchIdle <= IdleTicks;
        if (fresh) picker.Search = was;   // what the box still held from before
        else if (picker.Search != was) (picker.Category, picker.Page) = (0, 0);
    }

    // A text box in a window of its own over the picker. The game gets no keys while it is active.
    static (bool Submitted, bool Active) TextBox(IOverlayDraw ui, string id, UiRect at, UiRect box, float k, OverlayFontHandle font, ref string text, string? hint, OverlayInputTextFlags flags, bool focus, bool force)
    {
        float px = MathF.Max(12f, MathF.Round(24f * k)), w = box.Width * k, h = box.Height * k;
        ui.SetNextWindowPos(MathF.Round((at.X + box.X) * k), MathF.Round((at.Y + box.Y) * k), OverlayCond.Always);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowMinSize, 1f, 1f);
        ui.PushStyleVar(OverlayStyleVar.FramePadding, 8f * k, MathF.Max(0f, (h - px) / 2f));
        ui.PushStyleColor(OverlayStyleColor.FrameBg, 0u);
        ui.PushStyleColor(OverlayStyleColor.Text, OverlayColors.Rgba(255, 246, 228));
        ui.PushStyleColor(OverlayStyleColor.TextDisabled, OverlayColors.Rgba(168, 150, 128));
        ui.BeginWindow($"Mod Finder###modfinder_{id}", OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoScrollbar
            | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground | OverlayWindowFlags.NoSavedSettings
            | (focus ? OverlayWindowFlags.None : OverlayWindowFlags.NoFocusOnAppearing));
        try
        {
            ui.PushFont(font, px);
            if (focus) ui.SetKeyboardFocusHere();
            ui.SetNextItemWidth(w);
            bool submitted = ui.InputText($"##modfinder_{id}_box", ref text, hint, 64, flags, force).Submitted;
            bool active = ui.IsItemActive();
            ui.PopFont();
            return (submitted, active);
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(3);
            ui.PopStyleVar(4);
        }
    }

    // Gold: everything picked is there. Green: enough of it. The rest of the rare and magic gear is shaded.
    void Border(IOverlayDraw ui, Box b, float k, List<UiRect> popups)
    {
        bool covered = Covered(new UiRect(b.X, b.Y, b.W, b.H), popups);
        if (b.Mark == Mark.Other)
        {
            if (!_choices!.Dim) return;
            (float X0, float Y0, float X1, float Y1) all = (b.X * k + 1f, b.Y * k + 1f, (b.X + b.W) * k - 1f, (b.Y + b.H) * k - 1f);
            if (!covered) { ui.DrawRect(all.X0, all.Y0, all.X1, all.Y1, Dark, true, 0f, 0f); return; }
            List<(float X0, float Y0, float X1, float Y1)> parts = [all];
            foreach (var p in popups) parts = [.. parts.SelectMany(s => Outside(s, p.X * k, p.Y * k, (p.X + p.Width) * k, (p.Y + p.Height) * k))];
            foreach (var s in parts) ui.DrawRect(s.X0, s.Y0, s.X1, s.Y1, Dark, true, 0f, 0f);
            return;
        }
        int picks = _choices!.Now.Picks.Count;
        bool gold = b.Mark == Mark.Full && picks > 1;
        uint ink = gold ? Gold : Green;
        float t = MathF.Max(1.5f, (gold ? 4f : 3f) * k), o = t / 2f + 1f;
        float x0 = b.X * k + o, y0 = b.Y * k + o, x1 = (b.X + b.W) * k - o, y1 = (b.Y + b.H) * k - o;
        if (!covered)
        {
            ui.DrawRect(x0, y0, x1, y1, Shade, false, t + 2f, 0f);
            if (gold) ui.DrawRect(x0 + t, y0 + t, x1 - t, y1 - t, Glow, false, t * 1.5f, 0f);
            ui.DrawRect(x0, y0, x1, y1, ink, false, t, 0f);
            if (picks > 1 && b.Cell >= 60f) _picker!.Tag(ui, k, b.X + b.W - 42f, b.Y + b.H - 27f, 38f, 23f, $"{b.Have}/{picks}", ink);
            return;
        }
        // Partly under a tooltip: only the parts of each side that stick out.
        float e = t / 2f;
        Side(ui, x0 - e, y0, x1 + e, y0, t, k, ink, popups);
        Side(ui, x0 - e, y1, x1 + e, y1, t, k, ink, popups);
        Side(ui, x0, y0, x0, y1, t, k, ink, popups);
        Side(ui, x1, y0, x1, y1, t, k, ink, popups);
    }

    // What is left of a rectangle outside another one.
    static IEnumerable<(float, float, float, float)> Outside((float X0, float Y0, float X1, float Y1) s, float l, float u, float r, float d)
    {
        if (l >= s.X1 || r <= s.X0 || u >= s.Y1 || d <= s.Y0) { yield return s; yield break; }
        if (u > s.Y0) yield return (s.X0, s.Y0, s.X1, u);
        if (d < s.Y1) yield return (s.X0, d, s.X1, s.Y1);
        float top = MathF.Max(u, s.Y0), low = MathF.Min(d, s.Y1);
        if (l > s.X0) yield return (s.X0, top, l, low);
        if (r < s.X1) yield return (r, top, s.X1, low);
    }

    static void Side(IOverlayDraw ui, float x0, float y0, float x1, float y1, float t, float k, uint ink, List<UiRect> popups)
    {
        bool flat = y0 == y1;
        var parts = new List<(float A, float B)> { flat ? (x0, x1) : (y0, y1) };
        foreach (var p in popups)
        {
            float l = p.X * k - 2f, r = (p.X + p.Width) * k + 2f, u = p.Y * k - 2f, d = (p.Y + p.Height) * k + 2f;
            if (flat ? y0 < u || y0 > d : x0 < l || x0 > r) continue;
            (float a, float b) = flat ? (l, r) : (u, d);
            parts = [.. parts.SelectMany(s => new[] { (s.A, MathF.Min(s.B, a)), (MathF.Max(s.A, b), s.B) }).Where(s => s.Item2 - s.Item1 > 0.5f)];
        }
        foreach (var (a, b) in parts)
            if (flat) ui.DrawLine(a, y0, b, y0, ink, t);
            else ui.DrawLine(x0, a, x0, b, ink, t);
    }

    void Log(string text) => _ctx?.Logger.Info(text);
    // What the mod saw and did, for finding out why something looks wrong: an empty file trace.txt beside choices.txt turns it on.
    void Note(string text) { if (_trace) Log(text); }
    static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
