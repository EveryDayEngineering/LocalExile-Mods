using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>One server-placed object shared by everyone in its instance (created once; the area replays it).</summary>
sealed class SharedObject(string type, int x, int y, IReadOnlyList<string> components, StateMachineData? states,
    int size, bool blocking)
{
    public string Type { get; } = type;
    public int X { get; } = x;
    public int Y { get; } = y;
    public IReadOnlyList<string> Components { get; } = components;
    public int Size { get; } = size;
    public bool Blocking { get; } = blocking;
    public uint Id { get; set; }
    public StateMachineData? States { get; set; } = states;
    public string? Model { get; init; }
    public bool Clickable { get; init; }
    public bool Opened { get; set; }
    public bool Removed { get; set; }

    public int Component(string name)
    {
        for (int i = 0; i < Components.Count; i++)
            if (Components[i] == name) return i;
        return -1;
    }

    public int State(string name)
    {
        if (States is not { Names: { } names } states) return 0;
        for (int i = 0; i < names.Count; i++)
            if (names[i] == name) return i < states.SharedStates.Count ? states.SharedStates[i] : 0;
        return 0;
    }
}

static class MirageObjects
{
    sealed record TypeInfo(IReadOnlyList<string> Components, StateMachineData? States, int Size, bool Blocking);

    static readonly ConcurrentDictionary<string, TypeInfo?> Types = new(StringComparer.Ordinal);

    static TypeInfo? Info(string type) => Types.GetOrAdd(type, static t =>
    {
        foreach (var (name, row) in ObjectTypes.All())
        {
            if (name != t) continue;
            int size = int.TryParse(row.Text("positioned_object_size"), out int s) ? s : 1;
            // Brackets reads nothing from the wire (the anomaly's, after its StateMachine: the indices stay).
            var components = ObjectTypes.Components(row).Where(c => c != "Brackets").ToList();
            return new TypeInfo(components, ObjectTypes.StateMachine(row, ObjectTypes.SharedStates()), size,
                ObjectTypes.Flag(row, "positioned_blocking") == true);
        }
        return null;
    });

    /// <summary>An object of a client .ot type, its states set; null when the client data lacks it.</summary>
    public static SharedObject? Describe(string type, int x, int y, bool clickable,
        params (string Name, int Value)[] states)
    {
        if (Info(type) is not { } info || !QuestObject.CanSerialize(info.Components, info.States is not null)) return null;
        var machine = info.States;
        if (machine is not null)
            foreach (var (name, value) in states) machine = machine.Set(name, value);
        return new SharedObject(type, x, y, info.Components, machine, info.Size, info.Blocking) { Clickable = clickable };
    }

    /// <summary>A Chests row (its own .ot path, with its parent's components and its own model).</summary>
    public static SharedObject? DescribeChest(string chest, int x, int y)
    {
        var row = ClientTables.TableOrEmpty("Chests").FirstOrDefault(r => r.Text("Id") == chest);
        if (row.Table is null) return null;
        string basis = row.Text("InheritsFrom") ?? "";
        if (Info(basis) is not { } info || !QuestObject.CanSerialize(info.Components, info.States is not null)) return null;
        string? model = row.Texts("AOFiles").FirstOrDefault();
        return new SharedObject(chest, x, y, info.Components, info.States, info.Size, info.Blocking)
        {
            Clickable = true,
            Model = string.IsNullOrEmpty(model) ? null : model,
        };
    }

    static QuestObject Quest(SharedObject obj) =>
        new(obj.X, obj.Y, obj.Components, Model: obj.Model, Opened: obj.Opened)
        {
            StateMachine = obj.States,
            InteractionFlags = obj.Clickable ? (byte)1 : (byte)0,
            Awake = true,
        };

