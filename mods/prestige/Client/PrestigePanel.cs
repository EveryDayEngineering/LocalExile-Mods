using System.Globalization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Extend;

namespace Prestige.Client;

internal sealed class PrestigePanel(IClientContext context) : IDisposable
{
    const string CharacterSheet = "Metadata/UI/InGameState/CharacterPanel/CharacterPanel.ui";
    const string RankLayout = "Metadata/UI/Mods/Prestige/Rank.ui";
    const string FoilLayout = "Metadata/UI/Mods/Prestige/Foil.ui";
    const string ControlType = "PrestigeRankLine";
    const string Anchor = "id = pic_difficulty_icon;";
    const string Caption = "Prestige Rank";
    const string StockColour = "Colours.LabelTextColour";
    const int FramesPerSecond = 30;
    const int SweepFrames = 60;
    const float CycleSeconds = SweepFrames / (float)FramesPerSecond + 0.8f;
    static readonly (string Id, string Colour, float Edge)[] FoilLayers = BuildLayers();
    static readonly byte[,] FoilPhases = BuildPhases();
    static readonly string[] Prefixes = Enumerable.Range(0, Caption.Length + 1)
        .Select(length => Caption[..length]).ToArray();

    static (string, string, float)[] BuildLayers()
    {
        (string Colour, float Radius)[] tints =
        [
            // Start one tint above the native caption's measured ink (135, 85, 22).
            ("rgb( 155, 105, 35 )", 3.45f), ("rgb( 176, 126, 50 )", 3.02f),
            ("rgb( 196, 147, 65 )", 2.65f), ("rgb( 216, 168, 83 )", 2.22f),
            ("rgb( 230, 188, 108 )", 1.86f), ("rgb( 240, 207, 139 )", 1.48f),
            ("rgb( 248, 226, 174 )", 1.09f), ("rgb( 255, 245, 211 )", 0.68f),
        ];
        var layers = new List<(string, string, float)>(2 * tints.Length);
        for (int i = 0; i < tints.Length; i++)
            layers.Add(($"prestige_foil_in_{i}", tints[i].Colour, tints[i].Radius));
        for (int i = tints.Length - 2; i >= 0; i--)
            layers.Add(($"prestige_foil_out_{i}", tints[i].Colour, -tints[i + 1].Radius));
        layers.Add(("prestige_foil_restore", StockColour, -tints[0].Radius));
        return layers.ToArray();
    }

    static byte[,] BuildPhases()
    {
        // The extra all-zero phase clears the caption during the pause.
        var phases = new byte[SweepFrames + 1, FoilLayers.Length];
        float radius = FoilLayers[0].Edge;
        for (int frame = 0; frame < SweepFrames; frame++)
        {
            float center = -radius + frame * (Caption.Length + 2 * radius) / (SweepFrames - 1);
            int covering = 0;
            for (int i = FoilLayers.Length - 1; i >= 0; i--)
            {
                int length = Math.Clamp((int)MathF.Floor(center + FoilLayers[i].Edge + 0.5f), 0, Caption.Length);
                // A later, identical prefix already paints this entire layer.
                if (length > covering) phases[frame, i] = (byte)length;
                covering = length;
            }
        }
        return phases;
    }

    static string CaptionLabel(string id, string colour) => $$"""
        begin Label
            id = {{id}};
            location = 0, 0;
            size = 185, 27;
            auto_size = false;
            text_align = MiddleLeft;
            font = Fonts.Small;
            foreground_colour = {{colour}};
            outline_colour = rgb( 0, 0, 0 );
            mouse_enabled = false;
        end
        """;

    static string BuildLayout(bool withFoil)
    {
        string labels = CaptionLabel("prestige_rank_caption", StockColour);
        if (withFoil)
            foreach (var layer in FoilLayers) labels += "\n" + CaptionLabel(layer.Id, layer.Colour);
        return $$"""
            // Character sheet prestige rank.
            <DEFINITIONS>
            begin Frame
                id = prestige_rank_row;
                location = 0, 0;
                size = 330, 27;
                mouse_enabled = false;
                {{labels}}
                begin Label
                    id = prestige_rank_value;
                    location = 185, 0;
                    size = 145, 27;
                    auto_size = false;
                    text_align = MiddleRight;
                    font = Fonts.Small;
                    foreground_colour = Colours.LabelTextColour;
                    outline_colour = rgb( 0, 0, 0 );
                    mouse_enabled = false;
                end
            end
            """;
    }

    readonly HashSet<RankLine> lines = [];
    int? rank;
    bool shimmerEnabled;
    bool disposed;

    internal void Install()
    {
        var source = context.Game.Files.ReadAllText(CharacterSheet);
        int anchor = source?.IndexOf(Anchor, StringComparison.Ordinal) ?? -1;
        int end = anchor < 0 ? -1 : source!.IndexOf("\nend", anchor, StringComparison.Ordinal);
        if (source is null || end < 0)
        {
            context.Logger.Warn("Prestige could not find the character sheet header.");
            return;
        }
        context.Game.Files.RegisterVirtualTextFile(RankLayout, BuildLayout(false));
        context.Game.Files.RegisterVirtualTextFile(FoilLayout, BuildLayout(true));
        context.Game.Ui.RegisterControl(ControlType, () => new RankLine(this, context));
        if (!source.Contains("begin " + ControlType, StringComparison.Ordinal))
        {
            string withRank = source.Insert(end, $"\n\tbegin {ControlType}\n\tend");
            context.Game.Files.RegisterVirtualTextFile(CharacterSheet, withRank);
        }
    }

