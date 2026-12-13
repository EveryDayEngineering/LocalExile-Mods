using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.Overlay.Client;

public sealed partial class OverlayClientMod
{
    // ── Minimap state ──
    OverlayTextureHandle _minimapTex;
    ushort _minimapAreaHash;
    uint _minimapAreaSeed;
    ushort _minimapRequestedHash;
    uint _minimapRequestedSeed;
    ushort _minimapChunkHash;
    uint _minimapChunkSeed;
    int _minimapChunkCount;
    string _minimapAreaId = "";
    int _minimapGridW;
    int _minimapGridH;
    int _minimapSpawnX;
    int _minimapSpawnY;
    bool _minimapServerGenerated;
    readonly Dictionary<int, string> _minimapChunks = [];
    IReadOnlyList<OverlayMinimapMarker> _minimapMarkers = [];
    float _mapZoom = 1.6f;
    float _mapPanX;
    float _mapPanY;
    float _lastCanvasW = 600f;
    float _lastCanvasH = 360f;
    bool _mapFollowPlayer = true;
    bool _mapShowGrid = true;

    // ── Sync & Timing ring buffers ──
    readonly float[] _driftRing = new float[ChartCapacity];
    int _driftHead;
    int _driftCount;
    float _lastDriftCells;
    float _maxDriftCells;
    (int ClientX, int ClientY, int ServerX, int ServerY)? _lastPositions;
    long _stableSinceMs;
    bool _stationary;

    readonly float[] _frameMsRing = new float[ChartCapacity];
    int _frameMsHead;
    int _frameMsCount;
    readonly float[] _tickMsRing = new float[ChartCapacity];
    int _tickMsHead;
    int _tickMsCount;
    readonly float[] _pktRateRing = new float[ChartCapacity];
    int _pktRateHead;
    int _pktRateCount;
    long _lastTimingSampleMs;
    readonly float[] _plotScratch = new float[ChartCapacity];

    // ── Packet counters & notes ──
    OverlayPacketResp? _packetSnap;
    DateTime _packetSnapReceivedUtc;
    long _lastPacketReqMs;
    string _packetFilter = "";
    string _packetHideCsv = "";
    string _packetHideCsvCached = "";
    HashSet<ushort>? _packetHideSet;
    ushort _editingOpcode;
    string _editingNote = "";
    PendingFrameFlag _editingNoteForce;
    readonly Dictionary<ushort, string> _packetNotes = [];

    // ── Capture checklist ──
    sealed class ChecklistStep(string id, string title, string hint)
    {
        public string Id { get; } = id;
        public string Title { get; } = title;
        public string Hint { get; } = hint;
        public string Status { get; set; } = "pending"; // pending | pass | fail | skip
        public string Note { get; set; } = "";
    }

    sealed class ChecklistDoc(string name, List<ChecklistStep> steps)
    {
        public string Name { get; } = name;
        public List<ChecklistStep> Steps { get; } = steps;
    }

    readonly List<ChecklistDoc> _checklists = [];
    string[] _checklistNames = [];
    int _selectedChecklistIdx;
    ChecklistDoc? _activeChecklist;
    int _activeStepIdx;
    string _stepNoteInput = "";
    PendingFrameFlag _stepNoteForce;
    int _capturingHotkeySlot; // 0=none, 1=prev, 2=next, 3=pass, 4=fail

    // Cached HUD strip strings (zero per-frame allocs while hidden)
    ChecklistDoc? _hudCachedDoc;
    int _hudCachedStep = -1;
    ushort _hudCachedPass;
    ushort _hudCachedFail;
    ushort _hudCachedPrev;
    ushort _hudCachedNext;
    string _hudTitleLine = "";
    string _hudHintLine = "";

    // ───────────────────────── Minimap ─────────────────────────

    void RequestMinimap()
    {
        if (_ctx is not { } ctx || _hello is null) return;
        _minimapRequestedHash = _lastSync?.AreaHash ?? ctx.Game.Lifecycle.CurrentArea?.Hash16 ?? 0;
        _minimapRequestedSeed = _lastSync?.AreaSeed ?? ctx.Game.Lifecycle.CurrentArea?.AreaSeed ?? 0;
        _minimapChunks.Clear();
        _minimapChunkCount = 0;
        ctx.Net.Send(new OverlayMinimapReq(_minimapRequestedHash), OverlayProtocol.MinimapReqType);
    }

