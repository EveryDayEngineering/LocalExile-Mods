namespace LocalExile.Mods.ModFinder.Client;

/// <summary>The mod's own text in English, Russian and Simplified Chinese.</summary>
public static class Texts
{
    public static readonly string[] Codes = ["en", "ru", "zh"], Labels = ["EN", "RU", "中文"];
    public static int Language;

    static readonly Dictionary<string, string[]> All = new(StringComparer.Ordinal)
    {
        ["title"] = ["Mod Finder", "Поиск свойств", "词缀查找"],
        ["on"] = ["Finder: On", "Поиск: вкл.", "查找：开"],
        ["off"] = ["Finder: Off", "Поиск: выкл.", "查找：关"],
        ["dimOn"] = ["Dim Others: On", "Затемнять: вкл.", "淡化其他：开"],
        ["dimOff"] = ["Dim Others: Off", "Затемнять: выкл.", "淡化其他：关"],
        ["clear"] = ["Clear", "Очистить", "清空"],
        ["done"] = ["Done", "Готово", "完成"],
        ["need"] = ["Show items with at least", "Показывать предметы, где есть", "显示至少满足"],
        ["of"] = ["of {0} picks", "из {0} выбранных", "项（共 {0} 项）"],
        ["impOn"] = ["Implicits: On", "Собственные: вкл.", "基底词缀：开"],
        ["impOff"] = ["Implicits: Off", "Собственные: выкл.", "基底词缀：关"],
        ["any"] = ["Any", "Все", "任意"],
        ["hint"] = ["Right-click a tab to rename it or change its color.", "Щёлкните по вкладке правой кнопкой, чтобы изменить имя или цвет.", "右键点击标签可修改名称或颜色。"],
        ["none"] = ["Press Add Stat and pick what you want to find.", "Нажмите «Добавить» и выберите нужные свойства.", "点击“添加词缀”，选择想要查找的词缀。"],
        ["found"] = ["{0} full, {1} partial", "Полных: {0}, частичных: {1}", "完全符合 {0}，部分符合 {1}"],

        ["picks"] = ["Your Picks", "Ваш выбор", "已选词缀"],
        ["add"] = ["+ Add Stat", "+ Добавить", "+ 添加词缀"],
        ["search"] = ["Search stats...", "Поиск по названию...", "搜索词缀..."],
        ["picked"] = ["{0} picked", "Выбрано: {0}", "已选 {0}"],
        ["page"] = ["{0} of {1}", "{0} из {1}", "{0} / {1}"],
        ["nothing"] = ["No stat with that name.", "Нет такого свойства.", "没有找到该词缀。"],
        ["hintAdd"] = ["Click a stat to add it. Click it again to take it off.", "Щёлкните свойство, чтобы добавить. Щёлкните ещё раз, чтобы убрать.", "点击词缀即可添加，再次点击可移除。"],
        ["catAll"] = ["All", "Все", "全部"],
        ["catLife"] = ["Life and Mana", "Здоровье, мана", "生命与魔力"],
        ["catDefence"] = ["Defence", "Защита", "防御"],
        ["catRes"] = ["Resistances", "Сопротивления", "抗性"],
        ["catPct"] = ["% Damage", "% урона", "伤害 %"],
        ["catFlat"] = ["Flat Damage", "Добавл. урон", "附加伤害"],
        ["catSpeed"] = ["Speed", "Скорость", "速度"],
        ["catCrit"] = ["Critical", "Крит. удары", "暴击"],
        ["catMinion"] = ["Minions, Gems", "Приспеш., камни", "召唤与宝石"],
        ["catOther"] = ["Other", "Прочее", "其他"],
        ["physpct"] = ["% Physical Damage", "% физ. урона", "物理伤害 %"],
        ["physflat"] = ["Flat Physical Damage", "Добавл. физ. урон", "附加物理伤害"],
        ["firepct"] = ["% Fire Damage", "% урона огнём", "火焰伤害 %"],
        ["fireflat"] = ["Flat Fire Damage", "Добавл. урон огнём", "附加火焰伤害"],
        ["coldpct"] = ["% Cold Damage", "% урона холодом", "冰霜伤害 %"],
        ["coldflat"] = ["Flat Cold Damage", "Добавл. урон холодом", "附加冰霜伤害"],
        ["lightpct"] = ["% Lightning Damage", "% урона молнией", "闪电伤害 %"],
        ["lightflat"] = ["Flat Lightning Damage", "Добавл. урон молнией", "附加闪电伤害"],
        ["chaospct"] = ["% Chaos Damage", "% урона хаосом", "混沌伤害 %"],
        ["chaosflat"] = ["Flat Chaos Damage", "Добавл. урон хаосом", "附加混沌伤害"],
        ["elepct"] = ["% Elemental Damage", "% урона стихий", "元素伤害 %"],
        ["eleflat"] = ["Flat Elemental Damage", "Добавл. урон стихий", "附加元素伤害"],
        ["critchance"] = ["Critical Chance", "Шанс крит. удара", "暴击率"],
        ["critmulti"] = ["Critical Multiplier", "Множитель крит. удара", "暴击伤害加成"],

        ["life"] = ["Life", "Здоровье", "生命"],
        ["liferec"] = ["Life Recovery", "Восстановление здоровья", "生命恢复"],
        ["es"] = ["Energy Shield", "Энергетический щит", "能量护盾"],
        ["armour"] = ["Armour", "Броня", "护甲"],
        ["evasion"] = ["Evasion", "Уклонение", "闪避"],
        ["block"] = ["Block", "Блок", "格挡"],
        ["suppress"] = ["Spell Suppression", "Подавление чар", "法术压制"],
        ["mana"] = ["Mana", "Мана", "魔力"],
        ["attr"] = ["Attributes", "Характеристики", "属性"],
        ["move"] = ["Movement Speed", "Скорость передвижения", "移动速度"],
        ["anyres"] = ["Any Resistance", "Любое сопр.", "任意抗性"],
        ["fireres"] = ["Fire Resistance", "Сопр. огню", "火焰抗性"],
        ["coldres"] = ["Cold Resistance", "Сопр. холоду", "冰霜抗性"],
        ["lightres"] = ["Lightning Resistance", "Сопр. молнии", "闪电抗性"],
        ["chaosres"] = ["Chaos Resistance", "Сопр. хаосу", "混沌抗性"],
        ["aspd"] = ["Attack Speed", "Скорость атаки", "攻击速度"],
        ["cspd"] = ["Cast Speed", "Скорость чар", "施法速度"],
        ["crit"] = ["Any Critical", "Любые крит. свойства", "任意暴击"],
        ["acc"] = ["Accuracy", "Меткость", "命中值"],
        ["rarity"] = ["Item Rarity", "Редкость предметов", "物品稀有度"],
        ["phys"] = ["Any Physical Damage", "Любой физ. урон", "任意物理伤害"],
        ["fire"] = ["Any Fire Damage", "Любой урон огнём", "任意火焰伤害"],
        ["cold"] = ["Any Cold Damage", "Любой урон холодом", "任意冰霜伤害"],
        ["light"] = ["Any Lightning Damage", "Любой урон молнией", "任意闪电伤害"],
        ["anyele"] = ["Any Elemental Damage", "Любой урон стихий", "任意元素伤害"],
        ["chaos"] = ["Any Chaos Damage", "Любой урон хаосом", "任意混沌伤害"],
        ["spell"] = ["% Spell Damage", "% урона от чар", "法术伤害 %"],
        ["spellflat"] = ["Flat Spell Damage", "Добавл. урон чар", "附加法术伤害"],
        ["dot"] = ["Damage over Time", "Урон со временем", "持续伤害"],
        ["minion"] = ["Minions", "Приспешники", "召唤生物"],
        ["gems"] = ["Gem Levels", "Уровни камней", "宝石等级"],
    };

