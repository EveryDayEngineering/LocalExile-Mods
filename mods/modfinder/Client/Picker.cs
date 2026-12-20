using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ModFinder.Client;

/// <summary>The picker window's contents, in its own units (W x H), drawn on a screen layer and hit-tested here.
/// Drawn with the game's own window art; plain boxes until that is loaded.</summary>
public sealed class Picker(Choices choices, Art art, Action<string> changed, Action languageChanged)
{
    public const float W = 850f;
    /// <summary>As tall as what it shows: the whole list, or the picks.</summary>
    public float Height => Adding ? 818f : ListY + (choices.Now.Picks.Count / 2 + 1) * PickStep + 107f;
    const float TitleH = 109f, Pad = 24f, ListY = 263f, PickStep = 50f, PickH = 46f, ChipW = 86f, IconSide = 31f, TabsY = 160f, TabMax = 166f;
    const float MeasureWrap = 98765f;   // a wrap width never reached: it only keeps our sizes apart from other mods' same texts

    /// <summary>Profile tab colours, like the ones a stash tab can have.</summary>
    public static readonly uint[] TabColors =
    [
        OverlayColors.Rgba(120, 150, 235), OverlayColors.Rgba(215, 75, 60), OverlayColors.Rgba(90, 185, 95), OverlayColors.Rgba(214, 164, 66),
        OverlayColors.Rgba(168, 108, 218), OverlayColors.Rgba(70, 176, 182), OverlayColors.Rgba(228, 124, 52), OverlayColors.Rgba(156, 136, 112),
    ];

    static readonly uint Gold = OverlayColors.Rgba(244, 192, 118), Parch = OverlayColors.Rgba(214, 190, 158), Dim = OverlayColors.Rgba(168, 150, 128),
        White = OverlayColors.Rgba(255, 246, 228), Rim = OverlayColors.Rgba(112, 76, 40), Back = OverlayColors.Rgba(14, 10, 8, 250), Ink = OverlayColors.Rgba(38, 20, 8),
        Plain = OverlayColors.Rgba(34, 22, 16, 255), PlainHover = OverlayColors.Rgba(58, 36, 24, 255), PlainLit = OverlayColors.Rgba(70, 44, 22, 255), Green = OverlayColors.Rgba(90, 235, 105),
        Full = 0xFFFFFFFFu, Rest = OverlayColors.Rgba(190, 190, 190), Faded = OverlayColors.Rgba(150, 150, 150);

    enum Look { Button, Toggle }

    public OverlayFontHandle Font, TitleFont;
    public bool CloseAsked;
    /// <summary>The profile being renamed, or -1.</summary>
    public int Editing = -1;
    public string EditName = "";
    public bool EditFresh;
    /// <summary>Where the name box goes while renaming, in the window's units.</summary>
    public static readonly UiRect NameBox = new(Pad, 172f, 270f, 42f);
    /// <summary>The list of all stats is open, in place of the picks.</summary>
    public bool Adding;
    /// <summary>What is typed in the search box; Fresh: the box has to take it over. Searching: the keyboard is in it.</summary>
    public string Search = "";
    public bool SearchFresh, Searching;
    public int Category, Page;
    public static readonly UiRect SearchBox = new(Pad, 172f, 560f, 42f);
    long _removedAt;
    float _h;
    IOverlayDraw _ui = null!;
    OverlayCanvasInput _in;
    float _k, _ox, _oy;
    bool _ghost;
    bool Pretty => art.Ready;

    public void FinishEdit()
    {
        if (Editing < 0) return;
        var p = choices.Profiles[Editing];
        string name = Choices.Clean(EditName);
        if (name == (Editing + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)) name = "";
        bool same = p.Name == name;
        p.Name = name;
        int was = Editing;
        Editing = -1;
        if (!same) changed($"tab {was + 1} named \"{name}\"");
    }

