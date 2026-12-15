using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalExile.Mods.SpectreManager;

/// <summary>The window's search, like the game's: a case-insensitive regular expression, or plain text while the text
/// is not a valid one (a half-typed "(" or "[").</summary>
public sealed class SpectreFilter
{
    Regex? _regex;

    public SpectreFilter(string text)
    {
        Text = text.Trim();
        try { _regex = Text.Length == 0 ? null : new Regex(Text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
        catch (ArgumentException) { _regex = null; }
    }

    public string Text { get; }

    public bool Matches(string name)
    {
        if (Text.Length == 0) return true;
        if (_regex is { } regex)
        {
            try { return regex.IsMatch(name); }
            // too slow once: plain text from now on, so a long library cannot wait 50 ms per name
            catch (RegexMatchTimeoutException) { _regex = null; }
        }
        return name.Contains(Text, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Shared constants and wire records for <c>spectremanager</c>, compiled into both the server and the client DLL.</summary>
public static class SpectreManagerProtocol
{
    public const string ModId = "spectremanager";
    public const string ChannelName = "spectremanager";
    public const string PanelUiPath = "Metadata/UI/Mods/SpectreManager/SpectreManager.ui";
    public const string PanelWindowId = "spectremanager_panel";
    public const string ToggleKeybindId = "spectremanager.toggle_panel";
    public const string StateType = nameof(SpectreManagerState);
    public const string InfoType = nameof(SpectreManagerInfo);

    public const string List = "list";
    public const string Lay = "lay";
    public const string Raise = "raise";
    public const string Unsummon = "unsummon";
    public const string Forget = "forget";
    public const string Favorite = "favorite";
    public const string Scope = "scope";
    public const string Info = "info";
}

/// <summary>One line of the info window: a stat, a skill's figure or (<see cref="Heading"/>) a skill's name; Base is the
/// spectre at its level alone, Summoned with the player's gem, supports, passives, gear and auras.</summary>
public sealed record SpectreInfoRow(string Name, string Base = "", string Summoned = "", bool Heading = false);

/// <summary>Server-to-client, answering <see cref="SpectreManagerProtocol.Info"/>: the stats, skills and modifiers of one
/// spectre, already worded. <see cref="Note"/> says what the Summoned column includes.</summary>
public sealed record SpectreManagerInfo(string Title, string Subtitle, IReadOnlyList<SpectreInfoRow> Stats,
    IReadOnlyList<SpectreInfoRow> Skills, IReadOnlyList<string> Modifiers, string Note = "");

public static class SpectreInfoWire
{
    public static string Json(SpectreManagerInfo info)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("title", info.Title);
            w.WriteString("subtitle", info.Subtitle);
            Rows("stats", info.Stats);
            Rows("skills", info.Skills);
            w.WriteStartArray("modifiers");
            foreach (string line in info.Modifiers) w.WriteStringValue(line);
            w.WriteEndArray();
            w.WriteString("note", info.Note);
            w.WriteEndObject();

            void Rows(string name, IReadOnlyList<SpectreInfoRow> rows)
            {
                w.WriteStartArray(name);
                foreach (var r in rows)
                {
                    w.WriteStartObject();
                    w.WriteString("name", r.Name);
                    w.WriteString("base", r.Base);
                    w.WriteString("summoned", r.Summoned);
                    w.WriteBoolean("heading", r.Heading);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}

/// <summary>Client-to-server: <see cref="SpectreManagerProtocol.List"/>; lay, raise, forget or (un)favorite the spectre
/// numbered <see cref="Number"/> (as /spectres numbers them), checked against its monster type <see cref="Variety"/> so a
/// click on a stale page never hits another spectre; raise in place of the summoned spectre <see cref="Replace"/>
/// (0: none); unsummon the summoned spectre <see cref="Id"/>; <see cref="SpectreManagerProtocol.Scope"/>: the
/// character's library becomes <see cref="Value"/> ("character" or "account").</summary>
public sealed record SpectreManagerRequest(string Action, int Number = 0, uint Id = 0, uint Replace = 0, string Value = "", string Variety = "");

/// <summary>One library entry: its /spectres number, monster type and display name; for a corpse-item spectre, its stored
/// items and how many of them are free to lay; favorites come first.</summary>
public sealed record SpectreManagerEntry(int Number, string Name, bool Item = false, int Stored = 0, int Available = 0, string Model = "", bool Favorite = false, string Variety = "");

/// <summary>A spectre summoned now: its object id, name, model, and its library number (0: not in the library).</summary>
public sealed record SpectreManagerSummon(uint Id, string Name, string Model = "", int Number = 0, bool Favorite = false);

/// <summary>Server-to-client: the whole library, newest first, whose it is, and the result of the last action; the
/// spectres summoned now, whether Raise Spectre can be cast (socketed, usable, outside town) and how many it allows;
/// <see cref="Shared"/>: the library is the account's (else the character's). A long library comes in
/// <see cref="Parts"/> messages of one <see cref="Batch"/>, each with a slice of the entries (a message holds 64 KB).</summary>
public sealed record SpectreManagerState(IReadOnlyList<SpectreManagerEntry> Entries, string Scope, string Message, bool OpenPanel = false,
    IReadOnlyList<SpectreManagerSummon>? Summoned = null, bool CanRaise = false, int Limit = 0, bool Shared = false,
    long Batch = 0, int Part = 0, int Parts = 1);

/// <summary>The state message's JSON, and its split into parts that each fit one host ruleset message.</summary>
public static class SpectreStateWire
{
    /// <summary>Payload bytes per part: the LECE message holds 65,535 bytes with the envelope around the JSON.</summary>
    public const int MaxPartBytes = 60_000;

    public static string Json(SpectreManagerState state)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("entries");
            foreach (var e in state.Entries) WriteEntry(w, e);
            w.WriteEndArray();
            w.WriteString("scope", state.Scope);
            w.WriteString("message", state.Message);
            w.WriteBoolean("openPanel", state.OpenPanel);
            w.WriteStartArray("summoned");
            foreach (var s in state.Summoned ?? [])
            {
                w.WriteStartObject();
                w.WriteNumber("id", s.Id);
                w.WriteString("name", s.Name);
                w.WriteString("model", s.Model);
                w.WriteNumber("number", s.Number);
                w.WriteBoolean("favorite", s.Favorite);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteBoolean("canRaise", state.CanRaise);
            w.WriteNumber("limit", state.Limit);
            w.WriteBoolean("shared", state.Shared);
            w.WriteNumber("batch", state.Batch);
            w.WriteNumber("part", state.Part);
            w.WriteNumber("parts", state.Parts);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static void WriteEntry(Utf8JsonWriter w, SpectreManagerEntry e)
    {
        w.WriteStartObject();
        w.WriteNumber("number", e.Number);
        w.WriteString("name", e.Name);
        w.WriteBoolean("item", e.Item);
        w.WriteNumber("stored", e.Stored);
        w.WriteNumber("available", e.Available);
        w.WriteString("model", e.Model);
        w.WriteBoolean("favorite", e.Favorite);
        w.WriteString("variety", e.Variety);
        w.WriteEndObject();
    }

    static int EntryBytes(SpectreManagerEntry e)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer)) WriteEntry(w, e);
        return buffer.WrittenCount + 1;   // and its comma
    }

    /// <summary>The state as parts of one batch, each part's JSON at most <paramref name="maxBytes"/> (every part
    /// repeats the other fields; only the entries are sliced). At least one part.</summary>
    public static List<SpectreManagerState> Split(SpectreManagerState state, long batch, int maxBytes = MaxPartBytes)
    {
        int room = maxBytes - Encoding.UTF8.GetByteCount(Json(state with { Entries = [], Batch = batch, Part = 9999, Parts = 9999 }));
        var slices = new List<List<SpectreManagerEntry>> { new() };
        int used = 0;
        foreach (var e in state.Entries)
        {
            int size = EntryBytes(e);
            if (size > room) throw new ArgumentException($"entry {e.Number} alone is {size} bytes, over the {room} left in a part");
            if (used + size > room && slices[^1].Count > 0) { slices.Add([]); used = 0; }
            slices[^1].Add(e);
            used += size;
        }
        return [.. slices.Select((s, i) => state with { Entries = s, Batch = batch, Part = i, Parts = slices.Count })];
    }
}

/// <summary>Client side: puts a split state back together. Two pushes can interleave, so parts wait per batch;
/// batches count up, and one older than the last state shown is dropped.</summary>
public sealed class SpectreStateAssembler
{
    const int Pending = 4;   // unfinished batches kept (a lost part must not hold memory forever)
    long _shown = -1;
    readonly SortedDictionary<long, SortedDictionary<int, SpectreManagerState>> _batches = [];

    /// <summary>The whole state once its last missing part came, else null.</summary>
    public SpectreManagerState? Add(SpectreManagerState part)
    {
        if (part.Batch < _shown || part.Parts is < 1 or > 256 || part.Part < 0 || part.Part >= part.Parts
            || part.Entries is null || part.Entries.Count > 1024) return null;
        if (part.Parts <= 1) return Shown(part);
        if (!_batches.TryGetValue(part.Batch, out var parts))
        {
            _batches[part.Batch] = parts = [];
            while (_batches.Count > Pending) _batches.Remove(_batches.Keys.First());
        }
        if (parts.Count > 0 && parts.Values.First().Parts != part.Parts) return null;
        parts[part.Part] = part;
        if (parts.Count < part.Parts) return null;
        return Shown(part with { Entries = [.. parts.Values.SelectMany(p => p.Entries)], Part = 0, Parts = 1 });
    }

    SpectreManagerState Shown(SpectreManagerState state)
    {
        _shown = state.Batch;
        foreach (long older in _batches.Keys.Where(b => b <= _shown).ToList()) _batches.Remove(older);
        return state;
    }

    /// <summary>A new connection: its server counts batches from the start again.</summary>
    public void Reset()
    {
        _shown = -1;
        _batches.Clear();
    }
}
