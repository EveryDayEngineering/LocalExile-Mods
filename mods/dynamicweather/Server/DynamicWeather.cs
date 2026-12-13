using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>
/// Dynamic Weather & Time: rolls coherent per-instance time-of-day lighting (.env), global weather (.env), and
/// optional attached particle weather emitters (.ao) with indoor/outdoor, biome climate, and hot/cold vibe rules.
/// Compatible with both upstream LocalExile and modded forks using only standard Game/Modding APIs.
/// </summary>
public sealed class DynamicWeatherMod : IMod
{
    readonly object _gate = new();
    string LayerKey => $"dynamicweather:{_context!.Lifetime.Generation}";
    bool Active => _context?.Lifetime.IsActive == true;

    [Flags]
    public enum VibeTag
    {
        None = 0,
        Indoor = 1 << 0,
        Outdoor = 1 << 1,
        Cold = 1 << 2,
        Hot = 1 << 3,
        Normal = 1 << 4,
        Wild = 1 << 5,
        Relaxing = 1 << 6,
    }

    public enum TimeBucket { Day, DawnDusk, Night, SpecialHue }
    public enum BiomeClimate { Neutral, Hot, Cold }

    public sealed record Settings(
        bool Enabled = true,
        DefaultAreaSettings? DefaultArea = null,
        WhereSettings? Where = null,
        TimeOfDaySettings? TimeOfDay = null,
        WeatherSettings? Weather = null,
        AoParticleSettings? AoParticles = null,
        CoherenceSettings? Coherence = null,
        VibeSettings? Vibes = null,
        PresentationSettings? Presentation = null);

    public sealed record DefaultAreaSettings(bool Enabled = true, int ChancePct = 35);
    public sealed record WhereSettings(bool Maps = true, bool Campaign = true, bool Towns = false, bool Hideouts = false);
    public sealed record TimeOfDaySettings(bool Enabled = true, int ChancePct = 65, int DayWeight = 35, int DawnDuskWeight = 35, int NightWeight = 18, int SpecialHueWeight = 12);
    public sealed record WeatherSettings(bool Enabled = true, int ChancePct = 45, bool OverlaysOnly = true);
    public sealed record AoParticleSettings(bool Enabled = true, string Mode = "stack", int ChancePct = 45, int ScalePct = 100);
    public sealed record CoherenceSettings(bool EnforceIndoorOutdoor = true, bool EnforceBiomeClimate = true, bool EnforceLayerCompatibility = true);
    public sealed record VibeSettings(
        bool RelaxingOnly = false,
        bool AllowNormal = true, int NormalWeight = 100,
        bool AllowRelaxing = true, int RelaxingWeight = 100,
        bool AllowCold = true, int ColdWeight = 80,
        bool AllowHot = true, int HotWeight = 80,
        bool AllowWild = true, int WildWeight = 25);
    public sealed record PresentationSettings(int TransitionSeconds = 2, bool AnnounceInChat = false, bool Commands = true, bool AllowSettingsCommands = false);

    public sealed record EnvPreset(string Key, string Name, string EnvId, ushort Row, TimeBucket? Bucket, bool IsOverlay, VibeTag Tags);
    public sealed record AoPreset(string Key, string Name, string AoPath, VibeTag Tags);
    public sealed record AreaProfile(string Id, string Name, bool IsTown, bool IsHideout, bool IsMapArea, bool IsIndoor, BiomeClimate Climate);

    public sealed record InstanceRoll(EnvPreset? Time = null, EnvPreset? Weather = null, AoPreset? Ao = null)
    {
        public bool KeptDefault => Time is null && Weather is null && Ao is null;
    }

    sealed class PlayerVisualState
    {
        public InstanceRoll? Applied;
        public uint AoObjectId;
    }

    sealed class UnloadCleanup(DynamicWeatherMod owner) : IDisposable
    {
        public void Dispose() => owner.CleanupAllPlayers();
    }

    IModContext? _context;
    Action<string> _log = _ => { };
    Settings _s = new();

    readonly List<EnvPreset> _timePresets = [];
    readonly List<EnvPreset> _weatherPresets = [];
    readonly List<AoPreset> _aoPresets = [];
    readonly Dictionary<string, AreaProfile> _areasById = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<ushort, AreaProfile> _areasByHash = [];

    readonly ConditionalWeakTable<InstanceState, InstanceRoll> InstanceRolls = new();
    readonly ConditionalWeakTable<Player, PlayerVisualState> PlayerStates = new();

    DefaultAreaSettings DefaultArea => _s.DefaultArea ?? new();
    WhereSettings Where => _s.Where ?? new();
    TimeOfDaySettings TimeOfDay => _s.TimeOfDay ?? new();
    WeatherSettings Weather => _s.Weather ?? new();
    AoParticleSettings AoParticles => _s.AoParticles ?? new();
    CoherenceSettings Coherence => _s.Coherence ?? new();
    VibeSettings Vibes => _s.Vibes ?? new();
    PresentationSettings Presentation => _s.Presentation ?? new();