    // Shorter names for a picked row, where the tier arrows take part of the width.
    static readonly Dictionary<string, string[]> Shorts = new(StringComparer.Ordinal)
    {
        ["liferec"] = ["Life Recovery", "Восст. здоровья", "生命恢复"],
        ["es"] = ["Energy Shield", "Энерг. щит", "能量护盾"],
        ["suppress"] = ["Spell Suppr.", "Подавл. чар", "法术压制"],
        ["attr"] = ["Attributes", "Характер.", "属性"],
        ["move"] = ["Move Speed", "Скор. передв.", "移动速度"],
        ["anyres"] = ["Any Res", "Любое сопр.", "任意抗性"],
        ["fireres"] = ["Fire Res", "Сопр. огню", "火焰抗性"],
        ["coldres"] = ["Cold Res", "Сопр. холоду", "冰霜抗性"],
        ["lightres"] = ["Lightning Res", "Сопр. молнии", "闪电抗性"],
        ["chaosres"] = ["Chaos Res", "Сопр. хаосу", "混沌抗性"],
        ["rarity"] = ["Item Rarity", "Редкость", "物品稀有度"],
        ["spell"] = ["% Spell Dmg", "% урона чар", "法术伤害 %"],
        ["spellflat"] = ["Flat Spell", "Добавл. чар", "附加法术"],
        ["critmulti"] = ["Crit Multiplier", "Множ. крит. удара", "暴击伤害加成"],
        ["light"] = ["Any Lightning", "Любой, молния", "任意闪电伤害"],
        ["anyele"] = ["Any Elemental", "Любой, стихии", "任意元素伤害"],
        ["phys"] = ["Any Physical", "Любой, физ.", "任意物理伤害"],
        ["crit"] = ["Any Critical", "Любые крит.", "任意暴击"],
        ["physpct"] = ["% Physical Dmg", "% физ. урона", "物理伤害 %"],
        ["physflat"] = ["Flat Physical", "Доб. физ. урон", "附加物理"],
        ["firepct"] = ["% Fire Dmg", "% урона огнём", "火焰伤害 %"],
        ["fireflat"] = ["Flat Fire", "Доб. урон огнём", "附加火焰"],
        ["coldpct"] = ["% Cold Dmg", "% урона холодом", "冰霜伤害 %"],
        ["coldflat"] = ["Flat Cold", "Доб. урон холодом", "附加冰霜"],
        ["lightpct"] = ["% Lightning Dmg", "% урона молнией", "闪电伤害 %"],
        ["lightflat"] = ["Flat Lightning", "Доб. урон молнией", "附加闪电"],
        ["chaospct"] = ["% Chaos Dmg", "% урона хаосом", "混沌伤害 %"],
        ["chaosflat"] = ["Flat Chaos", "Доб. урон хаосом", "附加混沌"],
        ["elepct"] = ["% Elemental Dmg", "% урона стихий", "元素伤害 %"],
        ["eleflat"] = ["Flat Elemental", "Доб. урон стихий", "附加元素"],
        ["dot"] = ["Dmg over Time", "Урон со врем.", "持续伤害"],
        ["gems"] = ["Gem Levels", "Ур. камней", "宝石等级"],
        ["aspd"] = ["Attack Speed", "Скор. атаки", "攻击速度"],
    };

