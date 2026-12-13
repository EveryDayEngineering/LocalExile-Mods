namespace GameServer.Modules.Idols;

/// <summary>
/// Shared constants and identifiers for the <c>idols</c> dual-side mod
/// (32-cell Phrecia Idol Board backed by <c>MapRelics1</c> row 89).
/// Compiled into both <c>idols.dll</c> (server) and <c>idols.Client.dll</c> (optional LECE client).
/// </summary>
public static class IdolBoardProtocol
{
    public const string ModId = "idols";
    public const string ChannelName = "idols";
    public const string PanelUiPath = "Metadata/UI/Mods/Idols/IdolsBoardPanel.ui";
    public const string PanelWindowId = "idols_board_panel";
    public const string SlotOpenPanelId = "idols.open_board";
    public const string TogglePanelKeybindId = "idols.toggle_board";

    public const string SyncRequestType = nameof(SyncIdolBoardRequest);
    public const string PlaceRequestType = nameof(PlaceIdolRequest);
    public const string RepositionRequestType = nameof(RepositionIdolRequest);
    public const string RemoveRequestType = nameof(RemoveIdolRequest);
    public const string MigrateLegacyRequestType = nameof(MigrateLegacyIdolsRequest);
    public const string StateSyncMessageType = nameof(IdolBoardStateSync);
    public const string ToastMessageType = nameof(IdolBoardToast);
}

/// <summary>
/// Deterministic geometry rules for the 32-cell Phrecia Idol Board:
/// a 6×6 grid with the 4 corner cells <c>(0,0)</c>, <c>(5,0)</c>, <c>(0,5)</c>, <c>(5,5)</c> permanently locked.
/// </summary>
public static class IdolBoardGeometry
{
    public const int Columns = 6;
    public const int Rows = 6;
    public const int TotalCells = Columns * Rows;
    public const int BlockedCornerCount = 4;
    public const int ActiveCellCount = TotalCells - BlockedCornerCount;

    public static bool IsCornerBlocked(int col, int row) =>
        (col == 0 || col == Columns - 1) && (row == 0 || row == Rows - 1);

    public static bool IsActiveCell(int col, int row) =>
        col >= 0 && col < Columns && row >= 0 && row < Rows && !IsCornerBlocked(col, row);

    public static bool IsValidIdolSize(int width, int height) =>
        (width, height) is (1, 1) or (1, 2) or (2, 1) or (2, 2) or (1, 3) or (3, 1);

    public static bool CanPlace(
        int col,
        int row,
        int width,
        int height,
        IReadOnlyCollection<PlacedIdolItem> existing,
        out string reason,
        uint? ignoreItemId = null)
    {
        if (!IsValidIdolSize(width, height))
        {
            reason = $"Invalid Idol size {width}x{height}.";
            return false;
        }

        if (col < 0 || row < 0 || col > Columns - width || row > Rows - height)
        {
            reason = $"Cell ({col}, {row}) with size {width}x{height} is outside the 6x6 Idol Board.";
            return false;
        }

        for (int r = row; r < row + height; r++)
        {
            for (int c = col; c < col + width; c++)
            {
                if (IsCornerBlocked(c, r))
                {
                    reason = $"Corner cell ({c}, {r}) is locked on the 32-cell Idol Board.";
                    return false;
                }
            }
        }

        foreach (PlacedIdolItem other in existing)
        {
            if (ignoreItemId is uint ignored && other.ItemId == ignored)
            {
                continue;
            }

            bool overlapsX = col < other.Col + other.Width && col + width > other.Col;
            bool overlapsY = row < other.Row + other.Height && row + height > other.Row;
            if (overlapsX && overlapsY)
            {
                reason = $"Cell ({col}, {row}) overlaps placed Idol '{other.Name}' at ({other.Col}, {other.Row}).";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    public static (int Col, int Row)? FindFirstFreeCell(
        int width,
        int height,
        IReadOnlyCollection<PlacedIdolItem> existing)
    {
        if (!IsValidIdolSize(width, height))
        {
            return null;
        }

        for (int row = 0; row <= Rows - height; row++)
        {
            for (int col = 0; col <= Columns - width; col++)
            {
                if (CanPlace(col, row, width, height, existing, out _))
                {
                    return (col, row);
                }
            }
        }

        return null;
    }

    public static int CountOccupiedCells(IReadOnlyCollection<PlacedIdolItem> existing)
    {
        int sum = 0;
        foreach (PlacedIdolItem idol in existing)
        {
            sum += Math.Max(0, idol.Width * idol.Height);
        }

        return Math.Min(ActiveCellCount, sum);
    }
}

/// <summary>Snapshot of a real PoE Idol item placed in <c>MapRelics1</c> (row 89).</summary>
public record PlacedIdolItem(
    uint ItemId,
    int Col,
    int Row,
    int Width,
    int Height,
    string Name,
    string BaseName,
    int Rarity,
    bool Identified,
    string IconPath,
    string[] ModLines);

/// <summary>Snapshot of a real PoE Idol item currently in the player's inventory.</summary>
public sealed record InventoryIdolItem(
    uint SourceInventoryId,
    uint ItemId,
    int Col,
    int Row,
    int Width,
    int Height,
    string Name,
    string BaseName,
    int Rarity,
    bool Identified,
    string IconPath,
    string[] ModLines,
    string? PlacementRefusal = null)
    : PlacedIdolItem(ItemId, Col, Row, Width, Height, Name, BaseName, Rarity, Identified, IconPath, ModLines);

/// <summary>Client → Server request for a fresh snapshot of the 32-cell board and inventory Idols.</summary>
public sealed record SyncIdolBoardRequest();

/// <summary>Client → Server request to move a real Idol from inventory (or legacy row 62) onto the 32-cell board.</summary>
public sealed record PlaceIdolRequest(uint SourceInventoryId, uint ItemId, int Col, int Row);

/// <summary>Client → Server request to move a real Idol from the 32-cell board back to inventory.</summary>
public sealed record RemoveIdolRequest(uint ItemId, int? TargetCol = null, int? TargetRow = null, uint? TargetInventoryId = null);

/// <summary>Move a placed Idol without passing it through the cursor or bag.</summary>
public sealed record RepositionIdolRequest(uint ItemId, int Col, int Row);

/// <summary>Client → Server request to migrate Idols from the vanilla 4×5 side panel (row 62) to the 32-cell board (row 89).</summary>
public sealed record MigrateLegacyIdolsRequest();

/// <summary>Server → Client authoritative snapshot of the 32-cell Idol Board and inventory Idols.</summary>
public sealed record IdolBoardStateSync(
    PlacedIdolItem[] Placed,
    InventoryIdolItem[] Inventory,
    int ActiveCellsTotal,
    int OccupiedCells,
    int LegacyPanelCount,
    string[] ActiveModSummary,
    string StatusMessage,
    bool Succeeded = true,
    bool OpenPanel = false,
    uint MainInventoryId = 1,
    bool Available = true);

/// <summary>Server → Client toast notification for board actions and errors.</summary>
public sealed record IdolBoardToast(
    string Title,
    string Message,
    string Severity = "Info");
