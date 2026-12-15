using System.Collections.Frozen;

namespace Necropolis;

/// <summary>
/// A single grave slot in the 64-grave Necropolis morgue topology.
/// </summary>
public sealed record NecropolisGraveNode(
    int SlotId,
    int X,
    int Y,
    int Row,
    int Column,
    int ClusterId,
    IReadOnlyList<int> AdjacentSlotIds);

/// <summary>
/// Deterministic 64-slot Necropolis graveyard graph (<c>SlotId 0..63</c>) with 2D grid coordinates,
/// orthogonal adjacency lists, row/column groupings, and cluster IDs for UI rendering and craft math.
/// </summary>
public static class NecropolisGraveyardGraph
{
    public const int GraveCount = 64;
    public const int GridWidth = 14;
    public const int GridHeight = 7;

    // 14x7 Necropolis morgue layout: '#' = grave slot (64 total), '.' = path/obstacle.
    static readonly string[] Layout =
    [
        "###.##..##.###", // Row 0: 10 graves
        "###.######.###", // Row 1: 12 graves
        "..#.######.#..", // Row 2:  8 graves
        "###..####..###", // Row 3: 10 graves
        "###.######.###", // Row 4: 12 graves
        ".##.######.##.", // Row 5: 10 graves
        "......##......", // Row 6:  2 graves
    ];

    static readonly NecropolisGraveNode[] _nodes;
    static readonly FrozenDictionary<(int X, int Y), int> _slotByCoord;
    static readonly FrozenDictionary<int, IReadOnlyList<int>> _slotsByRow;
    static readonly FrozenDictionary<int, IReadOnlyList<int>> _slotsByColumn;

    static NecropolisGraveyardGraph()
    {
        var coordToSlot = new Dictionary<(int X, int Y), int>(GraveCount);
        var coords = new List<(int X, int Y)>(GraveCount);

        for (int y = 0; y < GridHeight; y++)
        {
            string line = Layout[y];
            for (int x = 0; x < GridWidth; x++)
            {
                if (line[x] == '#')
                {
                    int slotId = coords.Count;
                    coordToSlot[(x, y)] = slotId;
                    coords.Add((x, y));
                }
            }
        }

        if (coords.Count != GraveCount)
            throw new InvalidOperationException($"Expected {GraveCount} grave slots, found {coords.Count}.");

        // Compute connected component (cluster) IDs via BFS over orthogonal neighbors.
        int[] clusterOf = new int[GraveCount];
        Array.Fill(clusterOf, -1);
        int nextCluster = 0;
        var queue = new Queue<int>();
        Span<(int Dx, int Dy)> dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

        for (int i = 0; i < GraveCount; i++)
        {
            if (clusterOf[i] >= 0) continue;
            int cid = nextCluster++;
            clusterOf[i] = cid;
            queue.Enqueue(i);
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                var (cx, cy) = coords[cur];
                foreach (var (dx, dy) in dirs)
                {
                    if (coordToSlot.TryGetValue((cx + dx, cy + dy), out int nb) && clusterOf[nb] < 0)
                    {
                        clusterOf[nb] = cid;
                        queue.Enqueue(nb);
                    }
                }
            }
        }

        var nodes = new NecropolisGraveNode[GraveCount];
        var byRow = new Dictionary<int, List<int>>();
        var byCol = new Dictionary<int, List<int>>();

        for (int i = 0; i < GraveCount; i++)
        {
            var (x, y) = coords[i];
            var adj = new List<int>(4);
            foreach (var (dx, dy) in dirs)
            {
                if (coordToSlot.TryGetValue((x + dx, y + dy), out int nb))
                    adj.Add(nb);
            }
            adj.Sort();

            nodes[i] = new NecropolisGraveNode(i, x, y, Row: y, Column: x, ClusterId: clusterOf[i], adj.AsReadOnly());

            if (!byRow.TryGetValue(y, out var rowList))
            {
                rowList = [];
                byRow[y] = rowList;
            }
            rowList.Add(i);

            if (!byCol.TryGetValue(x, out var colList))
            {
                colList = [];
                byCol[x] = colList;
            }
            colList.Add(i);
        }

        _nodes = nodes;
        _slotByCoord = coordToSlot.ToFrozenDictionary();
        _slotsByRow = byRow.ToFrozenDictionary(kv => kv.Key, kv => (IReadOnlyList<int>)kv.Value.AsReadOnly());
        _slotsByColumn = byCol.ToFrozenDictionary(kv => kv.Key, kv => (IReadOnlyList<int>)kv.Value.AsReadOnly());
    }

    public static IReadOnlyList<NecropolisGraveNode> Nodes => _nodes;

    public static NecropolisGraveNode GetNode(int slotId)
    {
        if ((uint)slotId >= GraveCount)
            throw new ArgumentOutOfRangeException(nameof(slotId), slotId, $"SlotId must be 0..{GraveCount - 1}.");
        return _nodes[slotId];
    }

    public static bool TryGetSlotAt(int x, int y, out int slotId) =>
        _slotByCoord.TryGetValue((x, y), out slotId);

    public static IReadOnlyList<int> GetRowSlots(int row) =>
        _slotsByRow.TryGetValue(row, out var list) ? list : [];

    public static IReadOnlyList<int> GetColumnSlots(int column) =>
        _slotsByColumn.TryGetValue(column, out var list) ? list : [];
}