    /// <summary>
    /// Creates the object for the instance through one player (the area replays it to the others): a quest object of its
    /// type, or <paramref name="body"/> (a portal, a beam). An id taken already (to list a portal first) is kept.
    /// </summary>
    public static async Task<bool> Create(Player player, SharedObject obj, string log, byte[]? body = null)
    {
        if (player.Closed || player.LeavingArea) return false;
        if (obj.Id == 0) obj.Id = player.TakeObjectId();
        uint id = obj.Id;
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(obj.Type), body ?? Quest(obj).Blob());
        bool sent = await SendWorldCreate(player, id, () => blob, log, wake: true, awaitBirth: false);
        if (sent && obj.Blocking)
            foreach (var member in Members(player)) Block(member, obj);
        return sent;
    }

    public static void Block(Player player, SharedObject obj)
    {
        if (obj.Blocking && !obj.Removed && obj.Id != 0) player.SetBlocker(obj.Id, obj.X, obj.Y, Math.Max(0, obj.Size - 1), null);
    }

    /// <summary>Sets states and sends the StateMachine update (recorded for later entrants).</summary>
    public static Task SetStates(Player player, SharedObject obj, params (string Name, int Value)[] states)
    {
        if (obj.States is not { } machine || obj.Id == 0 || obj.Removed) return Task.CompletedTask;
        foreach (var (name, value) in states) machine = machine.Set(name, value);
        obj.States = machine;
        int index = obj.Component("StateMachine");
        if (index < 0) return Task.CompletedTask;
        string log = $"0x02bc Mirage: {obj.Type[(obj.Type.LastIndexOf('/') + 1)..]} 0x{obj.Id:x} "
            + string.Join(", ", states.Select(s => $"{s.Name}={s.Value}"));
        return SendWorldRecord(player, obj.Id, InstanceEntities.StateMachineUpdate(obj.Id, (byte)index, machine), log);
    }

    /// <summary>
    /// Removes the object for everyone in the instance on its area frame. <paramref name="destroy"/>: first S→C 0x1a8
    /// DestroyObject, as retail breaks the chain and its beams (R15), so the client runs the object's OnDestroy (its end
    /// effects) while it is awake; otherwise the quiet 0x2bd alone.
    /// </summary>
    public static void Remove(InstanceState instance, SharedObject obj, bool destroy = false)
    {
        if (obj.Removed || obj.Id == 0) return;
        obj.Removed = true;
        uint id = obj.Id;
        if (instance.World.Frames.Area is not { } world) return;
        void Run(GameArea current)
        {
            foreach (var member in instance.World.Frames.Players()) member.RemoveBlocker(id);
            if (destroy && current.Objects.Has(id))
                current.Delta.Add(id, InstanceProtocol.DestroyObject(id, InstanceProtocol.WorldOrderKey(id), 0x2000));
            current.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
        }
        if (world.Driven && !world.Owned) world.Defer(Run);
        else Run(world);
    }

    /// <summary>The players in the same instance as this one (itself when no frame lists them).</summary>
    public static IEnumerable<Player> Members(Player player)
    {
        var framed = player.Frames.Players();
        if (framed.Length > 0)
            return framed.Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, player.Instance));
        return player.Closed || player.LeavingArea ? [] : [player];
    }

    public static double Distance((int X, int Y) a, (int X, int Y) b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>A walkable cell near the wanted one, or the wanted one when the layout has no walk map.</summary>
    public static (int X, int Y) Walkable(Player player, (int X, int Y) wanted)
    {
        var layout = player.Layout;
        if (layout.Walkable is not { } walkable) return wanted;
        if (wanted.X >= 0 && wanted.Y >= 0 && wanted.X < layout.GridW && wanted.Y < layout.GridH && walkable(wanted.X, wanted.Y))
            return wanted;
        for (int r = 1; r <= 24; r++)
            for (int i = 0; i < 16; i++)
            {
                double a = i * Math.PI / 8;
                int x = wanted.X + (int)Math.Round(Math.Cos(a) * r), y = wanted.Y + (int)Math.Round(Math.Sin(a) * r);
                if (x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && walkable(x, y)) return (x, y);
            }
        return wanted;
    }
}