    /// <summary>Draws the window with its corner at (ox, oy) pixels. Ghost: invisible, only so the overlay builds and measures the text.</summary>
    public void Paint(IOverlayDraw ui, OverlayCanvasInput input, float ox, float oy, float k, int full, int partial, bool ghost = false)
    {
        (_ui, _in, _ox, _oy, _k, _ghost) = (ui, ghost ? default : input, ox, oy, k, ghost);
        _h = Height;
        float foot = _h - 90f;
        Frame();
        Text(292f, 62f, 46f, 268f, 37f, Pretty ? Ink : Gold, Texts.T("title"), 0.5f, TitleFont.IsValid ? TitleFont : Font, Pretty ? OverlayColors.Rgba(255, 226, 160, 120) : 0xC0000000u);
        if (Close(W - 62f, 60f)) CloseAsked = true;
        Tabs();
        var now = choices.Now;
        int picks = now.Picks.Count;
        if (Adding) AddList(now);
        else
        {
            if (Editing >= 0) EditRow(); else NeedRow(now, picks);
            Picked(now);
        }

        if (ghost)
            foreach (string key in ModTable.Keys)
            {
                Text(0f, 0f, 45f, 400f, 22f, White, Texts.T(key), 0f);
                Text(0f, 0f, 45f, 400f, 23f, White, Texts.Short(key), 0f);
            }

        // Footer: what matches, clear, dimming, on and off, language.
        Text(Pad, foot, 40f, 250f, 22f, picks > 0 ? Green : Dim, Texts.T("found", full, partial), 0f);
        if (picks > 0 && Button(282f, foot, 108f, 40f, Texts.T("clear"), Look.Button, Gold)) { now.Picks.Clear(); changed("cleared"); }
        if (Button(396f, foot, 196f, 40f, Texts.T(choices.Dim ? "dimOn" : "dimOff"), Look.Toggle, choices.Dim ? White : Dim, choices.Dim))
        {
            choices.Dim = !choices.Dim;
            changed($"dim {(choices.Dim ? "on" : "off")}");
        }
        if (Button(598f, foot, 152f, 40f, Texts.T(choices.Borders ? "on" : "off"), Look.Toggle, choices.Borders ? White : Dim, choices.Borders))
        {
            choices.Borders = !choices.Borders;
            changed($"finder {(choices.Borders ? "on" : "off")}");
        }
        if (Button(756f, foot, 70f, 40f, Texts.Labels[Texts.Language], Look.Button, Gold))
        {
            Texts.Language = (Texts.Language + 1) % Texts.Codes.Length;
            languageChanged();
            changed($"language {Texts.Codes[Texts.Language]}");
        }
        Text(60f, _h - 42f, 30f, W - 120f, 19f, Parch, Texts.T(Adding ? "hintAdd" : "hint"), 0.5f);
    }

