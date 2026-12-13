using GameServer.Core.Protocol.Instance;

/// <summary>Item restrictions, each a switch (settings: requirements). The client checks an item's level requirement
/// against the byte the server sends with it, and its attribute requirements against virtual_*_for_requirements.</summary>
public sealed partial class QolMod
{
    sealed record RequirementChoices(bool NoLevel = false, bool NoStrength = false, bool NoDexterity = false,
        bool NoIntelligence = false, bool Gems = true);

    Func<Item, int>? _ownLevel;
    Func<Item, int>? _levelWrapper;
    RequirementChoices _requirements = new();

    const int Plenty = 1_000_000;

    void LoadRequirements(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _requirements = _choices.Requirements ?? new();
        var r = _requirements;
        if (r.NoLevel)
        {
            _ownLevel = Item.LevelRequirementOf;
            _levelWrapper = _ => 0;
            Item.LevelRequirementOf = _levelWrapper;
        }
        GameEvents.Stats.Add(id, sheet =>
        {
            if (_requirements.NoStrength) sheet.Add(Stat.VirtualStrengthForRequirements, Plenty);
            if (_requirements.NoDexterity) sheet.Add(Stat.VirtualDexterityForRequirements, Plenty);
            if (_requirements.NoIntelligence) sheet.Add(Stat.VirtualIntelligenceForRequirements, Plenty);
        });
        GameEvents.RequirementAttribute.Add(id, (_, attribute, _) =>
            !_requirements.Gems ? null
            : attribute == Stat.Strength && _requirements.NoStrength || attribute == Stat.Dexterity && _requirements.NoDexterity
                || attribute == Stat.Intelligence && _requirements.NoIntelligence ? Plenty : null);
        _log($"requirements: level {(r.NoLevel ? "off" : "on")}, strength {(r.NoStrength ? "off" : "on")}, dexterity {(r.NoDexterity ? "off" : "on")}, " +
            $"intelligence {(r.NoIntelligence ? "off" : "on")}");
    }

    /// <summary>Restores any hooked delegates cleanly so reloading or disabling leaves no ALC reference behind.</summary>
    void DisposeRequirements()
    {
        _requirements = new();
        if (_levelWrapper is not null && ReferenceEquals(Item.LevelRequirementOf, _levelWrapper))
            Item.LevelRequirementOf = _ownLevel;
        _levelWrapper = null;
        _ownLevel = null;
    }
}
