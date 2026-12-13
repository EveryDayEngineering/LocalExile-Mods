using System.Runtime.CompilerServices;

/// <summary>One mod load's /god state. Character names can be reused, and an area change creates a new Player.</summary>
sealed class GodMode : IDisposable
{
    sealed record Prior(bool God, bool Immune);
    readonly ConditionalWeakTable<Player, Prior> _active = new();
    readonly Dictionary<Guid, bool> _characters = [];
    bool _disposed;

    // The Gateway builds a connection's first command table before calculating its starting pools.
    public void Restore(Player player)
    {
        lock (_characters)
            if (!_disposed && player.Character.Id is Guid id && _characters.TryGetValue(id, out bool immune))
                Enable(player, immune);
    }

    void Enable(Player player, bool immune)
    {
        var prior = _active.GetValue(player, static p => new(p.God, p.Immune));
        player.God = true;
        player.Immune = immune || prior.Immune;
    }

    public async Task Command(Player player, string[] args)
    {
        bool on, immune;
        lock (_characters)
        {
            if (_disposed || player.Closed || player.LeavingArea) return;
            string mode = args.Length == 1 ? args[0].ToLowerInvariant() : "";
            on = args.Length == 0 ? !_active.TryGetValue(player, out _) : mode switch
            {
                "on" or "immune" or "stats" => true, "off" => false,
                _ => throw new ArgumentException("on, stats, immune or off"),
            };
            immune = on && mode != "stats";
            if (player.Character.Id is Guid id && id != Guid.Empty)
            {
                if (on) _characters[id] = immune;
                else _characters.Remove(id);
            }
            if (on) Enable(player, immune);
            else if (_active.TryGetValue(player, out var prior))
            {
                _active.Remove(player);
                (player.God, player.Immune) = (prior.God, prior.Immune);
            }
        }

        var burning = player.RighteousFire;
        await RefreshGodStats(player, refill: on);
        await RelightRighteousFire(player, "/god", burning);
        await player.Commands!.Reply(!on ? "God mode off." : immune ? "God mode on, immune to damage." : "God mode on (stats only).");
    }

    public void Dispose()
    {
        lock (_characters)
        {
            _disposed = true;
            _characters.Clear();
            foreach (var (player, prior) in _active)
            {
                (player.God, player.Immune) = (prior.God, prior.Immune);
                if (player.Closed || player.LeavingArea || prior.God) continue;
                // Recompute on the area's thread. A new load may already have enabled /god again by then.
                _ = player.Frames.Run(async () =>
                {
                    if (player.Closed || player.LeavingArea || player.God) return;
                    try
                    {
                        var burning = player.RighteousFire;
                        await RefreshGodStats(player, refill: false);
                        await RelightRighteousFire(player, "gm-commands unload", burning);
                    }
                    catch (Exception e) { Console.WriteLine($"[gm-commands] god off on unload: {e.Message}"); }
                });
            }
            _active.Clear();
        }
    }
}