    // The profiles, drawn with the game's stash tab art in each one's colour.
    void Tabs()
    {
        float x = Pad;
        for (int i = 0; i < Choices.ProfileCount; i++)
        {
            bool on = i == choices.Active;
            string name = i == Editing ? Choices.Clean(EditName) is { Length: > 0 } typed ? typed : (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : choices.NameOf(i);
            float size = 22f, w = Math.Clamp(WidthOf(name, size) + 42f, 62f, TabMax), h = on ? 46f : 40f, y = TabsY - h;
            bool over = Over(x, y, w - 6f, h);
            uint tint = Shade(TabColors[choices.Profiles[i].Color], on ? 1f : over ? 0.75f : 0.5f);
            if (!Pretty) { Box(x, y, w - 4f, h, tint, true, 5f); }
            else if (!_ghost)
            {
                float e = 24f;
                Sprite("TabLabelMiddle", x + e, y, w - 2f * e, h, tint);
                Sprite("TabLabelLeft", x, y, e, h, tint);
                Sprite("TabLabelRight", x + w - e, y, e, h, tint);
            }
            Text(x + 16f, y + 2f, h, w - 32f, size, on || over ? White : Parch, name, 0.5f);
            if (over && _in.RightClicked)
            {
                FinishEdit();
                CloseAdding();
                (Editing, EditName, EditFresh) = (i, choices.NameOf(i), true);
                if (!on) { choices.Active = i; changed($"profile {i + 1}"); }
            }
            else if (over && _in.LeftClicked && i != Editing)
            {
                FinishEdit();
                if (!on) { choices.Active = i; changed($"profile {i + 1}"); }
            }
            x += w - 6f;
        }
        Box(Pad, TabsY, W - 2f * Pad, 2.5f, TabColors[choices.Now.Color], true, 0f);
    }

    // While renaming: the name box (an overlay text box over NameBox), the colours, done.
    void EditRow()
    {
        const float y = 172f;
        Box(NameBox.X, y, NameBox.Width, NameBox.Height, Back, true, 3f);
        Box(NameBox.X, y, NameBox.Width, NameBox.Height, Gold, false, 3f);
        var p = choices.Profiles[Editing];
        for (int c = 0; c < TabColors.Length; c++)
        {
            float x = 312f + c * 45f;
            bool over = Over(x, y, 42f, 42f);
            Box(x + 3f, y + 3f, 36f, 36f, TabColors[c], true, 3f);
            if (p.Color == c || over) Box(x + 1f, y + 1f, 40f, 40f, p.Color == c ? White : Gold, false, 3f);
            if (over && _in.LeftClicked && p.Color != c) { p.Color = c; changed($"tab {Editing + 1} color {c}"); }
        }
        if (Button(690f, y, 136f, 42f, Texts.T("done"), Look.Button, Gold)) FinishEdit();
    }

    // How many picks an item needs, implicits.
    void NeedRow(Profile now, int picks)
    {
        const float y = 172f, h = 42f;
        int need = now.NeedNow;
        if (picks > 0)
        {
            Text(Pad, y, h, 290f, 23f, Parch, Texts.T("need"), 0f);
            if (Button(322f, y, 44f, h, "-", Look.Button, need > 1 ? White : Dim) && need > 1) { now.Need = need - 1; changed($"need {now.Need} of {picks}"); }
            Text(368f, y, h, 44f, 30f, Green, need.ToString(System.Globalization.CultureInfo.InvariantCulture), 0.5f);
            if (Button(414f, y, 44f, h, "+", Look.Button, need < picks ? White : Dim) && need < picks) { now.Need = need + 1; changed($"need {now.Need} of {picks}"); }
            Text(470f, y, h, 138f, 23f, Parch, Texts.T("of", picks), 0f);
        }
        else Text(Pad, y, h, 580f, 23f, Parch, Texts.T("none"), 0f);
        if (Button(616f, y, 210f, h, Texts.T(now.Implicits ? "impOn" : "impOff"), Look.Toggle, now.Implicits ? White : Dim, now.Implicits))
        {
            now.Implicits = !now.Implicits;
            changed($"implicits {(now.Implicits ? "on" : "off")}");
        }
    }

    // The picked stats, two beside each other, and the button that opens the whole list.
    void Picked(Profile now)
    {
        const float cell = 397f, gap = 8f;
        Text(Pad, 222f, 28f, W - 2f * Pad, 22f, Gold, Texts.T("picks"), 0.5f, TitleFont.IsValid ? TitleFont : Font, 0xC0000000u);
        Box(Pad + 8f, 251f, W - 2f * Pad - 16f, 1.5f, Rim, true, 0f);
        int at = 0;
        foreach (int g in ModTable.Categories[0].Groups)
        {
            if (!now.Picks.TryGetValue(g, out int tier)) continue;
            float x = Pad + at % 2 * (cell + gap), y = ListY + at / 2 * PickStep;
            at++;
            bool over = Over(x, y, cell, PickH);
            Slab(x, y, cell, PickH, true, over);
            Icon(g, x + 9f, y + (PickH - IconSide) / 2f, Gold, Full);
            float cx = x + cell - 46f - ChipW - 6f, tx = x + IconSide + 17f, room = cx - 8f - tx;
            string name = Texts.T(ModTable.Keys[g]);
            Text(tx, y, PickH, room, 23f, White, WidthOf(name, 23f) <= room ? name : Texts.Short(ModTable.Keys[g]), 0f);
            TierArrows(now, g, tier, cx, y, PickH);
            // A second click at once would take the pick that moved up into this place.
            if (Close(x + cell - 41f, y + (PickH - 30f) / 2f, 30f) && Environment.TickCount64 - _removedAt > 350)
            {
                _removedAt = Environment.TickCount64;
                now.Picks.Remove(g);
                changed($"{ModTable.Keys[g]} off");
                return;
            }
        }
        if (Button(Pad + at % 2 * (cell + gap), ListY + at / 2 * PickStep, cell, PickH, Texts.T("add"), Look.Button, Gold))
        {
            FinishEdit();
            (Adding, Page) = (true, 0);
        }
    }

    // Every stat there is: a search box, the categories on the left, and what they hold.
    void AddList(Profile now)
    {
        Box(SearchBox.X, SearchBox.Y, SearchBox.Width, SearchBox.Height, Back, true, 3f);
        Box(SearchBox.X, SearchBox.Y, SearchBox.Width, SearchBox.Height, Searching || Search.Length > 0 ? Gold : Rim, false, 3f);
        if (Search.Length > 0 && Close(SearchBox.X + SearchBox.Width - 36f, SearchBox.Y + 6f, 30f)) SetSearch("");
        Text(592f, SearchBox.Y, SearchBox.Height, 92f, 20f, Green, Texts.T("picked", now.Picks.Count), 0.5f);
        if (Button(690f, SearchBox.Y, 136f, SearchBox.Height, Texts.T("done"), Look.Button, Gold)) CloseAdding();

        const float top = 228f, step = 49f, h = 45f, left = 222f, cell = 298f, gap = 8f;
        var cats = ModTable.Categories;
        for (int c = 0; c < cats.Length; c++)
        {
            float y = top + c * step;
            bool over = Over(Pad, y, 190f, h), lit = c == Category;
            Slab(Pad, y, 190f, h, lit, over);
            Text(Pad + 8f, y, h, 174f, 21f, lit ? White : over ? Gold : Parch, Texts.T(cats[c].Key), 0.5f);
            if (over && _in.LeftClicked) { (Category, Page) = (c, 0); SetSearch(""); }
        }

        int[] found = [.. cats[Category].Groups.Where(g => Texts.Found(ModTable.Keys[g], Search))];
        if (found.Length == 0) Text(left, top, h, 2f * cell, 22f, Dim, Texts.T("nothing"), 0.5f);
        const int rows = 10;
        int each = found.Length > 2 * rows ? 2 * rows - 2 : 2 * rows, pages = Math.Max(1, (found.Length + each - 1) / each);
        if (_in.Wheel != 0f) Page -= Math.Sign(_in.Wheel);
        Page = Math.Clamp(Page, 0, pages - 1);
        for (int n = Page * each; n < Math.Min(found.Length, (Page + 1) * each); n++)
        {
            int g = found[n], at = n - Page * each;
            float x = left + at % 2 * (cell + gap), y = top + at / 2 * step;
            bool on = now.Picks.ContainsKey(g), over = Over(x, y, cell, h);
            Slab(x, y, cell, h, on, over);
            Icon(g, x + 9f, y + (h - IconSide) / 2f, on ? Gold : Rim, on ? Full : over ? Rest : Faded);
            Text(x + IconSide + 17f, y, h, cell - IconSide - 27f, 22f, on ? White : over ? Gold : Parch, Texts.T(ModTable.Keys[g]), 0f);
            if (!over || !_in.LeftClicked) continue;
            if (!now.Picks.Remove(g)) now.Picks[g] = 0;
            changed($"{ModTable.Keys[g]} {(on ? "off" : "on")}");
        }
        if (pages < 2) return;
        float py = top + (rows - 1) * step, mid = left + cell + gap / 2f;
        if (Button(mid - 130f, py, 60f, h, "<", Look.Button, Page > 0 ? White : Dim)) Page = Math.Max(0, Page - 1);
        Text(mid - 66f, py, h, 132f, 21f, Parch, Texts.T("page", Page + 1, pages), 0.5f);
        if (Button(mid + 70f, py, 60f, h, ">", Look.Button, Page < pages - 1 ? White : Dim)) Page = Math.Min(pages - 1, Page + 1);
    }

    void SetSearch(string text) { if (Search != text) (Search, SearchFresh) = (text, true); }

    public void CloseAdding()
    {
        (Adding, Searching, Category, Page) = (false, false, 0, 0);
        SetSearch("");
    }

    void Icon(int g, float x, float y, uint rim, uint tint)
    {
        Box(x - 1.5f, y - 1.5f, IconSide + 3f, IconSide + 3f, rim, true, 0f);
        if (!_ghost) art.Icon(_ui, g, _ox + x * _k, _oy + y * _k, _ox + (x + IconSide) * _k, _oy + (y + IconSide) * _k, tint);
    }

    // "< T3+ >": left accepts worse tiers, right asks for better ones. Any, T6+ ... T2+, T1.
    void TierArrows(Profile now, int g, int tier, float x, float y, float h)
    {
        const float arrow = 18f;
        bool looser = Over(x, y, ChipW / 2f, h), stricter = Over(x + ChipW / 2f, y, ChipW / 2f + 9f, h);
        Chip(x + arrow, y + 7f, ChipW - 2f * arrow, h - 14f);
        Text(x - 2f, y, h, arrow, 24f, tier == 0 ? Rim : looser ? White : Gold, "<", 0.5f);
        Text(x + ChipW - arrow + 2f, y, h, arrow, 24f, tier == 1 ? Rim : stricter ? White : Gold, ">", 0.5f);
        Text(x + arrow + 2f, y, h, ChipW - 2f * arrow - 4f, 19f, tier == 0 ? Dim : Gold, TierText(tier), 0.5f);
        if (!_in.LeftClicked || !(looser || stricter)) return;
        int next = stricter ? tier == 0 ? Profile.WorstTier : Math.Max(1, tier - 1) : tier is 0 or Profile.WorstTier ? 0 : tier + 1;
        if (next == tier) return;
        now.Picks[g] = next;
        changed($"{ModTable.Keys[g]} lowest tier {next}");
    }

    static string TierText(int tier) => tier == 0 ? Texts.T("any") : tier == 1 ? "T1" : $"T{tier}+";

    /// <summary>A small dark tag with a number or a tier, at a spot in UI units.</summary>
    public void Tag(IOverlayDraw ui, float k, float x, float y, float w, float h, string text, uint ink)
    {
        (_ui, _in, _ox, _oy, _k, _ghost) = (ui, default, 0f, 0f, k, false);
        Box(x, y, w, h, OverlayColors.Rgba(10, 7, 5, 235), true, 2f);
        Box(x, y, w, h, ink, false, 2f);
        Text(x + 2f, y, h, w - 4f, h * 0.82f, ink, text, 0.5f);
    }

    /// <summary>The button on the inventory.</summary>
    public bool PaintOpener(IOverlayDraw ui, OverlayCanvasInput input, float ox, float oy, float k, float w, float h, bool open, int found, bool ghost = false)
    {
        (_ui, _in, _ox, _oy, _k, _ghost) = (ui, ghost ? default : input, ox, oy, k, ghost);
        bool live = choices.Borders && choices.Now.Picks.Count > 0;
        return Button(0f, 0f, w, h, live ? $"{Texts.T("title")}: {found}" : Texts.T("title"), open ? Look.Toggle : Look.Button, live ? White : Gold, open);
    }

    // ---- pieces ----

    // The Inventory panel's title bar, a dark cloth, carved sides and the engraved bar at the bottom.
    void Frame()
    {
        if (!Pretty)
        {
            Box(0f, 0f, W, _h, Back, true, 6f);
            Box(1.5f, 1.5f, W - 3f, _h - 3f, Rim, false, 6f);
            return;
        }
        if (_ghost) return;
        Box(-3f, 30f, W + 6f, _h - 27f, OverlayColors.Rgba(0, 0, 0, 150), true, 4f);
        const float tile = 256f, top = 100f;
        for (float y = top; y < _h; y += tile)
            for (float x = 0f; x < W; x += tile)
            {
                float tw = MathF.Min(tile, W - x), th = MathF.Min(tile, _h - y);
                Sprite("Background1", x, y, tw, th, Full, 0f, tw / tile, 0f, th / tile);
            }
        for (float y = top; y < _h - 20f; y += 64f)
        {
            float part = MathF.Min(64f, _h - 20f - y);
            Sprite("OrnateRight", W - 10f, y, 10f, part, Full, 0f, 1f, 0f, part / 64f);
            Sprite("OrnateRight", 0f, y, 10f, part, Full, 1f, 0f, 0f, part / 64f);
        }
        Sprite("PanelFrameBottom", -6f, _h - 50f, W + 12f, 50f, Full);
        Sprite("PanelTitleBar", 0f, 0f, W, TitleH, Full);
    }

    bool Close(float x, float y, float side = 41f)
    {
        bool over = Over(x, y, side, side);
        if (Pretty) { if (!_ghost) Sprite(over ? "ButtonCloseHover" : "ButtonCloseNormal", x, y, side, side, Full); }
        else { Box(x, y, side, side, over ? PlainHover : Plain, true, 4f); Text(x, y, side, side, 22f, White, "X", 0.5f); }
        return over && _in.LeftClicked;
    }

    bool Button(float x, float y, float w, float h, string text, Look look, uint ink, bool lit = false)
    {
        bool over = Over(x, y, w, h);
        if (!Pretty) { Box(x, y, w, h, over ? PlainHover : lit ? PlainLit : Plain, true, 4f); Box(x, y, w, h, lit ? Gold : Rim, false, 4f); }
        else if (look == Look.Button) Bar(over ? "ButtonGenericHover" : "ButtonGenericNormal", x, y, w, h, Full);
        else Bar(lit ? "CheckBoxChecked2" : "CheckBoxUnchecked2", x, y, w, h, over || lit ? Full : Rest);
        Text(x + 9f, y, h, w - 18f, 22f, over ? White : ink, text, 0.5f);
        return over && _in.LeftClicked;
    }

    // One stat's row: the game's dark plate, or its lit toggle when picked.
    void Slab(float x, float y, float w, float h, bool on, bool over)
    {
        if (!Pretty) { Box(x, y, w, h, on ? PlainLit : over ? PlainHover : Plain, true, 4f); if (on) Box(x, y, w, h, Gold, false, 4f); return; }
        if (on) { Bar("CheckBoxChecked2", x, y, w, h, over ? Full : OverlayColors.Rgba(225, 225, 225)); return; }
        if (_ghost) return;
        // Ends at their own shape, the middle stretched.
        const float end = 20f / 269f;
        uint tint = over ? Full : Rest;
        float e = 20f * h / 73f;
        Sprite("ButtonBackground", x, y, e, h, tint, 0f, end);
        Sprite("ButtonBackground", x + e, y, w - 2f * e, h, tint, end, 1f - end);
        Sprite("ButtonBackground", x + w - e, y, e, h, tint, 1f - end, 1f);
    }

    void Chip(float x, float y, float w, float h)
    {
        if (!Pretty) { Box(x, y, w, h, Back, true, 3f); Box(x, y, w, h, Rim, false, 3f); return; }
        if (_ghost) return;
        Sprite("FourDropPanel", x, y, 8f, h, Full, 0f, 0.25f);
        Sprite("FourDropPanel", x + 8f, y, w - 16f, h, Full, 0.25f, 0.75f);
        Sprite("FourDropPanel", x + w - 8f, y, 8f, h, Full, 0.75f, 1f);
    }

    // A three-part bar (Left, Middle, Right), scaled to its height.
    void Bar(string name, float x, float y, float w, float h, uint tint)
    {
        if (_ghost) return;
        float e = MathF.Min(w / 2f, 32f * h / 58f);
        Sprite(name + "Middle", x + e, y, w - 2f * e, h, tint);
        Sprite(name + "Left", x, y, e, h, tint);
        Sprite(name + "Right", x + w - e, y, e, h, tint);
    }

    // Edges land on whole pixels, so neighbouring parts meet without a seam.
    void Sprite(string name, float x, float y, float w, float h, uint tint, float u0 = 0f, float u1 = 1f, float v0 = 0f, float v1 = 1f)
    {
        float x0 = MathF.Round(_ox + x * _k), x1 = MathF.Round(_ox + (x + w) * _k), y0 = MathF.Round(_oy + y * _k), y1 = MathF.Round(_oy + (y + h) * _k);
        if (x1 > x0 && y1 > y0) art.Draw(_ui, name, x0, y0, x1, y1, tint, u0, u1, v0, v1);
    }

    bool Over(float x, float y, float w, float h) =>
        _in.IsHovered && _in.MouseX >= x * _k && _in.MouseX < (x + w) * _k && _in.MouseY >= y * _k && _in.MouseY < (y + h) * _k;

    void Box(float x, float y, float w, float h, uint colour, bool filled, float round)
    {
        if (_ghost) return;
        _ui.DrawRect(_ox + x * _k, _oy + y * _k, _ox + (x + w) * _k, _oy + (y + h) * _k, colour, filled, MathF.Max(1f, 1.5f * _k), round * _k);
    }

    const float MinText = 12f, TightText = 10f;   // pixels: small screens keep readable text; only a line that would not fit goes lower

    // LECE remembers one size per text and wrap width, whatever the font size: so each size and font asks with its own wrap width.
    OverlayVec2 Measure(string text, float px, OverlayFontHandle font)
    {
        _ui.PushFont(font, px);
        var got = _ui.CalcTextSize(text, MeasureWrap + px * 8f + font.Id % 8);
        _ui.PopFont();
        return got;
    }

    float WidthOf(string text, float size) => Measure(text, MathF.Max(MinText, MathF.Round(size * _k)), Font).X / _k;

    static uint Shade(uint abgr, float f) => (abgr & 0xFF000000u) | ((uint)(((abgr >> 16) & 255) * f) << 16) | ((uint)(((abgr >> 8) & 255) * f) << 8) | (uint)((abgr & 255) * f);

    void Text(float x, float y, float h, float maxW, float size, uint colour, string text, float align) => Text(x, y, h, maxW, size, colour, text, align, Font, 0xC0000000u);

    // One line, at its real pixel size, made smaller only when it would not fit; vertically centred in h.
    void Text(float x, float y, float h, float maxW, float size, uint colour, string text, float align, OverlayFontHandle font, uint shadow)
    {
        float px = MathF.Max(MinText, MathF.Round(size * _k)), room = maxW * _k;
        var got = Measure(text, px, font);
        for (int i = 0; i < 4 && got.X > room && px > TightText && got.X > 0f; i++)
        {
            px = MathF.Max(TightText, MathF.Min(px - 1f, MathF.Floor(px * room / got.X)));
            got = Measure(text, px, font);
        }
        float tx = MathF.Round(_ox + x * _k + (room - got.X) * align), ty = MathF.Round(_oy + y * _k + (h * _k - got.Y) / 2f);
        _ui.PushFont(font, px);
        if (_ghost) _ui.DrawText(tx, ty, 0x01FFFFFFu, text);
        else
        {
            _ui.DrawText(tx + 1f, ty + 1f, shadow, text);
            _ui.DrawText(tx, ty, colour, text);
        }
        _ui.PopFont();
    }
}
