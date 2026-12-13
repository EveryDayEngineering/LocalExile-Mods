using System.Globalization;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.SkipCampaign.Client;

/// <summary>
/// Client half of <c>skip-campaign</c> targeting <c>LocalExile.Client.Sdk</c> (<c>&gt;=1.6.11 &lt;2.0.0</c>).
/// Injects an opt-in <c>Skip Campaign</c> mode checkbox into every <c>0xdc35</c> league card via
/// <see cref="ScreenSlot.LeagueCardModes"/> with warm-gold typography and scope/destination tooltips, keeps a
/// centered <c>760×76 VU</c> mirror bar docked above the Create Character name frame via
/// <see cref="ScreenSlot.CreateCharacterBar"/> displaying the configured destination and no-equipment warning,
/// tags (or removes) <c>skip_campaign</c> on outgoing <c>C-&gt;S 0x12</c> (<c>CreateCharacter.S78</c>), resets cleanly
/// on abandonment/disconnect/success while preserving state across failed name submission, and displays a HUD toast
/// via <see cref="IToastService"/> on first arrival.
/// </summary>
public sealed class SkipCampaignClientMod : IClientMod
{
    private const float CreateCharacterBarWidth = 760f;
    private const float CreateCharacterBarHeight = 76f;
    private const float CreateCharacterBarGapAboveParent = 22f;
    private const float PositionToleranceVu = 1.0f;
    private const float ArrivalToastDurationSeconds = 7.0f;

    private const uint WarmGoldRgba = 0xE3C292FFu;
    private const uint MutedLabelRgba = 0xB7AB98FFu;
    private const uint WarningAmberRgba = 0xF0B866FFu;
    private const uint CreamBodyRgba = 0xE8E0D0FFu;

    private const string WarmGoldColorExpr = "rgb(227, 194, 146)";
    private const string MutedLabelColorExpr = "rgb(183, 171, 152)";
    private const string WarningAmberColorExpr = "rgb(240, 184, 102)";

    private const string EmbeddedCreateCharacterBarUi = """
        // Skip Campaign — CreateCharacterBar mirror toggle fallback.

        <DEFINITIONS>

        begin Frame
        	id = skip_campaign_bar;
        	size = 760, 76;
        	visible = true;
        	mouse_enabled = true;
        	propagate_properties = false;
        	border = normal,
        		"Art/2DArt/UIImages/Common/OrnateTopLeft", "Art/2DArt/UIImages/Common/OrnateTop", "Art/2DArt/UIImages/Common/OrnateTopRight",
        		"Art/2DArt/UIImages/Common/OrnateLeft", "Art/2DArt/UIImages/Common/OrnateRight",
        		"Art/2DArt/UIImages/Common/OrnateBottomLeft", "Art/2DArt/UIImages/Common/OrnateBottom", "Art/2DArt/UIImages/Common/OrnateBottomRight";
        	border_position = outside;
        	background = "Art/2DArt/UIImages/Common/Background1", tile;

        	begin CheckBox
        		id = skip_campaign_checkbox;
        		location = 18, 12;
        		size = 310, 52;
        		font = Fonts.NormalSC;
        		foreground_colour = rgb( 227, 194, 146 );
        		text_side = right;
        		text = "Skip Campaign";
        		visible = true;
        	end

        	begin Label
        		id = skip_campaign_status;
        		location = 340, 10;
        		size = 402, 30;
        		auto_size = false;
        		font = Fonts.NormalSC;
        		foreground_colour = rgb( 183, 171, 152 );
        		text = "Normal Start · Act 1";
        	end

        	begin Label
        		id = skip_campaign_warning;
        		location = 340, 42;
        		size = 402, 26;
        		auto_size = false;
        		font = Fonts.Normal;
        		foreground_colour = rgb( 183, 171, 152 );
        		text = "Applies to next character";
        	end
        end
        """;

    // League IDs visible on the active LeagueOverlay fill (rebuilt on each overlay fill).
    private readonly HashSet<string> _leagueIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IDisposable> _leagueCardTooltips = [];
    private readonly HashSet<string> _deliveredNoticeKeys = new(StringComparer.OrdinalIgnoreCase);

