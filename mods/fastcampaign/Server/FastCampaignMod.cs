using System.Collections.Concurrent;
using System.Net;
using GameServer.Modding;

namespace LocalExile.Mods.FastCampaign;

/// <summary>
/// A faster campaign: more experience from kills, extra movement speed, and /fast, which lists the gm-commands shortcuts
/// that skip ahead (waypoints, area travel, level). Off by default: /mod_enable fastcampaign.
/// Its settings (settings.json), the language of its chat lines included, are the user's; /fast_xp, /fast_speed and
/// /fast_lang save them, which reloads the mod, and the new load reads them back.
/// </summary>
public sealed class FastCampaignMod : IMod, IDisposable
{
    // Before its settings were settings.json: read once into the user's values, then removed.
    const string OldSettingsFile = "settings.txt";
    const uint SpeedStat = Stat.MovementVelocityPlusPct;
    const int MaxExperience = 100, MaxSpeed = 300;

    sealed record Choices(int Experience, int Speed, string Language);

    int _experience;
    int _speed;
    int _language;
    IModContext _mod = null!;
    readonly object _speedSource = new();
    readonly ConcurrentDictionary<EntityId, (GameArea Area, int Speed)> _applied = new();
    readonly object _settingsGate = new();
    bool _disposed;
    readonly object _speedGate = new();