    public void Load(IModContext mod)
    {
        _context = mod;
        _log = mod.Log;
        _s = mod.Settings<Settings>();
        if (!_s.Enabled)
        {
            _log("off");
            return;
        }

        BuildCatalog();
        BuildAreaProfiles();

        mod.Lifetime.Own(new UnloadCleanup(this));
        string id = mod.Manifest.Id;
        GameEvents.BeforeEnterMessages.Add(id, OnBeforeEnterMessages);
        GameEvents.PlayerEntered.Add(id, OnPlayerEntered);
        GameEvents.PlayerLeaving.Add(id, OnPlayerLeaving);
        if (Presentation.Commands)
        {
            GameEvents.Command(id, "weather",
                "/weather [roll [force] | clear | list [filter] | set <key|none> | default <on|off|0-100> | aomode <stack|weather|off>]",
                Command);
        }

        _log($"loaded {_timePresets.Count} time/lighting preset(s), {_weatherPresets.Count} .env weather preset(s), {_aoPresets.Count} .ao particle preset(s); "
            + $"defaultKeep={(DefaultArea.Enabled ? DefaultArea.ChancePct + "%" : "off")}, aoMode={(AoParticles.Enabled ? AoParticles.Mode : "off")}");
    }

    // ---- Catalog & Area Classification ----

    void BuildCatalog()
    {
        _timePresets.Clear();
        _weatherPresets.Clear();
        _aoPresets.Clear();

        var envRows = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ClientTables.TableOrEmpty("Environments"))
        {
            if (row.Index is > 0 and <= ushort.MaxValue && row.TextOrNull("Id") is { Length: > 0 } eid)
                envRows.TryAdd(eid, (ushort)row.Index);
        }

        void AddTime(string key, string name, string envId, TimeBucket bucket, VibeTag tags)
        {
            if (envRows.TryGetValue(envId, out ushort row))
                _timePresets.Add(new(key, name, envId, row, bucket, IsOverlay: false, tags));
            else
                _log($"missing Environment '{envId}' for time preset '{key}'");
        }

        void AddWeather(string key, string name, string envId, bool isOverlay, VibeTag tags)
        {
            if (envRows.TryGetValue(envId, out ushort row))
                _weatherPresets.Add(new(key, name, envId, row, null, isOverlay, tags));
            else
                _log($"missing Environment '{envId}' for weather preset '{key}'");
        }