    private IClientContext? _context;
    private ILeagueModeRegistration? _leagueModeReg;
    private ISlotAttachment? _barAttachment;
    private IUiControl? _boundBarControl;
    private ICheckBox? _mirrorCheckBox;
    private ILabel? _mirrorStatusLabel;
    private ILabel? _mirrorWarningLabel;
    private IDisposable? _barTooltipBinding;
    private ulong? _activeToastId;

    private string _settingsAreaId = SkipCampaignProtocol.DefaultStartingAreaId;
    private int _settingsLevel = SkipCampaignProtocol.DefaultStartingLevel;
    private SkipCampaignConfigSync? _serverConfig;

    private bool _optIn;
    private bool _syncingUi;
    private bool _unloading;

    public ILeagueModeRegistration? LeagueModeRegistration => _leagueModeReg;
    public ISlotAttachment? CreateCharacterBarAttachment => _barAttachment;

    /// <summary>The choice for the character being created: shared across leagues for the active creation attempt.</summary>
    public bool OptIn => _optIn;
    public SkipCampaignAppliedNotice? LastAppliedNotice { get; private set; }
    public ulong? LastToastId { get; private set; }
    public int PreservedOnFailureCount { get; private set; }

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _unloading = false;
        _context = context;
        IGameServices game = context.Game;

        RefreshConfiguredTargetFromSettings();

        if (!game.Files.Exists(SkipCampaignProtocol.CreateCharacterBarUiPath))
        {
            context.TrackDisposable(game.Files.RegisterVirtualTextFile(
                SkipCampaignProtocol.CreateCharacterBarUiPath,
                EmbeddedCreateCharacterBarUi,
                priority: 50));
        }

        _leagueModeReg = game.Screens.RegisterLeagueCardMode(
            new LeagueModeCheckboxOptions(
                Id: SkipCampaignProtocol.OptionKey,
                Caption: SkipCampaignProtocol.CheckboxCaption,
                DefaultChecked: false,
                Order: 10,
                Tooltip: FormatStaticTooltipSummary(),
                NaturalWidth: 230f),
            OnLeagueCardModeChanged);
        context.TrackDisposable(_leagueModeReg);

        _barAttachment = game.Screens.RegisterSlot(
            ScreenSlot.CreateCharacterBar,
            SkipCampaignProtocol.CreateCharacterBarSlotId,
            SkipCampaignProtocol.CreateCharacterBarUiPath,
            new SlotAttachmentOptions(
                Order: 10,
                Width: CreateCharacterBarWidth,
                Height: CreateCharacterBarHeight,
                Spacing: CreateCharacterBarGapAboveParent,
                Tooltip: null));
        _barAttachment.Mounted += OnBarMounted;
        _barAttachment.Unmounted += OnBarUnmounted;
        context.TrackDisposable(_barAttachment);

        game.Screens.PreGameScreenChanged += OnPreGameScreenChanged;
        game.Screens.LeagueOverlayFilled += OnLeagueOverlayFilled;
        game.Screens.HudChanged += OnHudChanged;
        game.PreGame.CharacterCreating += OnCharacterCreating;
        game.PreGame.CharacterCreated += OnCharacterCreated;
        game.Lifecycle.Frame += OnFrame;
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.Disconnected += OnDisconnected;
        context.Settings.Changed += OnSettingsChanged;

        context.TrackDisposable(context.Net.On<SkipCampaignAppliedNotice>(
            notice => DispatchOnGameThread(() => HandleAppliedNotice(notice))));
        context.TrackDisposable(context.Net.On<SkipCampaignConfigSync>(
            config => DispatchOnGameThread(() => HandleConfigSync(config))));