    public static string Short(string key) => Shorts.TryGetValue(key, out var s) ? s[Language] : T(key);

    // Other words a player may type for a stat, in any language setting.
    static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        ["life"] = "health hp", ["liferec"] = "regeneration leech", ["es"] = "es", ["mana"] = "regeneration leech", ["armour"] = "armor", ["evasion"] = "dodge",
        ["attr"] = "strength dexterity intelligence str dex int", ["move"] = "ms run boots", ["aspd"] = "ias", ["cspd"] = "", ["rarity"] = "iir quantity",
        ["anyres"] = "all resist elemental", ["critchance"] = "strike crit", ["critmulti"] = "strike crit multi", ["crit"] = "strike crit",
        ["dot"] = "bleed burn poison ignite multiplier", ["minion"] = "zombie skeleton spectre", ["gems"] = "socketed skill level", ["suppress"] = "suppression",
        ["eleflat"] = "added fire cold lightning", ["spellflat"] = "added", ["physflat"] = "added", ["fireflat"] = "added", ["coldflat"] = "added", ["lightflat"] = "added", ["chaosflat"] = "added",
        ["spell"] = "increased", ["physpct"] = "increased", ["firepct"] = "increased", ["coldpct"] = "increased", ["lightpct"] = "increased", ["chaospct"] = "increased", ["elepct"] = "increased",
    };

    /// <summary>True when every typed word is in the stat's name (as shown, or in English) or in its other words.</summary>
    public static bool Found(string key, string typed)
    {
        string all = $"{T(key)} {All[key][0]} {(Words.TryGetValue(key, out string? more) ? more : "")}";
        return typed.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => all.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    public static string T(string key) => All[key][Language];
    public static string T(string key, params object[] args) => string.Format(System.Globalization.CultureInfo.InvariantCulture, All[key][Language], args);
}