        // Day presets
        AddTime("clear_day", "Bright Coastal Day", "EndGameBeachStrand", TimeBucket.Day, VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("crisp_day", "Crisp Northern Day", "EndGameColdRiverDay", TimeBucket.Day, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddTime("meadow_day", "Warm Afternoon", "EndGameFields", TimeBucket.Day, VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("sunbaked_day", "Sunbaked Dunes", "EndGameDunes", TimeBucket.Day, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal);
        AddTime("bright_light", "Clear Soft Light", "HideoutLight", TimeBucket.Day, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("amber_light", "Warm Amber Light", "HideoutLight3", TimeBucket.Day, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing);

        // Dawn / Sunset / Evening presets
        AddTime("dawn", "Early Dawn", "1_3", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddTime("sunspire_sunset", "Golden Sunset (Sunspire)", "HideoutSunspire", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing);
        AddTime("solaris_twilight", "Solaris Amber Dusk", "HideoutTwilightTempleSolaris", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing);
        AddTime("lunaris_twilight", "Lunaris Blue Dusk", "HideoutTwilightTempleLunaris", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddTime("sarn_evening", "Sarn Evening", "3_1", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Normal);
        AddTime("volcanic_dusk", "Volcanic Ember Sky", "EndGameKaomVolcano", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);

        // Night / Dark presets
        AddTime("coastal_night", "Starry Night", "1_2", TimeBucket.Night, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("oasis_night", "Warm Desert Night", "EndGameOasisNight", TimeBucket.Night, VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("moonlit_night", "Moonlit Temple Night", "HideoutMoonTemple", TimeBucket.Night, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddTime("darkwood_dusk", "Deep Shadow Woods", "HideoutDarkwood", TimeBucket.Night, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal);
        AddTime("dim_interior", "Dim Candlelight", "HideoutDark", TimeBucket.Night, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal);

        // Special Hues (Eclipse / Celestial / Scourge)
        AddTime("lunaris_eclipse", "Lunaris Eclipse", "HideoutLunarisCelestial", TimeBucket.SpecialHue, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddTime("solaris_eclipse", "Solaris Eclipse", "HideoutSolarisCelestial", TimeBucket.SpecialHue, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddTime("cosmic_atlas", "Cosmic Astral", "HideoutCosmicAtlas", TimeBucket.SpecialHue, VibeTag.Outdoor | VibeTag.Wild | VibeTag.Relaxing);
        AddTime("scourge_flesh", "Scourge Crimson Hue", "HellscapeFlesh", TimeBucket.SpecialHue, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddTime("scourge_demon", "Scourge Hellscape Hue", "HellscapeDemon", TimeBucket.SpecialHue, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddTime("scourge_pale", "Scourge Pale Mist Hue", "HellscapePale", TimeBucket.SpecialHue, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddTime("scourge_twilight", "Scourge Dusk Hue", "HellscapeHideout", TimeBucket.SpecialHue, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild);

        // Global Weather (.env)
        AddWeather("thunderstorm", "Bismuth Thunderstorm", "BismuthOreStormEnv", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddWeather("elemancer_storm", "Elemancer Storm", "KaruiHideoutStormEnv", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddWeather("snowstorm", "Bismuth Snowfall", "BismuthOreSnowEnv", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal | VibeTag.Relaxing);
        AddWeather("elemancer_snow", "Elemancer Snow", "KaruiHideoutSnowEnv", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddWeather("gentle_snow", "Quiet Snow", "HideoutBlankSnow", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddWeather("fire_heat", "Bismuth Fire Haze", "BismuthOreFireEnv", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddWeather("elemancer_fire", "Elemancer Fire", "KaruiHideoutFireEnv", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddWeather("scourge_ash", "Scourge Falling Ashes", "HellscapeAshesFalling", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild);
        AddWeather("scourge_embers", "Scourge Embers", "HellscapeEmbersFalling", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing);
        AddWeather("scourge_blaze", "Scourge Blaze Embers", "HellscapeEmbersFalling2", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddWeather("mist_wood", "Mistwood Fog", "HideoutMistWood", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddWeather("reflecting_mist", "Reflecting Mist", "EndGameEncounter_ReflectingMist", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddWeather("delirium_fog", "Dense Fog", "LeagueAfflictionEncounter", isOverlay: false, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal | VibeTag.Wild);
        AddWeather("overcast_clouds", "Soft Overcast", "HideoutBlankClouds", isOverlay: true, VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddWeather("sand_haze", "Desert Sand Haze", "ExpeditionUndergroundSand", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal);
        AddWeather("rain_overcast", "Overcast Rain", "EndGameGraveyard", isOverlay: false, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal);
        AddWeather("coastal_rain", "Coastal Rain", "EndGameIndustrialDocks2", isOverlay: false, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal);
        AddWeather("demon_rain", "Blood Rain Storm", "3_18_3_demon_rain", isOverlay: false, VibeTag.Outdoor | VibeTag.Wild);
        AddWeather("blood_ritual", "Blood Crimson Mist", "LeagueRitualPhysicalBlood", isOverlay: false, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild);
        AddWeather("lightning_ritual", "Lightning Tempest", "LeagueRitualLightning", isOverlay: false, VibeTag.Outdoor | VibeTag.Wild);

        // Attached Ambient Particles (.ao)
        _aoPresets.Add(new("snowfall", "Snowfall", "Metadata/Effects/Environment/act1/vfx/snowfall.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("rain", "Rain", "Metadata/Terrain/Doodads/RuinedCity/Scepter_of_god/rainbalcony_withspash.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal));
        _aoPresets.Add(new("blood_rain", "Blood Rain", "Metadata/Terrain/Doodads/RuinedCity/Scepter_of_god/rainbalcony_withspash_blood.ao", VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("ice_gale", "Ice Gale", "Metadata/Effects/weather_attachments/hideout_MTX/ice_MTX.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild));
        _aoPresets.Add(new("fire_gale", "Fire Gale", "Metadata/Effects/weather_attachments/hideout_MTX/fire_MTX.ao", VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild));
        _aoPresets.Add(new("wasteland_sandstorm", "Wasteland Sandstorm", "Metadata/Effects/weather_attachments/hideout_MTX/sand_MTX.ao", VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal | VibeTag.Wild));
        _aoPresets.Add(new("automaton_lightning", "Automaton Lightning", "Metadata/Effects/weather_attachments/hideout_MTX/red_lightning_MTX.ao", VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("wild_wind", "Wild Wind", "Metadata/Effects/Environment/hideout/frontier_wild/wild_feather_rain.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Wild));
        _aoPresets.Add(new("falling_leaves", "Falling Leaves", "Metadata/Effects/Environment/act2/vfx/leaves/leavesfalling_01.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("blown_leaves", "Blown Leaves", "Metadata/Effects/Environment/act3/town/townwind.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("blown_grass", "Blown Grass", "Metadata/Terrain/Doodads/Beach/ledge_wind.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("ghostly_fog", "Ghostly Fog", "Metadata/Terrain/Doodads/Beach/graveyard_fog.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal));
        _aoPresets.Add(new("water_fog", "Water Fog", "Metadata/Terrain/Doodads/Act4/Town/waterfog_town.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing));
        _aoPresets.Add(new("blood_fog", "Blood Fog", "Metadata/Terrain/Doodads/Act4/Belly/bloodfog_red.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("fetid_smog", "Fetid Smog", "Metadata/Terrain/Doodads/Beach/mudflat_ground_fog.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal));
        _aoPresets.Add(new("glowing_embers", "Glowing Embers", "Metadata/Effects/Environment/act3/Crematorium/cremembers_hideout.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing));
        _aoPresets.Add(new("lava_glow", "Lava Glow", "Metadata/Terrain/Doodads/Mtx/lavahot_particles.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal));
        _aoPresets.Add(new("glow_worms", "Glow Worms", "Metadata/Terrain/Doodads/Cave/glowworms_01.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Relaxing));
        _aoPresets.Add(new("wisp_swarm", "Wisp Swarm", "Metadata/Effects/Environment/wisp_swarm.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Relaxing));
        _aoPresets.Add(new("golden_sparkles", "Golden Sparkles", "Metadata/Effects/Environment/act1/merv_arena/gold_glow.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("madcap_spores", "Madcap Spores", "Metadata/Effects/Environment/hideout/darkwood_horseman/horseman_spores.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("huntsman_spores", "Huntsman Spores", "Metadata/Effects/Environment/hideout/darkwood_huntsman/huntsman_spores.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("affliction_dust", "Affliction Dust", "Metadata/Effects/weather_attachments/League_Azmeri/dust_weather_warden.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("demon_clouds", "Demon Clouds", "Metadata/Effects/Environment/hideout/angeldemon_demonic/demon_clouds.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild));
        _aoPresets.Add(new("polaris_dark", "Dark Polaris", "Metadata/Effects/Environment/hideout/polaris_black/polaris_weather.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild));
        _aoPresets.Add(new("polaris_light", "White Polaris", "Metadata/Effects/Environment/hideout/polaris_white/polaris_weather.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Relaxing));
        _aoPresets.Add(new("corrupted_specks", "Corrupted Specks", "Metadata/Terrain/Doodads/vaal_sidearea_effects/airgrain.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("wrangler_gold_rain", "Gold Rain", "Metadata/Effects/Environment/hideout/frontier_wrangler/Coins_S.ao", VibeTag.Outdoor | VibeTag.Wild));
    }

    void BuildAreaProfiles()
    {
        _areasById.Clear();
        _areasByHash.Clear();

        var tagNames = new Dictionary<int, string>();
        foreach (var t in ClientTables.TableOrEmpty("Tags"))
            if (t.TextOrNull("Id") is { Length: > 0 } tid)
                tagNames[t.Index] = tid;

        foreach (var row in ClientTables.TableOrEmpty("WorldAreas"))
        {
            string? id = row.TextOrNull("Id");
            if (id is not { Length: > 0 }) continue;
            string name = row.TextOrNull("Name") ?? id;
            ushort hash = unchecked((ushort)row.Int("HASH16"));
            bool isTown = row.BoolOrNull("IsTown") == true;
            bool isHideout = row.BoolOrNull("IsHideout") == true;
            bool isMap = row.BoolOrNull("IsMapArea") == true;

            bool isIndoor = false;
            BiomeClimate climate = BiomeClimate.Neutral;
            foreach (int tagKey in row.Ints("Tags"))
            {
                if (!tagNames.TryGetValue(tagKey, out string? tag)) continue;
                if (tag is "indoors_area" or "cave_area" or "crypt_area" or "sewer_area" or "temple_of_decay_area" or "incursion_temple_area")
                    isIndoor = true;
                if (tag is "desert_area" or "desert_map_area" or "fire_area" or "fire_prison_area" or "kaom_area" or "einharsandleaper")
                    climate = BiomeClimate.Hot;
                else if (tag is "snow_area" or "snow_mountain_area")
                    climate = BiomeClimate.Cold;
            }

            if (climate == BiomeClimate.Neutral)
                climate = ClassifyClimateByName(id, name);

            var profile = new AreaProfile(id, name, isTown, isHideout, isMap, isIndoor, climate);
            _areasById.TryAdd(id, profile);
            _areasByHash.TryAdd(hash, profile);
        }
    }

    static BiomeClimate ClassifyClimateByName(string id, string name)
    {
        string blob = $"{id} {name}".ToLowerInvariant();
        if (ContainsAny(blob, "desert", "dunes", "oasis", "volcano", "caldera", "lava", "crematorium", "vastiri", "foothills", "ashen", "scorching"))
            return BiomeClimate.Hot;
        if (ContainsAny(blob, "glacier", "iceberg", "frozen", "tundra", "cold river", "arctic", "snow", "frost", "winter"))
            return BiomeClimate.Cold;
        return BiomeClimate.Neutral;
    }

    static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (string n in needles)
            if (haystack.Contains(n, StringComparison.Ordinal)) return true;
        return false;
    }

    AreaProfile ProfileFor(AreaLayout layout)
    {
        if (_areasById.TryGetValue(layout.Id, out var byId)) return byId;
        if (_areasByHash.TryGetValue(layout.Hash, out var byHash)) return byHash;
        bool town = layout.Id.Contains("town", StringComparison.OrdinalIgnoreCase);
        bool hideout = layout.Id.Contains("Hideout", StringComparison.OrdinalIgnoreCase);
        bool map = layout.Id.StartsWith("Map", StringComparison.OrdinalIgnoreCase) || layout.Id.StartsWith("EndGame", StringComparison.OrdinalIgnoreCase);
        return new(layout.Id, layout.Id, town, hideout, map, IsIndoor: false, ClassifyClimateByName(layout.Id, layout.Id));
    }

    bool AreaEligible(AreaProfile area) =>
        area.IsHideout ? Where.Hideouts
        : area.IsTown ? Where.Towns
        : area.IsMapArea ? Where.Maps
        : Where.Campaign;

    // ---- Coherent Tag Filtering & Rolling ----

    /// <summary>Public entry point for deterministic/randomized roll testing and instance rolling.</summary>
    public InstanceRoll RollForArea(AreaProfile area, Random rng, bool forceChange = false)
    {
        if (!_s.Enabled || !AreaEligible(area) ||
            (!forceChange && DefaultArea.Enabled && rng.Next(100) < DefaultArea.ChancePct))
            return new();

        EnvPreset? time = null, weather = null;
        AoPreset? ao = null;
        VibeTag chosenTags = VibeTag.None;

        if (TimeOfDay.Enabled && (TimeOfDay.ChancePct >= 100 || rng.Next(100) < TimeOfDay.ChancePct))
        {
            time = PickWeighted(_timePresets, area, chosenTags, rng,
                p => TimeBucketWeight(p.Bucket));
            if (time is not null) chosenTags |= time.Tags;
        }

        bool countAoAsWeather = AoParticles.Enabled
            && string.Equals(AoParticles.Mode, "countAsWeather", StringComparison.OrdinalIgnoreCase);

        if (countAoAsWeather)
        {
            if (Weather.Enabled && (Weather.ChancePct >= 100 || rng.Next(100) < Weather.ChancePct))
            {
                var envPool = new List<(EnvPreset Preset, int Weight)>();
                foreach (var p in _weatherPresets)
                {
                    if (Weather.OverlaysOnly && !p.IsOverlay) continue;
                    int w = PresetWeight(p.Tags, area, chosenTags);
                    if (w > 0) envPool.Add((p, w));
                }
                var aoPool = new List<(AoPreset Preset, int Weight)>();
                foreach (var p in _aoPresets)
                {
                    int w = PresetWeight(p.Tags, area, chosenTags);
                    if (w > 0) aoPool.Add((p, w));
                }
                if (envPool.Count > 0 && (aoPool.Count == 0 || rng.Next(2) == 0))
                    weather = PickFromWeightedList(envPool, rng);
                else if (aoPool.Count > 0)
                    ao = PickFromWeightedList(aoPool, rng);
            }
        }
        else
        {
            if (Weather.Enabled && (Weather.ChancePct >= 100 || rng.Next(100) < Weather.ChancePct))
            {
                weather = PickWeighted(_weatherPresets, area, chosenTags, rng,
                    p => Weather.OverlaysOnly && !p.IsOverlay ? 0 : 100);
                if (weather is not null) chosenTags |= weather.Tags;
            }
            if (AoParticles.Enabled && (AoParticles.ChancePct >= 100 || rng.Next(100) < AoParticles.ChancePct))
            {
                ao = PickWeighted(_aoPresets, area, chosenTags, rng, _ => 100);
            }
        }

        return new(time, weather, ao);
    }

    int TimeBucketWeight(TimeBucket? bucket) => bucket switch
    {
        TimeBucket.Day => Math.Max(0, TimeOfDay.DayWeight),
        TimeBucket.DawnDusk => Math.Max(0, TimeOfDay.DawnDuskWeight),
        TimeBucket.Night => Math.Max(0, TimeOfDay.NightWeight),
        TimeBucket.SpecialHue => Math.Max(0, TimeOfDay.SpecialHueWeight),
        _ => 100,
    };

    public int PresetWeight(VibeTag tags, AreaProfile area, VibeTag activeTags)
    {
        if (Coherence.EnforceIndoorOutdoor)
        {
            VibeTag need = area.IsIndoor ? VibeTag.Indoor : VibeTag.Outdoor;
            if ((tags & need) == 0) return 0;
        }
        if (Coherence.EnforceBiomeClimate)
        {
            if (area.Climate == BiomeClimate.Hot && (tags & VibeTag.Cold) != 0) return 0;
            if (area.Climate == BiomeClimate.Cold && (tags & VibeTag.Hot) != 0) return 0;
        }
        if (Coherence.EnforceLayerCompatibility)
        {
            if ((activeTags & VibeTag.Hot) != 0 && (tags & VibeTag.Cold) != 0) return 0;
            if ((activeTags & VibeTag.Cold) != 0 && (tags & VibeTag.Hot) != 0) return 0;
        }
        if (Vibes.RelaxingOnly && (tags & VibeTag.Relaxing) == 0) return 0;

        var v = Vibes;
        int maxWeight = 0;
        bool Include(VibeTag flag, bool allowed, int weight)
        {
            if ((tags & flag) == 0) return true;
            maxWeight = Math.Max(maxWeight, weight);
            return allowed;
        }
        if (!Include(VibeTag.Normal, v.AllowNormal, v.NormalWeight)
            || !Include(VibeTag.Relaxing, v.AllowRelaxing, v.RelaxingWeight)
            || !Include(VibeTag.Cold, v.AllowCold, v.ColdWeight)
            || !Include(VibeTag.Hot, v.AllowHot, v.HotWeight)
            || !Include(VibeTag.Wild, v.AllowWild, v.WildWeight)) return 0;
        return maxWeight;
    }

    T? PickWeighted<T>(List<T> items, AreaProfile area, VibeTag activeTags, Random rng, Func<T, int> extraWeight) where T : class
    {
        var candidates = new List<(T Item, int Weight)>();
        foreach (var item in items)
        {
            VibeTag tags = item switch
            {
                EnvPreset env => env.Tags,
                AoPreset ao => ao.Tags,
                _ => VibeTag.None,
            };
            int w = PresetWeight(tags, area, activeTags);
            if (w <= 0) continue;
            int ex = extraWeight(item);
            if (ex <= 0) continue;
            int combined = Math.Max(1, (int)Math.Round(w * (ex / 100.0)));
            candidates.Add((item, combined));
        }
        return PickFromWeightedList(candidates, rng);
    }

    static T? PickFromWeightedList<T>(List<(T Item, int Weight)> candidates, Random rng) where T : class
    {
        if (candidates.Count == 0) return null;
        int total = 0;
        foreach (var (_, w) in candidates) total += w;
        if (total <= 0) return null;
        int roll = rng.Next(total);
        int cursor = 0;
        foreach (var (item, w) in candidates)
        {
            cursor += w;
            if (roll < cursor) return item;
        }
        return candidates[^1].Item;
    }

    // ---- Runtime Application & Cleanup ----

    IEnumerable<(string Log, byte[] Message)> OnBeforeEnterMessages(Player player)
    {
        lock (_gate)
        {
            if (!Active || player.Closed || player.LeavingArea || player.Instance is not { } instance) return [];
            // Track the layer even when the player disconnects before PlayerEntered.
            PlayerStates.GetOrCreateValue(player);
            var roll = InstanceRolls.GetValue(instance, _ => RollForArea(ProfileFor(player.Layout), Random.Shared));
            var entries = BuildEnvEntries(roll, immediate: true);
            if (entries.Length == 0) return [];
            AreaEnvironments.EnsureState(player, LayerKey, entries);
            return [($"0x00df dynamicweather ({DescribeRoll(roll)})", AreaEnvironments.BuildPacket(player))];
        }
    }

    async Task OnPlayerEntered(Player player)
    {
        InstanceRoll roll;
        lock (_gate)
        {
            if (!Active || player.Closed || player.LeavingArea || player.Instance is not { } instance) return;
            if (!InstanceRolls.TryGetValue(instance, out var current)) return;
            roll = current;
        }
        await ApplyParticles(player, roll);
        if (Active && Presentation.AnnounceInChat && !roll.KeptDefault)
            await Program.PlayerOf(player).Tell($"Weather: {DescribeRoll(roll)}");
    }

    Task OnPlayerLeaving(Player player, string why)
    {
        lock (_gate)
        {
            if (!PlayerStates.Remove(player)) return Task.CompletedTask;
            // The instance may outlive every connection. Keep its roll for re-entry but release the shared layer.
            if (player.Instance is { } instance && !PlayerStates.Any(pair => ReferenceEquals(pair.Key.Instance, instance)))
                AreaEnvironments.EnsureState(player, LayerKey);
        }
        return Task.CompletedTask;
    }

    async Task ChangeRoll(Player player, Func<InstanceRoll, InstanceRoll> change, string action)
    {
        InstanceRoll roll;
        Task broadcast;
        Player[] viewers;
        lock (_gate)
        {
            if (!Active || player.Closed || player.LeavingArea || player.Instance is not { } instance) return;
            roll = change(InstanceRolls.TryGetValue(instance, out var previous) ? previous : new());
            InstanceRolls.AddOrUpdate(instance, roll);
            viewers = [player, .. instance.PlayersExcept(player.Id).Where(p => p.HasClient && ReferenceEquals(p.Instance, instance))];
            foreach (var viewer in viewers) PlayerStates.GetOrCreateValue(viewer);
            var entries = BuildEnvEntries(roll, immediate: false);
            broadcast = entries.Length > 0
                ? AreaEnvironments.SetMany(player, LayerKey, entries, $"0x00df dynamicweather ({DescribeRoll(roll)})")
                : AreaEnvironments.Clear(player, LayerKey, -Math.Max(0.5f, Presentation.TransitionSeconds), "0x00df dynamicweather clear");
        }
        await Task.WhenAll(viewers.Select(p => ApplyParticles(p, roll)).Append(broadcast));
        if (Active) await Program.PlayerOf(player).Tell($"Dynamic Weather {action}: {DescribeRoll(roll)}");
    }

    // Environment packets are shared, but each emitter follows one viewer. Recheck the snapshot after each
    // asynchronous removal so an overlapping clear, reroll or unload cannot resurrect an older effect.
    async Task ApplyParticles(Player player, InstanceRoll roll)
    {
        bool Current() => Active && !player.Closed && !player.LeavingArea &&
            InstanceRolls.TryGetValue(player.Instance, out var latest) && ReferenceEquals(roll, latest);
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            uint oldId;
            lock (_gate)
            {
                if (!Current() || !PlayerStates.TryGetValue(player, out var state) || ReferenceEquals(state.Applied, roll)) return;
                state.Applied = roll;
                oldId = state.AoObjectId;
                state.AoObjectId = 0;
            }
            if (oldId != 0) await Game.SendWorldRemoval(player, oldId, $"0x02bd dynamicweather 0x{oldId:x}");
            if (roll.Ao is not { } ao) return;

            Task<bool> create;
            lock (_gate)
            {
                if (!Current() || !PlayerStates.TryGetValue(player, out var state)) return;
                uint objId = player.TakeObjectId();
                var at = player.Walk.Position(Game.AreaTime(player));
                var effect = new EffectObject(at.X, at.Y, ao.AoPath)
                {
                    Awake = true, Parent = player.Id, Flags0 = EffectObject.FixedRotation,
                    Scale = Math.Clamp(AoParticles.ScalePct, 50, 250) / 100f,
                };
                state.AoObjectId = objId;
                create = Game.SendWorldCreate(player, objId,
                    () => InstanceEntities.CreateObject(objId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()),
                    $"0x02bb dynamicweather {ao.Key} 0x{objId:x}", still: Current, wake: true, awaitBirth: false);
            }
            await create;
        }
        finally { Program.ViewOf.Value = previous; }
    }

    (ushort Row, float Seconds)[] BuildEnvEntries(InstanceRoll roll, bool immediate)
    {
        float secs = immediate ? 0.01f : Math.Clamp(Presentation.TransitionSeconds, 0, 15);
        var list = new List<(ushort Row, float Seconds)>(2);
        if (roll.Time is { } t) list.Add((t.Row, secs));
        if (roll.Weather is { } w) list.Add((w.Row, secs));
        return [.. list];
    }

    static string DescribeRoll(InstanceRoll roll)
    {
        if (roll.KeptDefault) return "Area Default";
        var parts = new List<string>(3);
        if (roll.Time is not null) parts.Add($"Time: {roll.Time.Name}");
        if (roll.Weather is not null) parts.Add($"Weather: {roll.Weather.Name}");
        if (roll.Ao is not null) parts.Add($"Particles: {roll.Ao.Name}");
        return string.Join(" | ", parts);
    }

    void CleanupAllPlayers()
    {
        lock (_gate)
        {
            var cleared = new HashSet<InstanceState>();
            foreach (var (player, state) in PlayerStates)
            {
                if (player.Instance is not { } instance) continue;
                if (cleared.Add(instance)) _ = ClearLayer(player);
                uint id = state.AoObjectId;
                if (id == 0 || player.Closed || player.LeavingArea) continue;
                var area = player.Area;
                if (area.Owned || !area.Driven) _ = RemoveEmitter(player, id);
                else area.Defer(_area => _ = RemoveEmitter(player, id));
            }
            PlayerStates.Clear();
            InstanceRolls.Clear();
        }
    }

    async Task ClearLayer(Player player)
    {
        try { await AreaEnvironments.Clear(player, LayerKey, -1.0f, "0x00df dynamicweather unload"); }
        catch (Exception e) { _log($"Weather layer cleanup failed: {e.Message}"); }
    }

    async Task RemoveEmitter(Player player, uint id)
    {
        if (player.Closed || player.LeavingArea) return;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try { await Game.SendWorldRemoval(player, id, $"0x02bd dynamicweather unload 0x{id:x}"); }
        catch (Exception e) { _log($"Weather particle cleanup failed: {e.Message}"); }
        finally { Program.ViewOf.Value = previous; }
    }

    // ---- /weather Command ----

    async Task Command(Player player, string[] args)
    {
        var chat = Program.PlayerOf(player);
        const string Usage = "/weather [roll [force] | clear | list [time|weather|ao|indoor|outdoor|cold|hot|normal|wild|relaxing] | set <key|none> | default <on|off|0-100> | aomode <stack|weather|off>]";

        if (args.Length == 0)
        {
            var profile = ProfileFor(player.Layout);
            var current = player.Instance is { } area && InstanceRolls.TryGetValue(area, out var found) ? found : null;
            string tags = $"{(profile.IsIndoor ? "indoor" : "outdoor")}, {profile.Climate.ToString().ToLowerInvariant()}";
            string defStr = DefaultArea.Enabled ? $"{DefaultArea.ChancePct}%" : "off";
            string aoStr = !AoParticles.Enabled ? "off" : AoParticles.Mode == "countAsWeather"
                ? $"countAsWeather ({(Weather.Enabled ? Weather.ChancePct : 0)}%)" : $"stack ({AoParticles.ChancePct}%)";
            await chat.Tell($"Dynamic Weather [{profile.Name} ({tags})]: {(current is null ? "none" : DescribeRoll(current))}. Default keep={defStr}, .ao={aoStr}. {Usage}");
            return;
        }

        string sub = args[0].ToLowerInvariant();
        if (sub == "list" && args.Length <= 2)
        {
            string filter = args.Length > 1 ? args[1].ToLowerInvariant() : "";
            var names = new List<string>();
            bool includeTime = filter is "" or "time" or "indoor" or "outdoor" or "cold" or "hot" or "normal" or "wild" or "relaxing";
            bool includeWeather = filter is "" or "weather" or "env" or "indoor" or "outdoor" or "cold" or "hot" or "normal" or "wild" or "relaxing";
            bool includeAo = filter is "" or "ao" or "particles" or "indoor" or "outdoor" or "cold" or "hot" or "normal" or "wild" or "relaxing";

            bool MatchesTag(VibeTag t) => filter switch
            {
                "indoor" => (t & VibeTag.Indoor) != 0,
                "outdoor" => (t & VibeTag.Outdoor) != 0,
                "cold" => (t & VibeTag.Cold) != 0,
                "hot" => (t & VibeTag.Hot) != 0,
                "normal" => (t & VibeTag.Normal) != 0,
                "wild" => (t & VibeTag.Wild) != 0,
                "relaxing" => (t & VibeTag.Relaxing) != 0,
                "time" or "weather" or "env" or "ao" or "particles" or "" => true,
                _ => false,
            };

            if (includeTime && filter is not ("weather" or "env" or "ao" or "particles"))
                foreach (var p in _timePresets)
                    if (MatchesTag(p.Tags) || p.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        names.Add($"[time] {p.Key}");
            if (includeWeather && filter is not ("time" or "ao" or "particles"))
                foreach (var p in _weatherPresets)
                    if (MatchesTag(p.Tags) || p.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        names.Add($"[env] {p.Key}");
            if (includeAo && filter is not ("time" or "weather" or "env"))
                foreach (var p in _aoPresets)
                    if (MatchesTag(p.Tags) || p.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        names.Add($"[ao] {p.Key}");

            if (names.Count == 0) await chat.Tell("No matching presets.");
            foreach (var chunk in names.Chunk(8)) await chat.Tell(string.Join(", ", chunk));
            return;
        }

        if (player.Instance is null || player.Closed || player.LeavingArea || !Active) return;
        if (sub == "clear" && args.Length == 1)
        {
            await ChangeRoll(player, _ => new(), "cleared");
            return;
        }

        if (sub == "roll" && (args.Length == 1 || args.Length == 2 && args[1].Equals("force", StringComparison.OrdinalIgnoreCase)))
        {
            await ChangeRoll(player, _ => RollForArea(ProfileFor(player.Layout), Random.Shared, args.Length == 2), "rolled");
            return;
        }

        if (sub == "set" && args.Length >= 2)
        {
            string target = string.Join(' ', args.Skip(1)).Trim();
            if (target.Equals("none", StringComparison.OrdinalIgnoreCase) || target.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                await Command(player, ["clear"]);
                return;
            }

            EnvPreset? matchedTime = _timePresets.FirstOrDefault(p => p.Key.Equals(target, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
            EnvPreset? matchedWeather = _weatherPresets.FirstOrDefault(p => p.Key.Equals(target, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
            AoPreset? matchedAo = _aoPresets.FirstOrDefault(p => p.Key.Equals(target, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));

            if (matchedTime is null && matchedWeather is null && matchedAo is null)
            {
                await chat.Tell($"Unknown preset '{target}'. Use /weather list.");
                return;
            }

            bool exclusive = string.Equals(AoParticles.Mode, "countAsWeather", StringComparison.OrdinalIgnoreCase);
            await ChangeRoll(player, old => matchedTime is not null ? old with { Time = matchedTime }
                : matchedWeather is not null ? old with { Weather = matchedWeather, Ao = exclusive ? null : old.Ao }
                : old with { Ao = matchedAo, Weather = exclusive ? null : old.Weather }, "set");
            return;
        }

        if (args.Length == 2 && (sub is "default" or "aomode") && _context is not null)
        {
            if (!Presentation.AllowSettingsCommands)
            {
                await chat.Tell("Server-wide changes are disabled. Configure presentation.allowSettingsCommands in Waypoint.");
                return;
            }
            string val = args[1].ToLowerInvariant();
            string reply = Usage;
            lock (_gate)
            {
                if (!Active) return;
                // A second command can arrive before the settings watcher reloads this generation.
                var settings = _context.Settings<Settings>();
                if (sub == "default")
                {
                    var old = settings.DefaultArea ?? new();
                    DefaultAreaSettings? updated = val switch
                    {
                        "on" => old with { Enabled = true },
                        "off" => old with { Enabled = false },
                        _ when int.TryParse(val, out int pct) && pct is >= 0 and <= 100 => new(true, pct),
                        _ => null,
                    };
                    if (updated is not null)
                    {
                        _context.SaveSettings(settings with { DefaultArea = updated });
                        reply = $"Dynamic Weather default keep: {(updated.Enabled ? $"{updated.ChancePct}%" : "off")}";
                    }
                }
                else
                {
                    var old = settings.AoParticles ?? new();
                    AoParticleSettings? updated = val switch
                    {
                        "off" => old with { Enabled = false },
                        "stack" => old with { Enabled = true, Mode = "stack" },
                        "weather" or "countasweather" => old with { Enabled = true, Mode = "countAsWeather" },
                        _ => null,
                    };
                    if (updated is not null)
                    {
                        _context.SaveSettings(settings with { AoParticles = updated });
                        reply = $"Dynamic Weather .ao mode: {(updated.Enabled ? updated.Mode : "off")}";
                    }
                }
            }
            await chat.Tell(reply);
            return;
        }

        await chat.Tell(Usage);
    }
}