    public void Load(IModContext mod)
    {
        _mod = mod;
        var choices = mod.Settings<Choices>();
        (_experience, _speed, _language) = (choices.Experience, choices.Speed, Text.Find(choices.Language));
        string legacy = Path.Combine(mod.Folder, OldSettingsFile);
        if (ReadOld(legacy))
        {
            Save();
            File.Delete(legacy);
        }

        string id = mod.Manifest.Id;
        GameEvents.Experience.Add(id, gain =>
        {
            ulong times = (ulong)Volatile.Read(ref _experience);
            if (times > 1) gain.Experience = (uint)Math.Min(uint.MaxValue, gain.Experience * times);
        });
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, _) => ApplyCurrentSpeed(player)));
        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            lock (_speedGate) RemoveSpeed(new EntityId(player.Id));
            return Task.CompletedTask;
        });

        GameEvents.Command(id, "fast", "/fast (faster campaign: its settings, and the commands that skip ahead)", (conn, args) => conn.Commands!.Reply(Help()));
        GameEvents.Command(id, "fast_xp", $"/fast_xp <1-{MaxExperience}> (kill experience multiplier)",
            (conn, args) => SetNumber(conn, args, "fast_xp", ref _experience, 1, MaxExperience, Text.ExperienceSet));
        GameEvents.Command(id, "fast_speed", $"/fast_speed <0-{MaxSpeed}> (extra movement speed, %)",
            (conn, args) => SetNumber(conn, args, "fast_speed", ref _speed, 0, MaxSpeed, Text.SpeedSet));
        GameEvents.Command(id, "fast_lang", $"/fast_lang <{string.Join(" | ", Text.Languages)}> (the language of /fast)", SetLanguage);
        mod.Log($"experience x{_experience}, movement speed +{_speed}%, language {Text.Languages[_language]}");
    }

    Task ApplyCurrentSpeed(Player player)
    {
        var entity = new EntityId(player.Id);
        int speed = Volatile.Read(ref _speed);
        if (player.Closed || player.LeavingArea || player.Frames.Area is not { } area) return Task.CompletedTask;
        if (_applied.TryGetValue(entity, out var prior) ? prior == (area, speed) : speed == 0)
            return Task.CompletedTask;

        lock (_speedGate)
        {
            if (_disposed || !_mod.Lifetime.IsActive || player.LeavingArea || player.Closed) return Task.CompletedTask;
            speed = Volatile.Read(ref _speed);
            if (_applied.TryGetValue(entity, out prior))
            {
                if (prior == (area, speed)) return Task.CompletedTask;
                if (prior.Area != area || speed == 0) RemoveSpeed(entity);
            }
            if (speed != 0)
            {
                _applied[entity] = (area, speed);
                // Queue only Gateway-owned work, even if the area pauses before the next frame.
                area.SetStatBuff(entity, _speedSource, new Dictionary<uint, int> { [SpeedStat] = speed });
            }
        }
        return Task.CompletedTask;
    }

    void RemoveSpeed(EntityId entity)
    {
        if (_applied.TryRemove(entity, out var prior)) prior.Area.RemoveStatBuff(entity, _speedSource);
    }

    public void Dispose()
    {
        lock (_speedGate)
        {
            _disposed = true;
            foreach (var entity in _applied.Keys) RemoveSpeed(entity);
        }
    }

    string Help() => string.Format(Text.Help[Volatile.Read(ref _language)], Volatile.Read(ref _experience), Volatile.Read(ref _speed));

    Task SetNumber(Player conn, string[] args, string name, ref int setting, int min, int max, string[] done)
    {
        int language = Volatile.Read(ref _language);
        if (args.Length != 1 || !int.TryParse(args[0], out int value) || value < min || value > max)
            return conn.Commands!.Reply(string.Format(Text.Usage[language], name, min, max, Volatile.Read(ref setting)));
        if (!Local(conn)) return conn.Commands!.Reply(Text.LocalOnly[language]);
        Update(ref setting, value);
        return conn.Commands!.Reply(string.Format(done[language], value));
    }

    Task SetLanguage(Player conn, string[] args)
    {
        int language = args.Length == 1 ? Text.Find(args[0]) : -1;
        if (language < 0) return conn.Commands!.Reply($"/fast_lang <{string.Join(" | ", Text.Languages)}>");
        if (!Local(conn)) return conn.Commands!.Reply(Text.LocalOnly[Volatile.Read(ref _language)]);
        Update(ref _language, language);
        return conn.Commands!.Reply(Text.LanguageSet[language]);
    }

    static bool Local(Player player) =>
        IPEndPoint.TryParse(player.Connection.Remote, out var endpoint) && IPAddress.IsLoopback(endpoint.Address);

    void Update(ref int setting, int value)
    {
        lock (_settingsGate)
        {
            if (!_mod.Lifetime.IsActive) return;
            int old = setting;
            Volatile.Write(ref setting, value);
            try { Save(); }
            catch
            {
                Volatile.Write(ref setting, old);
                throw;
            }
        }
    }

    // The user's values; writing them reloads the mod.
    void Save() => _mod.SaveSettings(new Choices(Volatile.Read(ref _experience), Volatile.Read(ref _speed), Text.Languages[Volatile.Read(ref _language)]));

    // settings.txt of an older version (xp=, speed=, language= lines): delete only after Save succeeds.
    bool ReadOld(string path)
    {
        if (!File.Exists(path)) return false;
        foreach (string line in File.ReadAllLines(path))
        {
            string[] parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2) continue;
            if (parts[0] == "language" && Text.Find(parts[1]) is >= 0 and var language) _language = language;
            else if (!int.TryParse(parts[1], out int value)) continue;
            else if (parts[0] == "xp") _experience = Math.Clamp(value, 1, MaxExperience);
            else if (parts[0] == "speed") _speed = Math.Clamp(value, 0, MaxSpeed);
        }
        return true;
    }

    /// <summary>The mod's chat lines, by language: English, Simplified Chinese, Traditional Chinese.</summary>
    static class Text
    {
        public static readonly string[] Languages = ["en", "zh-Hans", "zh-Hant"];

        public static int Find(string name) => Array.FindIndex(Languages, l => l.Equals(name, StringComparison.OrdinalIgnoreCase));

        public static readonly string[] Help =
        [
            string.Join('\n',
                "Faster campaign: kill experience x{0}, movement speed +{1}%",
                "Change: /fast_xp <multiplier>  /fast_speed <percent>  /fast_lang <en | zh-Hans | zh-Hant> (saved)",
                "Shortcuts with gm-commands enabled:",
                "/waypoints all  activate every waypoint",
                "/goto <area id>  go to an area; the towns:",
                "  1_1_town ... 1_5_town (acts 1-5)  2_6_town ... 2_10_town (acts 6-10)",
                "/set_level <1-100>  set the level",
                "/add_passive_points <n>  the passive points of skipped quests",
                "/god  +1000% attack and cast speed and great regeneration; again to turn it off",
                "/com  every command"),
            string.Join('\n',
                "快速过剧情：击杀经验 ×{0}，移动速度 +{1}%",
                "修改：/fast_xp <倍率>　/fast_speed <百分比>　/fast_lang <en | zh-Hans | zh-Hant>（会保存）",
                "启用 gm-commands 后的速通命令：",
                "/waypoints all　解锁全部传送点",
                "/goto <区域id>　直接去某个区域，各章城镇：",
                "　1_1_town … 1_5_town（第 1-5 章）　2_6_town … 2_10_town（第 6-10 章）",
                "/set_level <1-100>　直接设置等级",
                "/add_passive_points <n>　补回跳过任务少拿的天赋点",
                "/god　攻速施法 +1000%、大量回血回蓝；再输一次关闭",
                "/com　列出全部命令"),
            string.Join('\n',
                "快速過劇情：擊殺經驗 ×{0}，移動速度 +{1}%",
                "修改：/fast_xp <倍率>　/fast_speed <百分比>　/fast_lang <en | zh-Hans | zh-Hant>（會儲存）",
                "啟用 gm-commands 後的速通指令：",
                "/waypoints all　解鎖全部傳送點",
                "/goto <區域id>　直接前往某個區域，各章城鎮：",
                "　1_1_town … 1_5_town（第 1-5 章）　2_6_town … 2_10_town（第 6-10 章）",
                "/set_level <1-100>　直接設定等級",
                "/add_passive_points <n>　補回跳過任務少拿的天賦點",
                "/god　攻速施法 +1000%、大量回血回魔；再輸入一次關閉",
                "/com　列出全部指令"),
        ];

        public static readonly string[] LocalOnly =
        [
            "Only a local connection can change server settings.",
            "只有本地连接可以更改服务器设置。",
            "只有本機連線可以變更伺服器設定。",
        ];

        public static readonly string[] Usage =
        [
            "Usage: /{0} <{1}-{2}>  now: {3}",
            "用法：/{0} <{1}-{2}>　当前：{3}",
            "用法：/{0} <{1}-{2}>　目前：{3}",
        ];

        public static readonly string[] ExperienceSet =
        [
            "Kill experience is now x{0}.",
            "击杀经验倍率已设为 ×{0}。",
            "擊殺經驗倍率已設為 ×{0}。",
        ];

        public static readonly string[] SpeedSet =
        [
            "Extra movement speed is now +{0}%.",
            "额外移动速度已设为 +{0}%。",
            "額外移動速度已設為 +{0}%。",
        ];

        public static readonly string[] LanguageSet =
        [
            "/fast now answers in English.",
            "/fast 现在使用简体中文。",
            "/fast 現在使用繁體中文。",
        ];
    }
}
