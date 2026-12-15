using GameServer.Modding;

// Endless Strand: the language setting (English, Simplified Chinese, Russian). The server keeps sending English text and the
// LECE client translates what it draws (StrandState "lang"), so the client's own text checks and the saves never change.
// Waypoint setting "language"; /strand lang en|zh|ru switches it until the next reload.
public sealed partial class EndlessStrandMod
{
    public sealed record LangChoice(string Language);
    static readonly string[] Languages = ["en", "zh", "ru"];
    string _lang = "en";

    void HookLang()
    {
        try
        {
            string want = _mod.Settings<LangChoice>().Language ?? "en";
            _lang = Array.IndexOf(Languages, want) >= 0 ? want : "en";
        }
        catch (Exception e) { _lang = "en"; _mod.Log($"endlessstrand: language setting unreadable ({e.GetBaseException().Message}), English"); }
        _mod.Log($"endlessstrand: language {_lang}");
    }

    async Task<bool> LangCommand(Player player, string[] args)
    {
        if (args is not ["lang", ..]) return false;
        string want = args.Length > 1 ? args[1].ToLowerInvariant() : "";
        if (Array.IndexOf(Languages, want) < 0) { await Say(player, $"Language: {_lang}. Use /strand lang en, zh or ru."); return true; }
        _lang = want;
        _mod.Log($"endlessstrand {Name(player)}: language {_lang}");
        await PushState(player);
        return true;
    }
}