    void OnMinimapChunk(OverlayMinimapChunk chunk)
    {
        if (chunk.ChunkCount <= 0 || chunk.ChunkCount > 128 || chunk.ChunkIndex < 0 || chunk.ChunkIndex >= chunk.ChunkCount)
            return;
        if (chunk.ChunkIndex == 0)
        {
            _minimapChunks.Clear();
            _minimapChunkHash = chunk.AreaHash;
            _minimapChunkSeed = chunk.AreaSeed;
            _minimapChunkCount = chunk.ChunkCount;
            _minimapMarkers = chunk.Markers;
        }
        else if (_minimapChunkCount == 0
            || chunk.AreaHash != _minimapChunkHash
            || chunk.AreaSeed != _minimapChunkSeed
            || chunk.ChunkCount != _minimapChunkCount)
        {
            return;
        }
        _minimapChunks[chunk.ChunkIndex] = chunk.DataBase64;
        if (_minimapChunks.Count < _minimapChunkCount) return;

        var sb = new StringBuilder();
        for (int i = 0; i < _minimapChunkCount; i++)
        {
            if (_minimapChunks.TryGetValue(i, out string? part))
                sb.Append(part);
        }
        _minimapChunks.Clear();
        _minimapChunkCount = 0;

        if (chunk.HasWalkable && (chunk.GridW is <= 0 or > 2048 || chunk.GridH is <= 0 or > 2048))
        {
            _ctx?.Logger.Warn($"Rejected invalid minimap grid dimensions {chunk.GridW}x{chunk.GridH}.");
            return;
        }

        _minimapAreaHash = chunk.AreaHash;
        _minimapAreaSeed = chunk.AreaSeed;
        _minimapAreaId = chunk.AreaId;
        _minimapGridW = Math.Clamp(chunk.GridW, 0, 2048);
        _minimapGridH = Math.Clamp(chunk.GridH, 0, 2048);
        _minimapSpawnX = chunk.SpawnX;
        _minimapSpawnY = chunk.SpawnY;
        _minimapServerGenerated = chunk.ServerGenerated;

        if (_ctx is not { } ctx) return;
        if (!chunk.HasWalkable || _minimapGridW <= 0 || _minimapGridH <= 0 || sb.Length == 0)
        {
            ReleaseMinimapTexture(ctx.Game.Overlay);
            return;
        }

        try
        {
            byte[] compressed = Convert.FromBase64String(sb.ToString());
            int bitBytes = (chunk.GridW * chunk.GridH + 7) / 8;
            byte[] bits = new byte[bitBytes];
            using (var ms = new MemoryStream(compressed))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            {
                int readTotal = 0;
                while (readTotal < bitBytes)
                {
                    int n = ds.Read(bits, readTotal, bitBytes - readTotal);
                    if (n <= 0) break;
                    readTotal += n;
                }
            }

            // Flip Y when uploading so PoE north (+Y) draws toward the top of the canvas.
            int w = chunk.GridW;
            int h = chunk.GridH;
            byte[] rgba = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                int dstRow = (h - 1 - y) * w * 4;
                int rowBit = y * w;
                for (int x = 0; x < w; x++)
                {
                    int bi = rowBit + x;
                    bool walk = (bits[bi >> 3] & (1 << (bi & 7))) != 0;
                    int o = dstRow + (x * 4);
                    if (walk)
                    {
                        rgba[o] = 58;
                        rgba[o + 1] = 88;
                        rgba[o + 2] = 114;
                        rgba[o + 3] = 255;
                    }
                    else
                    {
                        rgba[o] = 18;
                        rgba[o + 1] = 21;
                        rgba[o + 2] = 27;
                        rgba[o + 3] = 255;
                    }
                }
            }

            _minimapTex = ctx.Game.Overlay.CreateOrUpdateTexture((uint)w, (uint)h, rgba, _minimapTex);
        }
        catch (Exception ex)
        {
            AddToast($"Minimap decode error: {ex.Message}", OverlayColors.Bad);
        }
    }

    void ReleaseMinimapTexture(IOverlayService ov)
    {
        if (_minimapTex.IsValid)
        {
            ov.DestroyTexture(_minimapTex);
            _minimapTex = default;
        }
    }

    void DrawMinimapPage(IOverlayDraw ui, IClientContext ctx)
    {
        WorldEntitySnapshot? local = ctx.Game.World.GetLocalPlayer();
        float focusX = _lastSync?.GridX ?? local?.GridX ?? _minimapSpawnX;
        float focusY = _lastSync?.GridY ?? local?.GridY ?? _minimapSpawnY;
        void SeedPanFromFocus()
        {
            if (_minimapGridW > 0 && _minimapGridH > 0)
            {
                _mapPanX = ((_minimapGridW * 0.5f) - (focusX + 0.5f)) * _mapZoom;
                _mapPanY = ((_minimapGridH * 0.5f) - (_minimapGridH - 0.5f - focusY)) * _mapZoom;
            }
        }

        bool prevFollow = _mapFollowPlayer;
        ui.Checkbox("Follow player", ref _mapFollowPlayer);
        if (prevFollow && !_mapFollowPlayer)
            SeedPanFromFocus();
        ui.SameLine();
        ui.Checkbox("23-cell tile grid", ref _mapShowGrid);
        ui.SameLine();
        ui.SetNextItemWidth(130f * ui.Scale);
        float prevZoom = _mapZoom;
        ui.SliderFloat("Zoom", ref _mapZoom, 0.4f, 8.0f, "%.1fx");
        if (MathF.Abs(_mapZoom - prevZoom) > 0.0001f && prevZoom > 0.0001f)
        {
            float ratio = _mapZoom / prevZoom;
            _mapPanX *= ratio;
            _mapPanY *= ratio;
        }
        ui.SameLine();
        if (ui.SmallButton("Reload Grid")) RequestMinimap();
        ui.SameLine();
        if (ui.SmallButton("Center"))
        {
            _mapPanX = 0f;
            _mapPanY = 0f;
            _mapFollowPlayer = true;
        }

        bool canTp = _hello is { AllowMinimapTeleport: true };
        string meta = _minimapGridW > 0
            ? $"{_minimapAreaId} ({_minimapGridW}x{_minimapGridH}, {(_minimapServerGenerated ? "server-gen" : "layout")}) - drag to pan, wheel to zoom{(canTp ? ", right-click to teleport" : "")}"
            : "No walkable grid loaded for current area.";
        ui.TextDisabled(meta);

        OverlayCanvasInput canvas = ui.BeginCanvas("lece_minimap_canvas", -1f, -1f, OverlayColors.CanvasBg);
        if (canvas.Width > 0f) _lastCanvasW = canvas.Width;
        if (canvas.Height > 0f) _lastCanvasH = canvas.Height;
        float cw = _lastCanvasW;
        float ch = _lastCanvasH;

        if (canvas.IsHovered && canvas.Wheel != 0f)
        {
            float oldZ = _mapZoom;
            _mapZoom = Math.Clamp(_mapZoom * MathF.Pow(1.15f, canvas.Wheel), 0.4f, 8.0f);
            float ratio = _mapZoom / oldZ;
            _mapPanX *= ratio;
            _mapPanY *= ratio;
        }

        if (canvas.IsDragging && (canvas.DragDeltaX != 0f || canvas.DragDeltaY != 0f))
        {
            if (_mapFollowPlayer)
            {
                SeedPanFromFocus();
                _mapFollowPlayer = false;
            }
            _mapPanX += canvas.DragDeltaX;
            _mapPanY += canvas.DragDeltaY;
        }

        if (_minimapGridW > 0 && _minimapGridH > 0)
        {
            float baseX = _mapFollowPlayer ? (cw * 0.5f) - ((focusX + 0.5f) * _mapZoom) : (cw * 0.5f) - (_minimapGridW * 0.5f * _mapZoom) + _mapPanX;
            float baseY = _mapFollowPlayer ? (ch * 0.5f) - ((_minimapGridH - 0.5f - focusY) * _mapZoom) : (ch * 0.5f) - (_minimapGridH * 0.5f * _mapZoom) + _mapPanY;

            float x0 = baseX;
            float y0 = baseY;
            float x1 = x0 + (_minimapGridW * _mapZoom);
            float y1 = y0 + (_minimapGridH * _mapZoom);

            if (_minimapTex.IsValid)
                ui.CanvasImage(_minimapTex, x0, y0, x1, y1);
            else
                ui.CanvasRect(x0, y0, x1, y1, OverlayColors.Muted, filled: false, thickness: 1f);

            if (_mapShowGrid && _mapZoom >= 0.8f)
            {
                uint gridCol = OverlayColors.Rgba(255, 255, 255, 28);
                for (int gx = 0; gx <= _minimapGridW; gx += 23)
                {
                    float px = x0 + (gx * _mapZoom);
                    ui.CanvasLine(px, y0, px, y1, gridCol, 1f);
                }
                for (int gy = 0; gy <= _minimapGridH; gy += 23)
                {
                    float py = y0 + ((_minimapGridH - gy) * _mapZoom);
                    ui.CanvasLine(x0, py, x1, py, gridCol, 1f);
                }
            }

            foreach (OverlayMinimapMarker m in _minimapMarkers)
            {
                float mx = x0 + ((m.X + 0.5f) * _mapZoom);
                float my = y0 + ((_minimapGridH - 0.5f - m.Y) * _mapZoom);
                uint col = m.Kind switch
                {
                    "waypoint" => OverlayColors.Accent,
                    "transition" => OverlayColors.Gold,
                    _ => OverlayColors.Muted,
                };
                ui.CanvasCircle(mx, my, m.Kind == "spawn" ? 3.5f : 5f, col, filled: true);
                if (_mapZoom >= 1.2f)
                    ui.CanvasText(mx + 6f, my - 6f, col, m.Label);
            }

            // Server authoritative position (green dot)
            if (_lastSync is { } sy)
            {
                float sx = x0 + ((sy.GridX + 0.5f) * _mapZoom);
                float syPx = y0 + ((_minimapGridH - 0.5f - sy.GridY) * _mapZoom);
                ui.CanvasCircle(sx, syPx, 5f, OverlayColors.Ok, filled: true);
            }

            // Client local player position (yellow triangle)
            if (local is not null)
            {
                float cx = x0 + ((local.GridX + 0.5f) * _mapZoom);
                float cy = y0 + ((_minimapGridH - 0.5f - local.GridY) * _mapZoom);
                ui.CanvasTriangle(cx, cy - 6f, cx - 5f, cy + 5f, cx + 5f, cy + 5f, OverlayColors.Warn, filled: true);
            }

            if (canvas.IsHovered)
            {
                int hoverGx = (int)MathF.Floor((canvas.MouseX - x0) / _mapZoom);
                int hoverGy = _minimapGridH - 1 - (int)MathF.Floor((canvas.MouseY - y0) / _mapZoom);
                if (hoverGx >= 0 && hoverGx < _minimapGridW && hoverGy >= 0 && hoverGy < _minimapGridH)
                {
                    ui.CanvasText(8f, 8f, OverlayColors.Text, $"Cursor: ({hoverGx}, {hoverGy})");
                    if (canvas.RightClicked && canTp)
                    {
                        _tpX = hoverGx;
                        _tpY = hoverGy;
                        SendWorldAction("tp", hoverGx, hoverGy);
                    }
                }
            }
        }
        else
        {
            ui.CanvasText(16f, 16f, OverlayColors.Muted, "Waiting for server area layout...");
        }
        ui.EndCanvas();
    }

    // ───────────────────────── RESEARCH: Sync & Timing ─────────────────────────

    void ResetDrift()
    {
        _lastPositions = null;
        _stationary = false;
        _lastDriftCells = _maxDriftCells = 0;
        _driftCount = _driftHead = 0;
    }

    void SampleDrift(OverlaySyncTick tick, WorldEntitySnapshot? local)
    {
        // The client snapshot is newer than the server tick. Let both positions settle before comparing.
        _stationary = false;
        if (local is null)
        {
            _lastPositions = null;
            return;
        }

        var positions = (local.GridX, local.GridY, tick.GridX, tick.GridY);
        if (_lastPositions != positions || tick.ServerTimeMs < _stableSinceMs)
        {
            _lastPositions = positions;
            _stableSinceMs = tick.ServerTimeMs;
            return;
        }
        if (tick.ServerTimeMs - _stableSinceMs < 200) return;

        _stationary = true;
        float dx = local.GridX - tick.GridX;
        float dy = local.GridY - tick.GridY;
        _lastDriftCells = MathF.Sqrt(dx * dx + dy * dy);
        _maxDriftCells = Math.Max(_maxDriftCells, _lastDriftCells);
        PushSample(_driftRing, ref _driftHead, ref _driftCount, _lastDriftCells);
    }

    void DrawSyncPage(IOverlayDraw ui, IClientContext ctx)
    {
        WorldEntitySnapshot? local = ctx.Game.World.GetLocalPlayer();
        ui.SeparatorText("Client vs Server Position Drift");
        ui.Text($"Last stationary drift: {_lastDriftCells:0.00} cells   |   Peak drift: {_maxDriftCells:0.00} cells   |   Threshold: 1.50 cells");
        ui.SameLine();
        if (ui.SmallButton("Reset Peak"))
            ResetDrift();
        if (!_stationary) ui.TextDisabled("Waiting for both positions to settle.");
        if (local is not null && _lastSync is { } s)
            ui.TextDisabled($"Client ({local.GridX}, {local.GridY})   vs   Server ({s.GridX}, {s.GridY})   |   Delta ({local.GridX - s.GridX:+#;-#;0}, {local.GridY - s.GridY:+#;-#;0})");

        int n = CopyRing(_driftRing, _driftHead, _driftCount, _plotScratch);
        ui.BeginPlot("Position Drift (cells)##drift_plot", -1f, 220f * ui.Scale, xLabel: "Stationary samples", yLabel: "Cells", autoFit: true);
        if (n > 0)
            ui.PlotLine("Drift", _plotScratch.AsSpan(0, n), OverlayColors.Accent, shaded: true);
        ui.PlotHorizontalLine("1.5 cell warn", 1.5, OverlayColors.Warn);
        ui.EndPlot();
    }

    void DrawTimingPage(IOverlayDraw ui, OverlayState st)
    {
        ui.SeparatorText("Frame Time & Server Tick");
        ui.Text($"Client: {st.Fps:0.0} FPS ({st.FrameMs:0.00} ms)   |   Server tick interval: {_lastSync?.TickMs ?? 0f:0.00} ms   |   S->C rate: {_lastSync?.OutgoingPacketsPerSec ?? 0f:0.0} pkt/s");

        int nf = CopyRing(_frameMsRing, _frameMsHead, _frameMsCount, _plotScratch);
        ui.BeginPlot("Client Frame Time (ms)##frame_plot", -1f, 175f * ui.Scale, xLabel: "Samples (5 Hz)", yLabel: "ms", autoFit: true);
        if (nf > 0)
            ui.PlotLine("Frame ms", _plotScratch.AsSpan(0, nf), OverlayColors.Ok, shaded: true);
        ui.PlotHorizontalLine("60 FPS (16.67 ms)", 16.67, OverlayColors.Warn);
        ui.EndPlot();

        int nt = CopyRing(_tickMsRing, _tickMsHead, _tickMsCount, _plotScratch);
        ui.BeginPlot("Server AreaTick Interval (ms)##tick_plot", -1f, 150f * ui.Scale, xLabel: "Samples (5 Hz)", yLabel: "ms", autoFit: true);
        if (nt > 0)
            ui.PlotLine("Tick ms", _plotScratch.AsSpan(0, nt), OverlayColors.Accent);
        ui.EndPlot();

        int np = CopyRing(_pktRateRing, _pktRateHead, _pktRateCount, _plotScratch);
        ui.BeginPlot("Outgoing S->C Packet Rate (pkt/s)##pkt_plot", -1f, 140f * ui.Scale, xLabel: "Samples (5 Hz)", yLabel: "pkt/s", autoFit: true);
        if (np > 0)
            ui.PlotLine("pkt/s", _plotScratch.AsSpan(0, np), OverlayColors.Gold);
        ui.EndPlot();
    }

    static void PushSample(float[] ring, ref int head, ref int count, float value)
    {
        ring[head] = value;
        head = (head + 1) % ring.Length;
        if (count < ring.Length) count++;
    }

    static int CopyRing(float[] ring, int head, int count, float[] dst)
    {
        int start = (head - count + ring.Length) % ring.Length;
        for (int i = 0; i < count; i++)
            dst[i] = ring[(start + i) % ring.Length];
        return count;
    }

    // ───────────────────────── RESEARCH: Packets ─────────────────────────

    void RequestPackets(bool reset)
    {
        if (_ctx is not { } ctx || _hello is null) return;
        _lastPacketReqMs = Environment.TickCount64;
        ctx.Net.Send(new OverlayPacketReq(reset, 128), OverlayProtocol.PacketReqType);
    }

    void OnPacketResp(OverlayPacketResp resp)
    {
        _packetSnap = resp;
        _packetSnapReceivedUtc = DateTime.UtcNow;
    }

    void DrawPacketsPage(IOverlayDraw ui)
    {
        if (_focusPageFilterNext) ui.SetKeyboardFocusHere();
        ui.SetNextItemWidth(160f * ui.Scale);
        ui.InputText("##pkt_filter", ref _packetFilter, hint: "Filter hex/note...", maxLength: 64);
        ui.SameLine();
        ui.SetNextItemWidth(170f * ui.Scale);
        ui.InputText("##pkt_hide", ref _packetHideCsv, hint: "Hide opcodes (0x02c9,...)", maxLength: 128);
        ui.SameLine();
        if (ui.SmallButton("Refresh")) RequestPackets(reset: false);
        ui.SameLine();
        if (ui.SmallButton("Reset Counters")) RequestPackets(reset: true);

        if (_packetSnap is { } ps)
            ui.TextDisabled($"Total S->C: {ps.TotalOutgoing:N0}   |   Rate: {ps.PacketsPerSec:0.0} pkt/s   |   Distinct shown: {ps.Outgoing.Count}");
        else
            ui.TextDisabled("Waiting for server packet counter snapshot...");

        if (!string.Equals(_packetHideCsvCached, _packetHideCsv, StringComparison.Ordinal))
        {
            _packetHideCsvCached = _packetHideCsv;
            _packetHideSet = ParseOpcodeCsv(_packetHideCsv);
        }
        HashSet<ushort>? hidden = _packetHideSet;
        string f = _packetFilter.Trim();

        float noteBarH = 38f * ui.Scale;
        ui.BeginTable("pkt_tbl", 4, OverlayTableFlags.DataTable, 0f, -noteBarH);
        ui.TableSetupScrollFreeze(0, 1);
        ui.TableSetupColumn("Opcode", OverlayTableColumnFlags.WidthFixed, 88f * ui.Scale);
        ui.TableSetupColumn("Count", OverlayTableColumnFlags.WidthFixed, 100f * ui.Scale);
        ui.TableSetupColumn("Note", OverlayTableColumnFlags.WidthStretch, 1f);
        ui.TableSetupColumn("##ed", OverlayTableColumnFlags.WidthFixed, 54f * ui.Scale);
        ui.TableHeadersRow();

        if (_packetSnap is not null)
        {
            foreach (OverlayPacketCount row in _packetSnap.Outgoing)
            {
                if (hidden is not null && hidden.Contains(row.Opcode)) continue;
                string hex = $"0x{row.Opcode:x4}";
                string note = _packetNotes.GetValueOrDefault(row.Opcode, "");
                if (f.Length > 0 && !hex.Contains(f, StringComparison.OrdinalIgnoreCase) && !note.Contains(f, StringComparison.OrdinalIgnoreCase))
                    continue;

                ui.TableNextRow();
                ui.PushId(row.Opcode);
                ui.TableNextColumn(); ui.TextColored(OverlayColors.Accent, hex);
                ui.TableNextColumn(); ui.Text(row.Count.ToString("N0", Inv));
                ui.TableNextColumn(); ui.Text(note);
                ui.TableNextColumn();
                if (ui.SmallButton("Note"))
                {
                    _editingOpcode = row.Opcode;
                    _editingNote = note;
                    _editingNoteForce.Arm();
                }
                ui.PopId();
            }
        }
        ui.EndTable();

        ui.Text($"0x{_editingOpcode:x4}:");
        ui.SameLine();
        ui.SetNextItemWidth(-(76f * ui.Scale));
        var nr = ui.InputText("##pkt_note_in", ref _editingNote, hint: "Select a row's Note button to annotate opcode...", maxLength: 160, flags: OverlayInputTextFlags.EnterReturnsTrue, forceSetBuffer: _editingNoteForce.Take(ui.State.RenderedFrames));
        ui.SameLine();
        if ((ui.Button("Save", 68f * ui.Scale, 0f) || nr.Submitted) && _editingOpcode != 0)
        {
            string cleaned = _editingNote.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (cleaned.Length == 0) _packetNotes.Remove(_editingOpcode);
            else _packetNotes[_editingOpcode] = cleaned;
            SavePacketNotes();
            AddToast($"Saved note for 0x{_editingOpcode:x4}", OverlayColors.Ok);
        }
    }

    static HashSet<ushort>? ParseOpcodeCsv(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return null;
        HashSet<ushort>? set = null;
        foreach (string raw in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string s = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw;
            if (ushort.TryParse(s, System.Globalization.NumberStyles.HexNumber, Inv, out ushort op))
                (set ??= []).Add(op);
        }
        return set;
    }

    void LoadPacketNotes()
    {
        _packetNotes.Clear();
        if (!File.Exists(_notesPath)) return;
        try
        {
            foreach (string line in File.ReadAllLines(_notesPath))
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string raw = line[..tab].Trim();
                if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) raw = raw[2..];
                if (ushort.TryParse(raw, System.Globalization.NumberStyles.HexNumber, Inv, out ushort op))
                    _packetNotes[op] = line[(tab + 1)..].Trim();
            }
        }
        catch (Exception ex)
        {
            _ctx?.Logger.Warn($"Failed to load packet notes '{_notesPath}': {ex.Message}");
        }
    }

    void SavePacketNotes()
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var kv in _packetNotes.OrderBy(static k => k.Key))
                sb.AppendLine($"0x{kv.Key:x4}\t{kv.Value}");
            string tmp = _notesPath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, _notesPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _ctx?.Logger.Warn($"Failed to save packet notes '{_notesPath}': {ex.Message}");
            AddToast($"Failed to save packet notes: {ex.Message}", OverlayColors.Bad);
        }
    }

    // ───────────────────────── RESEARCH: Capture Checklist ─────────────────────────

    void LoadChecklists(string modDir)
    {
        _checklists.Clear();
        _checklists.Add(new ChecklistDoc("Built-in Smoke Checklist",
        [
            new("login", "Verify login & town spawn", "Check Status chips: DX12/VULKAN, BRIDGE OK, SYNC OK."),
            new("walk", "Walk around & check drift", "Stop moving, then check stationary drift on Sync stays under 1.50 cells."),
            new("minimap", "Inspect walkable minimap", "Pan, zoom, and right-click teleport to a walkable cell."),
            new("console", "Run slash command", "Test /overlay or /commands in Console with Tab completion."),
            new("transition", "Change areas", "Enter an adjacent area and confirm minimap reloads."),
            new("snapshot", "Capture snapshot (Home)", "Confirm screen.png, state.txt, and log.txt are written."),
        ]));

        string folder = Path.Combine(modDir, "checklists");
        if (Directory.Exists(folder))
        {
            foreach (string file in Directory.GetFiles(folder, "*.json").OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    JsonElement r = doc.RootElement;
                    string name = r.TryGetProperty("name", out var np) && np.ValueKind == JsonValueKind.String
                        ? np.GetString() ?? Path.GetFileNameWithoutExtension(file)
                        : Path.GetFileNameWithoutExtension(file);
                    var steps = new List<ChecklistStep>();
                    if (r.TryGetProperty("steps", out var sp) && sp.ValueKind == JsonValueKind.Array)
                    {
                        int idx = 1;
                        foreach (JsonElement item in sp.EnumerateArray())
                        {
                            string id = item.TryGetProperty("id", out var ip) && ip.ValueKind == JsonValueKind.String ? ip.GetString() ?? $"s{idx}" : $"s{idx}";
                            string title = item.TryGetProperty("title", out var tp) && tp.ValueKind == JsonValueKind.String ? tp.GetString() ?? id : id;
                            string hint = item.TryGetProperty("hint", out var hp) && hp.ValueKind == JsonValueKind.String ? hp.GetString() ?? "" : "";
                            steps.Add(new ChecklistStep(id, title, hint));
                            idx++;
                        }
                    }
                    if (steps.Count > 0) _checklists.Add(new ChecklistDoc(name, steps));
                }
                catch (Exception ex)
                {
                    _ctx?.Logger.Warn($"Skipped invalid checklist '{Path.GetFileName(file)}': {ex.Message}");
                }
            }
        }

        _checklistNames = [.. _checklists.Select(static c => c.Name)];
        _selectedChecklistIdx = 0;
        _activeChecklist = _checklists[0];
        _activeStepIdx = 0;
        _stepNoteInput = _activeChecklist.Steps.Count > 0 ? _activeChecklist.Steps[0].Note : "";
        _stepNoteForce.Arm();
    }

    void OnPassthroughHotkey(ushort vk)
    {
        if (_activeChecklist is null || _activeChecklist.Steps.Count == 0 || _capturingHotkeySlot != 0) return;
        if (vk == _hkPrevStep)
        {
            _activeStepIdx = (_activeStepIdx - 1 + _activeChecklist.Steps.Count) % _activeChecklist.Steps.Count;
            _stepNoteInput = _activeChecklist.Steps[_activeStepIdx].Note;
            _stepNoteForce.Arm();
            AddToast($"Step {_activeStepIdx + 1}/{_activeChecklist.Steps.Count}: {_activeChecklist.Steps[_activeStepIdx].Title}", OverlayColors.Accent);
        }
        else if (vk == _hkNextStep)
        {
            _activeStepIdx = (_activeStepIdx + 1) % _activeChecklist.Steps.Count;
            _stepNoteInput = _activeChecklist.Steps[_activeStepIdx].Note;
            _stepNoteForce.Arm();
            AddToast($"Step {_activeStepIdx + 1}/{_activeChecklist.Steps.Count}: {_activeChecklist.Steps[_activeStepIdx].Title}", OverlayColors.Accent);
        }
        else if (vk == _hkMarkPass)
        {
            MarkCurrentStep("pass");
        }
        else if (vk == _hkMarkFail)
        {
            MarkCurrentStep("fail");
        }
    }

    void OnHotkeyCaptured(ushort vk)
    {
        if (_capturingHotkeySlot == 0) return;
        if (vk == 0x1B) // VK_ESCAPE cancels capture
        {
            _capturingHotkeySlot = 0;
            AddToast("Hotkey capture canceled", OverlayColors.Muted);
            return;
        }
        bool isBareMod = vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5;
        if (isBareMod || vk is 0x2D or 0x24) // ignore bare modifiers, Insert (toggle), Home (snapshot)
            return;

        switch (_capturingHotkeySlot)
        {
            case 1: _hkPrevStep = vk; break;
            case 2: _hkNextStep = vk; break;
            case 3: _hkMarkPass = vk; break;
            case 4: _hkMarkFail = vk; break;
        }
        _capturingHotkeySlot = 0;
        SaveClientSettings();
        AddToast($"Bound hotkey to {VkLabel(vk)}", OverlayColors.Ok);
    }

    void MarkCurrentStep(string status)
    {
        if (_activeChecklist is null || _activeStepIdx < 0 || _activeStepIdx >= _activeChecklist.Steps.Count) return;
        ChecklistStep step = _activeChecklist.Steps[_activeStepIdx];
        step.Status = status;
        step.Note = _stepNoteInput.Trim();
        AppendMarker(step);
        uint col = status == "pass" ? OverlayColors.Ok : status == "fail" ? OverlayColors.Bad : OverlayColors.Muted;
        AddToast($"[{status.ToUpperInvariant()}] {step.Title}", col);
        if (_activeStepIdx + 1 < _activeChecklist.Steps.Count)
        {
            _activeStepIdx++;
            _stepNoteInput = _activeChecklist.Steps[_activeStepIdx].Note;
            _stepNoteForce.Arm();
        }
    }

    void AppendMarker(ChecklistStep step)
    {
        try
        {
            string line = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("utc", DateTimeOffset.UtcNow.ToString("O", Inv));
                w.WriteString("checklist", _activeChecklist?.Name ?? "");
                w.WriteString("stepId", step.Id);
                w.WriteString("title", step.Title);
                w.WriteString("status", step.Status);
                w.WriteString("note", step.Note);
                w.WriteString("areaId", _lastSync?.AreaId ?? _ctx?.Game.Lifecycle.CurrentAreaId ?? "");
                w.WriteNumber("gridX", _lastSync?.GridX ?? 0);
                w.WriteNumber("gridY", _lastSync?.GridY ?? 0);
                w.WriteEndObject();
            });
            File.AppendAllText(_markersPath, line + Environment.NewLine, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            _ctx?.Logger.Warn($"Failed to append marker to '{_markersPath}': {ex.Message}");
            AddToast($"Failed to write marker: {ex.Message}", OverlayColors.Bad);
        }
    }

    void DrawChecklistPage(IOverlayDraw ui)
    {
        ui.SetNextItemWidth(260f * ui.Scale);
        if (ui.Combo("Checklist", ref _selectedChecklistIdx, _checklistNames))
        {
            _activeChecklist = _checklists[_selectedChecklistIdx];
            _activeStepIdx = 0;
            _stepNoteInput = _activeChecklist.Steps.Count > 0 ? _activeChecklist.Steps[0].Note : "";
            _stepNoteForce.Arm();
        }
        ui.SameLine();
        if (ui.SmallButton("Reload checklists/*.json") && _ctx is not null)
            LoadChecklists(_ctx.ModDirectory);
        ui.SameLine();
        if (ui.Checkbox("HUD strip when hidden", ref _showHudStripWhenHidden))
            SaveClientSettings();

        // Pass-through hotkey bindings
        ui.TextDisabled("Pass-through hotkeys (work while overlay is hidden):");
        DrawHotkeyButton(ui, "Prev", 1, _hkPrevStep); ui.SameLine();
        DrawHotkeyButton(ui, "Next", 2, _hkNextStep); ui.SameLine();
        DrawHotkeyButton(ui, "Pass", 3, _hkMarkPass); ui.SameLine();
        DrawHotkeyButton(ui, "Fail", 4, _hkMarkFail);
        if (_capturingHotkeySlot != 0)
        {
            ui.SameLine();
            ui.TextColored(OverlayColors.Warn, "Press any key (Esc cancels)...");
        }

        ui.Separator();
        if (_activeChecklist is null || _activeChecklist.Steps.Count == 0)
        {
            ui.TextDisabled("No checklist steps.");
            return;
        }

        _activeStepIdx = Math.Clamp(_activeStepIdx, 0, _activeChecklist.Steps.Count - 1);
        ChecklistStep cur = _activeChecklist.Steps[_activeStepIdx];
        int done = _activeChecklist.Steps.Count(static s => s.Status != "pending");
        ui.ProgressBar((float)done / _activeChecklist.Steps.Count, -1f, 0f, $"{done} / {_activeChecklist.Steps.Count} completed");

        ui.SeparatorText($"Active Step {_activeStepIdx + 1}/{_activeChecklist.Steps.Count}: {cur.Title}");
        if (!string.IsNullOrEmpty(cur.Hint)) ui.TextWrapped(cur.Hint, OverlayColors.Muted);
        ui.SetNextItemWidth(-1f);
        ui.InputText("##step_note", ref _stepNoteInput, hint: "Optional marker note...", maxLength: 200, forceSetBuffer: _stepNoteForce.Take(ui.State.RenderedFrames));

        if (ui.Button($"Pass ({VkLabel(_hkMarkPass)})")) MarkCurrentStep("pass");
        ui.SameLine();
        if (ui.Button($"Fail ({VkLabel(_hkMarkFail)})")) MarkCurrentStep("fail");
        ui.SameLine();
        if (ui.Button("Skip")) MarkCurrentStep("skip");
        ui.SameLine();
        if (ui.Button($"Prev ({VkLabel(_hkPrevStep)})"))
        {
            _activeStepIdx = (_activeStepIdx - 1 + _activeChecklist.Steps.Count) % _activeChecklist.Steps.Count;
            _stepNoteInput = _activeChecklist.Steps[_activeStepIdx].Note;
            _stepNoteForce.Arm();
        }
        ui.SameLine();
        if (ui.Button($"Next ({VkLabel(_hkNextStep)})"))
        {
            _activeStepIdx = (_activeStepIdx + 1) % _activeChecklist.Steps.Count;
            _stepNoteInput = _activeChecklist.Steps[_activeStepIdx].Note;
            _stepNoteForce.Arm();
        }

        ui.Separator();
        ui.BeginChild("##chk_steps", 0f, 0f, OverlayChildFlags.Borders);
        for (int i = 0; i < _activeChecklist.Steps.Count; i++)
        {
            ChecklistStep s = _activeChecklist.Steps[i];
            string tag = s.Status switch { "pass" => "[PASS]", "fail" => "[FAIL]", "skip" => "[SKIP]", _ => "[    ]" };
            if (ui.Selectable($"{i + 1}. {tag} {s.Title}{(s.Note.Length > 0 ? $" - {s.Note}" : "")}##cs_{i}", i == _activeStepIdx))
            {
                _activeStepIdx = i;
                _stepNoteInput = s.Note;
                _stepNoteForce.Arm();
            }
        }
        ui.EndChild();
    }

    void DrawHotkeyButton(IOverlayDraw ui, string label, int slot, ushort vk)
    {
        string txt = _capturingHotkeySlot == slot ? $"{label}: [...]" : $"{label}: {VkLabel(vk)}";
        if (ui.SmallButton($"{txt}###hk_{slot}"))
            _capturingHotkeySlot = _capturingHotkeySlot == slot ? 0 : slot;
    }

    void DrawChecklistHudStrip(IOverlayDraw ui, OverlayState st)
    {
        if (_activeChecklist is null || _activeChecklist.Steps.Count == 0) return;
        int idx = Math.Clamp(_activeStepIdx, 0, _activeChecklist.Steps.Count - 1);
        if (!ReferenceEquals(_hudCachedDoc, _activeChecklist) || _hudCachedStep != idx)
        {
            _hudCachedDoc = _activeChecklist;
            _hudCachedStep = idx;
            _hudTitleLine = $"[{idx + 1}/{_activeChecklist.Steps.Count}] {_activeChecklist.Steps[idx].Title}";
        }
        if (_hudCachedPass != _hkMarkPass || _hudCachedFail != _hkMarkFail || _hudCachedPrev != _hkPrevStep || _hudCachedNext != _hkNextStep || _hudHintLine.Length == 0)
        {
            _hudCachedPass = _hkMarkPass;
            _hudCachedFail = _hkMarkFail;
            _hudCachedPrev = _hkPrevStep;
            _hudCachedNext = _hkNextStep;
            _hudHintLine = $"{VkLabel(_hkMarkPass)}=Pass  {VkLabel(_hkMarkFail)}=Fail  {VkLabel(_hkPrevStep)}/{VkLabel(_hkNextStep)}=Step  Ins=Overlay";
        }
        float scale = Math.Max(0.5f, ui.Scale);
        float w = st.DisplayWidth > 0 ? st.DisplayWidth : 1600f;

        ui.SetNextWindowPos(w - (16f * scale), 16f * scale, OverlayCond.Always, 1f, 0f);
        ui.SetNextWindowBgAlpha(0.88f);
        ui.BeginWindow("##lece_checklist_hud", OverlayWindowFlags.HudStrip);
        ui.TextColored(OverlayColors.Gold, _hudTitleLine);
        ui.TextDisabled(_hudHintLine);
        ui.EndWindow();
    }

    static string VkLabel(ushort vk) => vk switch
    {
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        0x2D => "Ins",
        0x24 => "Home",
        0x2E => "Del",
        0x21 => "PgUp",
        0x22 => "PgDn",
        _ => $"0x{vk:X2}",
    };

    // ───────────────────────── Control Plane JSON Helpers ─────────────────────────

    string BuildPacketsJson() => WriteJson(w =>
    {
        w.WriteStartObject();
        w.WriteBoolean("available", _packetSnap is not null);
        if (_packetSnap is { } ps)
        {
            w.WriteNumber("ageMs", Math.Max(0L, (long)(DateTime.UtcNow - _packetSnapReceivedUtc).TotalMilliseconds));
            w.WriteString("receivedUtc", _packetSnapReceivedUtc);
            w.WriteNumber("totalOutgoing", ps.TotalOutgoing);
            w.WriteNumber("packetsPerSec", ps.PacketsPerSec);
            w.WriteStartArray("outgoing");
            foreach (var r in ps.Outgoing)
            {
                w.WriteStartObject();
                w.WriteString("opcode", $"0x{r.Opcode:x4}");
                w.WriteNumber("count", r.Count);
                if (_packetNotes.TryGetValue(r.Opcode, out string? note))
                    w.WriteString("note", note);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        else w.WriteNull("ageMs");
        w.WriteEndObject();
    });

    string HandleDriftAction(string? body)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("reset", out var reset) && reset.ValueKind == JsonValueKind.True)
                    ResetDrift();
            }
            catch (JsonException) { return """{"error":"invalid_json"}"""; }
        }
        RequestSyncIfIdle(Environment.TickCount64);
        return BuildDriftJson();
    }

    string BuildDriftJson() => WriteJson(w =>
    {
        w.WriteStartObject();
        w.WriteBoolean("available", _lastSync is not null);
        w.WriteNumber("lastDriftCells", MathF.Round(_lastDriftCells, 3));
        w.WriteNumber("maxDriftCells", MathF.Round(_maxDriftCells, 3));
        w.WriteNumber("samples", _driftCount);
        w.WriteBoolean("stationary", _stationary);
        if (_lastSync is { } s)
        {
            w.WriteNumber("serverGridX", s.GridX);
            w.WriteNumber("serverGridY", s.GridY);
            w.WriteString("areaId", s.AreaId);
            w.WriteNumber("tickMs", s.TickMs);
        }
        if (_ctx?.Game.World.GetLocalPlayer() is { } p)
        {
            w.WriteNumber("clientGridX", p.GridX);
            w.WriteNumber("clientGridY", p.GridY);
        }
        w.WriteEndObject();
    });
}