    internal void SetRank(int? value, bool shimmer = false)
    {
        if (rank == value && shimmerEnabled == shimmer) return;
        rank = value;
        shimmerEnabled = shimmer;
        foreach (var line in lines) line.Show(rank, shimmer);
    }

    async Task AttachAfterParsing(RankLine line, IUiControl host)
    {
        try
        {
            // The factory runs before the parser attaches the custom frame to the stock icon.
            await context.Scheduler.RunOnGameThreadAsync(() =>
            {
                if (disposed || !lines.Contains(line)) return;
                // A custom Frame is centered in the stock 28-wide act icon. Align the
                // 330-wide row's left edge with that icon and its baseline one line above Life.
                host.SetPosition((330 - 28) / 2f, 32);
                host.SetSize(330, 27);
                line.Ready(host);
            });
        }
        catch (Exception error)
        {
            context.Logger.Error("Could not attach Prestige Rank to the character sheet.", error);
        }
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var line in lines.ToArray()) line.OnDestroy();
    }

    sealed class RankLine(PrestigePanel panel, IClientContext context) : ICustomUiControl
    {
        IUiControl? host;
        IUiWindow? row;
        ILabel? value;
        ILabel[]? layers;
        bool triedFoil;
        bool triedBase;
        bool animate;
        bool clearWhenVisible;
        bool paused;
        readonly byte[] displayed = new byte[FoilLayers.Length];
        int phase = SweepFrames;
        float elapsed;
        float untilSample;
        public string ControlTypeName => ControlType;

        public void OnInitialize(IUiControl hostControl)
        {
            if (!panel.disposed && panel.lines.Add(this))
                _ = panel.AttachAfterParsing(this, hostControl);
        }

        internal void Ready(IUiControl hostControl)
        {
            host = hostControl;
            Show(panel.rank, panel.shimmerEnabled);
        }

        void TryAttach(IUiControl parent, bool withFoil)
        {
            IUiWindow? candidate = null;
            try
            {
                candidate = context.Game.Ui.CreateWindowInto(parent, withFoil ? FoilLayout : RankLayout);
                if (candidate.NativeHandle == 0) throw new InvalidOperationException("Native row could not be created.");
                candidate.Visible = false;
                var caption = candidate.Require<ILabel>("prestige_rank_caption");
                var number = candidate.Require<ILabel>("prestige_rank_value");
                if (caption.NativeHandle == 0 || number.NativeHandle == 0)
                    throw new InvalidOperationException("Native rank labels could not be bound.");
                ILabel[]? highlights = null;
                if (withFoil)
                {
                    highlights = FoilLayers.Select(layer => candidate.Require<ILabel>(layer.Id)).ToArray();
                    if (highlights.Any(label => label.NativeHandle == 0))
                        throw new InvalidOperationException("Native shimmer labels could not be bound.");
                }
                caption.Text = Caption;
                var previous = row;
                row = candidate;
                candidate = null;
                value = number;
                layers = highlights;
                previous?.Dispose();
            }
            catch (Exception error)
            {
                context.Logger.Error(withFoil ? "Could not attach the optional prestige shimmer." :
                    "Could not attach the prestige rank row.", error);
            }
            finally
            {
                candidate?.Dispose();
            }
        }

        internal void Show(int? rank, bool shimmer)
        {
            if (host is null) return;
            if (rank.HasValue && shimmer && !triedFoil)
            {
                triedFoil = true;
                TryAttach(host, true);
            }
            if (rank.HasValue && row is null && !triedBase)
            {
                triedBase = true;
                TryAttach(host, false);
            }
            if (row is null || value is null) return;
            if (rank.HasValue) value.Text = rank.Value.ToString(CultureInfo.InvariantCulture);
            row.Visible = rank.HasValue;
            animate = rank.HasValue && shimmer && layers is not null;
            clearWhenVisible = rank.HasValue && !animate && phase != SweepFrames;
            if (clearWhenVisible && row.Visible) SetPhase(SweepFrames);
            elapsed = 0;
            untilSample = 0;
            paused = false;
        }

        public void OnDestroy()
        {
            panel.lines.Remove(this);
            var window = row;
            row = null;
            host = null;
            value = null;
            layers = null;
            animate = false;
            clearWhenVisible = false;
            // LECE invokes this before the native parent's children are released.
            window?.Dispose();
        }

        public void OnPropertyChanged(string propertyName, string value) { }

        public void OnFrame(float deltaSeconds)
        {
            if ((!animate && !clearWhenVisible) || row is null) return;
            if (!paused)
            {
                elapsed += deltaSeconds;
                if (elapsed >= CycleSeconds) elapsed %= CycleSeconds;
            }
            untilSample -= deltaSeconds;
            if (untilSample > 0) return;
            if (!row.Visible)
            {
                paused = true;
                untilSample = 0.25f;
                return;
            }
            paused = false;
            int next = animate ? Math.Min((int)(elapsed * FramesPerSecond), SweepFrames) : SweepFrames;
            if (phase != next) SetPhase(next);
            untilSample = (next == SweepFrames ? CycleSeconds : (next + 1f) / FramesPerSecond) - elapsed;
        }

        void SetPhase(int next)
        {
            if (layers is null) return;
            for (int i = 0; i < layers.Length; i++)
            {
                byte length = FoilPhases[next, i];
                if (displayed[i] == length) continue;
                layers[i].Text = Prefixes[length];
                displayed[i] = length;
            }
            phase = next;
            clearWhenVisible = false;
        }
    }
}