        if (game.Screens.CurrentPreGameScreen == PreGameScreen.CreateCharacter)
        {
            BindAndSyncMirrorControl();
        }
    }

    public void Unload()
    {
        _unloading = true;

        if (_context is not null)
        {
            IGameServices game = _context.Game;
            game.Screens.PreGameScreenChanged -= OnPreGameScreenChanged;
            game.Screens.LeagueOverlayFilled -= OnLeagueOverlayFilled;
            game.Screens.HudChanged -= OnHudChanged;
            game.PreGame.CharacterCreating -= OnCharacterCreating;
            game.PreGame.CharacterCreated -= OnCharacterCreated;
            game.Lifecycle.Frame -= OnFrame;
            game.Lifecycle.AreaLeft -= OnAreaLeft;
            game.Lifecycle.Disconnected -= OnDisconnected;
            _context.Settings.Changed -= OnSettingsChanged;
        }

        if (_barAttachment is not null)
        {
            _barAttachment.Mounted -= OnBarMounted;
            _barAttachment.Unmounted -= OnBarUnmounted;
        }

        UnbindMirrorControl();
        DisposeLeagueCardTooltips();
        DismissActiveToast();

        if (_leagueModeReg is not null)
        {
            _leagueModeReg.Dispose();
            _leagueModeReg = null;
        }

        if (_barAttachment is not null)
        {
            _barAttachment.Dispose();
            _barAttachment = null;
        }

        _leagueIds.Clear();
        _deliveredNoticeKeys.Clear();
        _serverConfig = null;
        _optIn = false;
        _syncingUi = false;
        _context = null;
    }

    private void OnSettingsChanged() => DispatchOnGameThread(() =>
    {
        if (_unloading)
        {
            return;
        }

        RefreshConfiguredTargetFromSettings();
        _serverConfig = null;
        SyncMirrorControlState();
    });

    private void OnBarMounted(IUiControl _)
    {
        if (_unloading)
        {
            return;
        }

        if (_context?.Game.Screens.CurrentPreGameScreen == PreGameScreen.CreateCharacter)
        {
            BindAndSyncMirrorControl();
        }
        else
        {
            UnbindMirrorControl();
        }
    }

    private void OnBarUnmounted()
    {
        if (_unloading)
        {
            return;
        }

        UnbindMirrorControl();
    }

    private void OnLeagueCardModeChanged(string leagueId, bool isChecked)
    {
        if (_unloading || _syncingUi || string.IsNullOrWhiteSpace(leagueId))
        {
            return;
        }

        _leagueIds.Add(leagueId);
        SetOptIn(isChecked);
    }

    private void OnLeagueOverlayFilled(LeagueOverlayFilledEventArgs args)
    {
        if (_unloading)
        {
            return;
        }

        DisposeLeagueCardTooltips();
        _leagueIds.Clear();

        if (args is null || args.Cards.Count == 0)
        {
            return;
        }

        _context?.Logger.Info($"LeagueOverlayFilled: cards={args.Cards.Count} [{string.Join(", ", args.Cards.Select(c => $"{c.LeagueId}(stack=0x{c.ModeStackHandle:X},stock={c.StockCheckboxCount})"))}]");

        foreach (LeagueCardInfo card in args.Cards)
        {
            _leagueIds.Add(card.LeagueId);
            EnhanceLeagueCardCheckbox(card);
        }

        SetOptIn(_optIn);
    }

    private void EnhanceLeagueCardCheckbox(LeagueCardInfo card)
    {
        if (_context is null || card.ModeStackHandle == nint.Zero)
        {
            return;
        }

        try
        {
            IUiControl? modeStack = _context.Game.Ui.WrapControl(card.ModeStackHandle);
            if (modeStack is null)
            {
                return;
            }

            IReadOnlyList<IUiControl> children = modeStack.GetChildren();
            if (children.Count == 0)
            {
                return;
            }

            IUiControl? target = null;
            int searchStart = Math.Clamp(card.StockCheckboxCount, 0, children.Count);
            for (int i = searchStart; i < children.Count; i++)
            {
                if (IsSkipCampaignCheckBox(children[i]))
                {
                    target = children[i];
                    break;
                }
            }

            if (target is null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    if (IsSkipCampaignCheckBox(children[i]))
                    {
                        target = children[i];
                        break;
                    }
                }
            }

            if (target is null && searchStart < children.Count)
            {
                target = children[searchStart];
            }

            if (target is null)
            {
                return;
            }

            ApplyWarmGoldCheckBoxColor(target);
            _leagueCardTooltips.Add(_context.Game.Tooltips.AttachTooltip(target, BuildCreationTooltip));
        }
        catch (Exception ex)
        {
            _context.Logger.Debug($"LeagueCard checkbox polish skipped for '{card.LeagueId}': {ex.Message}");
        }
    }

    private void OnPreGameScreenChanged(PreGameScreenChangedEventArgs args)
    {
        if (_unloading || args is null)
        {
            return;
        }

        if (args.Current != PreGameScreen.LeagueOverlay)
        {
            DisposeLeagueCardTooltips();
        }

        if (args.Current == PreGameScreen.CreateCharacter)
        {
            BindAndSyncMirrorControl();
            return;
        }

        UnbindMirrorControl();

        // Preserve _optIn ONLY while moving between LeagueOverlay and CreateCharacter within
        // the active character creation flow. Leaving creation (Back to SelectCharacter, Login,
        // entering game, or Unknown) resets _optIn so an abandoned attempt never strips the next character's kit.
        if (args.Current != PreGameScreen.LeagueOverlay)
        {
            ResetCreationSelection();
        }
    }

    private void OnFrame(float dt)
    {
        if (_unloading || _context is null)
        {
            return;
        }

        if (_context.Game.Screens.CurrentPreGameScreen != PreGameScreen.CreateCharacter)
        {
            if (_boundBarControl is not null)
            {
                UnbindMirrorControl();
            }

            return;
        }

        IUiControl? currentControl = _barAttachment is { IsAttached: true } ? _barAttachment.Control : null;
        if (!ReferenceEquals(currentControl, _boundBarControl))
        {
            BindAndSyncMirrorControl();
        }
        else if (_boundBarControl is not null)
        {
            EnsureMirrorControlPositioned(_boundBarControl);
        }
    }

    private void OnCharacterCreating(CharacterCreateContext ctx)
    {
        if (_unloading || ctx is null)
        {
            return;
        }

        if (_context?.Game.Screens.CurrentPreGameScreen == PreGameScreen.CreateCharacter)
        {
            IUiControl? currentControl = _barAttachment is { IsAttached: true } ? _barAttachment.Control : null;
            if (!ReferenceEquals(currentControl, _boundBarControl))
            {
                BindAndSyncMirrorControl();
            }
        }

        if (_optIn)
        {
            ctx.SetOption(SkipCampaignProtocol.OptionKey, SkipCampaignProtocol.OptionEnabledValue);
            _context?.Logger.Info($"CharacterCreating: attached skip_campaign=1 for '{ctx.Name}' in '{ctx.League}'.");
        }
        else
        {
            ctx.RemoveOption(SkipCampaignProtocol.OptionKey);
            _context?.Logger.Info($"CharacterCreating: normal start for '{ctx.Name}' in '{ctx.League}'.");
        }
    }

    private void OnCharacterCreated(CharacterCreatedEventArgs args)
    {
        if (_unloading || args is null)
        {
            return;
        }

        if (!args.Succeeded)
        {
            PreservedOnFailureCount++;
            return;
        }

        SetOptIn(false);
    }

    private void OnAreaLeft(string _)
    {
        if (_unloading)
        {
            return;
        }

        DismissActiveToast();
    }

    private void OnHudChanged(HudChangedEventArgs args)
    {
        if (_unloading)
        {
            return;
        }

        if (args.NewHud == nint.Zero || args.OldHud != nint.Zero)
        {
            DismissActiveToast();
        }
    }

    private void OnDisconnected(string? _) => DispatchOnGameThread(() =>
    {
        if (_unloading)
        {
            return;
        }

        _serverConfig = null;
        UnbindMirrorControl();
        DisposeLeagueCardTooltips();
        DismissActiveToast();
        ResetCreationSelection();
    });

    private void HandleConfigSync(SkipCampaignConfigSync config)
    {
        if (_unloading || config is null)
        {
            return;
        }

        _serverConfig = config;
        SyncMirrorControlState();
    }

    private void HandleAppliedNotice(SkipCampaignAppliedNotice notice)
    {
        if (_unloading || _context is null || notice is null)
        {
            return;
        }

        string dedupeKey = !string.IsNullOrWhiteSpace(notice.CharacterId)
            ? notice.CharacterId.Trim()
            : $"{notice.League}:{notice.CharacterName}";
        if (!_deliveredNoticeKeys.Add(dedupeKey))
        {
            return;
        }

        LastAppliedNotice = notice;
        string townName = !string.IsNullOrWhiteSpace(notice.StartingAreaName)
            ? notice.StartingAreaName.Trim()
            : SkipCampaignProtocol.FormatAreaDisplayName(notice.StartingAreaId);
        string toastBody = string.Create(
            CultureInfo.InvariantCulture,
            $"Level {notice.StartingLevel} · {townName}\nDetails posted to chat.");

        DismissActiveToast();
        try
        {
            ulong toastId = _context.Game.Toasts.Show(
                "Campaign Skipped",
                toastBody,
                ToastSeverity.Success,
                TimeSpan.FromSeconds(ArrivalToastDurationSeconds));
            _activeToastId = toastId;
            LastToastId = toastId;
        }
        catch (Exception ex)
        {
            _context.Logger.Warn($"Could not display arrival toast ({ex.Message}); summary remains in chat.");
        }
    }

    private void DismissActiveToast()
    {
        ulong? toastId = _activeToastId;
        _activeToastId = null;
        if (toastId.HasValue && _context is not null)
        {
            try
            {
                _context.Game.Toasts.Dismiss(toastId.Value);
            }
            catch
            {
            }
        }
    }

    private void ResetCreationSelection()
    {
        SetOptIn(false);
        _leagueIds.Clear();
    }

    private void BindAndSyncMirrorControl()
    {
        if (_context is null || _context.Game.Screens.CurrentPreGameScreen != PreGameScreen.CreateCharacter)
        {
            UnbindMirrorControl();
            return;
        }

        IUiControl? control = _barAttachment is { IsAttached: true } ? _barAttachment.Control : null;
        if (ReferenceEquals(control, _boundBarControl))
        {
            if (control is not null)
            {
                EnsureMirrorControlPositioned(control);
            }

            SyncMirrorControlState();
            return;
        }

        UnbindMirrorControl();
        if (control is null)
        {
            return;
        }

        _boundBarControl = control;
        EnsureMirrorControlPositioned(control);

        _mirrorCheckBox = control.Find<ICheckBox>(SkipCampaignProtocol.CreateCharacterCheckBoxId);
        _mirrorStatusLabel = control.Find<ILabel>(SkipCampaignProtocol.CreateCharacterStatusLabelId);
        _mirrorWarningLabel = control.Find<ILabel>(SkipCampaignProtocol.CreateCharacterWarningLabelId);

        if (_mirrorCheckBox is not null)
        {
            _mirrorCheckBox.CheckedChanged += OnMirrorCheckBoxChanged;
            ApplyWarmGoldCheckBoxColor(_mirrorCheckBox);
        }

        try
        {
            _barTooltipBinding = _context.Game.Tooltips.AttachTooltip(control, BuildCreationTooltip);
        }
        catch
        {
        }

        SyncMirrorControlState();
    }

    private void EnsureMirrorControlPositioned(IUiControl control)
    {
        // Always size BEFORE positioning so centered offset measurement uses the final 760x76 VU footprint.
        UiRect rect = control.Rect;
        if (Math.Abs(rect.Width - CreateCharacterBarWidth) > 0.5f ||
            Math.Abs(rect.Height - CreateCharacterBarHeight) > 0.5f)
        {
            control.SetSize(CreateCharacterBarWidth, CreateCharacterBarHeight);
            control.UpdateLayout();
            rect = control.Rect;
        }

        UiRect parentRect = control.Parent?.Rect ?? default;
        if (parentRect.Width <= 0f || parentRect.Height <= 0f)
        {
            return;
        }

        float targetX = MathF.Round(parentRect.X + ((parentRect.Width - CreateCharacterBarWidth) / 2f));
        float targetY = MathF.Round(parentRect.Height < 600f && parentRect.Y >= CreateCharacterBarHeight + CreateCharacterBarGapAboveParent
            ? parentRect.Y - CreateCharacterBarHeight - CreateCharacterBarGapAboveParent
            : Math.Max(0f, parentRect.Y + parentRect.Height - 218f - CreateCharacterBarHeight - CreateCharacterBarGapAboveParent));

        if (Math.Abs(rect.X - targetX) > PositionToleranceVu ||
            Math.Abs(rect.Y - targetY) > PositionToleranceVu)
        {
            control.MoveTo(targetX, targetY);
        }
    }

    private void UnbindMirrorControl()
    {
        if (_mirrorCheckBox is not null)
        {
            _mirrorCheckBox.CheckedChanged -= OnMirrorCheckBoxChanged;
            _mirrorCheckBox = null;
        }

        if (_barTooltipBinding is not null)
        {
            try
            {
                _barTooltipBinding.Dispose();
            }
            catch
            {
            }

            _barTooltipBinding = null;
        }

        _mirrorStatusLabel = null;
        _mirrorWarningLabel = null;
        _boundBarControl = null;
    }

    private void DisposeLeagueCardTooltips()
    {
        foreach (IDisposable binding in _leagueCardTooltips)
        {
            try
            {
                binding.Dispose();
            }
            catch
            {
            }
        }

        _leagueCardTooltips.Clear();
    }

    private void OnMirrorCheckBoxChanged(bool isChecked)
    {
        if (_unloading || _syncingUi)
        {
            return;
        }

        SetOptIn(isChecked);
    }

    private void SetOptIn(bool isChecked)
    {
        _optIn = isChecked;
        _syncingUi = true;
        try
        {
            foreach (string leagueId in _leagueIds)
            {
                _leagueModeReg?.SetChecked(leagueId, isChecked);
            }
        }
        finally
        {
            _syncingUi = false;
        }

        SyncMirrorControlState();
    }

    private void SyncMirrorControlState()
    {
        if (_mirrorCheckBox is not null)
        {
            _syncingUi = true;
            try
            {
                if (_mirrorCheckBox.IsChecked != _optIn)
                {
                    _mirrorCheckBox.IsChecked = _optIn;
                }
            }
            finally
            {
                _syncingUi = false;
            }
        }

        if (_mirrorStatusLabel is not null)
        {
            if (_optIn)
            {
                _mirrorStatusLabel.Text = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{GetEffectiveAreaName()} · Lv {GetEffectiveLevel()}");
                _mirrorStatusLabel.ForegroundColor = WarmGoldColorExpr;
                _mirrorStatusLabel.SetForegroundColorRgba(WarmGoldRgba);
            }
            else
            {
                _mirrorStatusLabel.Text = "Normal Start · Act 1";
                _mirrorStatusLabel.ForegroundColor = MutedLabelColorExpr;
                _mirrorStatusLabel.SetForegroundColorRgba(MutedLabelRgba);
            }
        }

        if (_mirrorWarningLabel is not null)
        {
            if (_optIn)
            {
                _mirrorWarningLabel.Text = "Starts without equipment";
                _mirrorWarningLabel.ForegroundColor = WarningAmberColorExpr;
                _mirrorWarningLabel.SetForegroundColorRgba(WarningAmberRgba);
            }
            else
            {
                _mirrorWarningLabel.Text = "Applies to next character";
                _mirrorWarningLabel.ForegroundColor = MutedLabelColorExpr;
                _mirrorWarningLabel.SetForegroundColorRgba(MutedLabelRgba);
            }
        }
    }

    private TooltipContent BuildCreationTooltip()
    {
        string dest = string.Create(
            CultureInfo.InvariantCulture,
            $"Destination: {GetEffectiveAreaName()} · Level {GetEffectiveLevel()}");
        return TooltipContent.FromLines(
            "Skip Campaign",
            [
                new TooltipLine("Applies to your next created character across all leagues.", RgbaColor: CreamBodyRgba),
                new TooltipLine(dest, Color: WarmGoldColorExpr, RgbaColor: WarmGoldRgba),
                new TooltipLine("Starts without equipment (no weapon, gem, flasks, or scrolls).", Color: WarningAmberColorExpr, RgbaColor: WarningAmberRgba),
            ],
            titleColor: WarmGoldColorExpr);
    }

    private string FormatStaticTooltipSummary() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Applies to your next created character across all leagues. Destination: {GetEffectiveAreaName()} · Level {GetEffectiveLevel()}. Starts without equipment.");

    private string GetEffectiveAreaName()
    {
        if (_serverConfig is { StartingAreaName.Length: > 0 } synced)
        {
            return synced.StartingAreaName;
        }

        if (_serverConfig is { StartingAreaId.Length: > 0 } syncedId)
        {
            return SkipCampaignProtocol.FormatAreaDisplayName(syncedId.StartingAreaId);
        }

        return SkipCampaignProtocol.FormatAreaDisplayName(_settingsAreaId);
    }

    private int GetEffectiveLevel()
    {
        int level = _serverConfig?.StartingLevel ?? _settingsLevel;
        return Math.Clamp(level, 1, 100);
    }

    private void RefreshConfiguredTargetFromSettings()
    {
        if (_context is null)
        {
            return;
        }

        try
        {
            IReadOnlyDictionary<string, object?> values = _context.Settings.GetRawValues();
            if (TryReadStringSetting(values, "startingAreaId", out string? areaId) &&
                !string.IsNullOrWhiteSpace(areaId))
            {
                _settingsAreaId = areaId.Trim();
            }

            if (TryReadIntSetting(values, "startingLevel", out int level))
            {
                _settingsLevel = Math.Clamp(level, 1, 100);
            }
        }
        catch
        {
        }
    }

    private static bool TryReadStringSetting(IReadOnlyDictionary<string, object?> values, string key, out string? result)
    {
        result = null;
        foreach (KeyValuePair<string, object?> kv in values)
        {
            if (!string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (kv.Value is string s)
            {
                result = s;
                return true;
            }

            if (kv.Value is JsonElement el && el.ValueKind == JsonValueKind.String)
            {
                result = el.GetString();
                return true;
            }
        }

        return false;
    }

    private static bool TryReadIntSetting(IReadOnlyDictionary<string, object?> values, string key, out int result)
    {
        result = 0;
        foreach (KeyValuePair<string, object?> kv in values)
        {
            if (!string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            switch (kv.Value)
            {
                case int i:
                    result = i;
                    return true;
                case long l:
                    result = (int)Math.Clamp(l, int.MinValue, int.MaxValue);
                    return true;
                case double d:
                    result = (int)Math.Round(d);
                    return true;
                case JsonElement el when el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int jv):
                    result = jv;
                    return true;
            }
        }

        return false;
    }

    private static bool IsSkipCampaignCheckBox(IUiControl control)
    {
        if (string.Equals(control.Text?.Trim(), SkipCampaignProtocol.CheckboxCaption, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (IUiControl child in control.GetChildren())
        {
            if (child is ILabel label &&
                string.Equals(label.Text?.Trim(), SkipCampaignProtocol.CheckboxCaption, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void ApplyWarmGoldCheckBoxColor(IUiControl checkBox)
    {
        foreach (IUiControl child in checkBox.GetChildren())
        {
            if (child is ILabel label)
            {
                label.ForegroundColor = WarmGoldColorExpr;
                label.SetForegroundColorRgba(WarmGoldRgba);
            }
        }
    }

    private void DispatchOnGameThread(Action action)
    {
        IClientContext? context = _context;
        if (_unloading || context is null)
        {
            return;
        }

        if (context.Scheduler.IsOnGameThread)
        {
            action();
            return;
        }

        context.Scheduler.RunOnGameThread(() =>
        {
            if (_unloading || _context is null)
            {
                return;
            }

            action();
        });
    }
}
