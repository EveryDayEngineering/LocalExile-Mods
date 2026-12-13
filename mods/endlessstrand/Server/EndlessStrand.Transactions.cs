using System.Security.Cryptography;
using System.Text;
using GameServer.Core;
using GameServer.Storage;

public sealed partial class EndlessStrandMod
{
    // Keep mod data under data/mods. The character save holds only a reference, committed alongside
    // the inventory/stash mutation. Write the inactive slot first so a rollback leaves the old one intact.
    static string SnapshotKey(Player player, string kind) =>
        $"endlessstrand.{kind}." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{player.Character.League}|{CharacterKey(player)}")));

    string SnapshotSlot(Player player, string kind, char slot) =>
        Path.Combine(Path.GetDirectoryName(_savePath)!, $"{SnapshotKey(player, kind)}-{slot}.txt");

    static string? Receipt(Player player, string kind) => CharacterSaves.ModuleData(Name(player), SnapshotKey(player, kind));

    string? ReadSlot(Player player, string kind, string? receipt)
    {
        if (receipt is null) return null;
        if (receipt.Length != 65 || receipt[0] is not ('0' or '1')) throw new InvalidDataException($"Invalid {kind} reference");
        var data = File.ReadAllBytes(SnapshotSlot(player, kind, receipt[0]));
        if (Convert.ToHexString(SHA256.HashData(data)) != receipt[1..]) throw new InvalidDataException($"Invalid {kind} snapshot");
        return Encoding.UTF8.GetString(data).TrimEnd('\r', '\n');
    }

    // Inside Saves.Atomically. Flush before another operation can reuse the previous slot.
    string CommitSlot(Player player, string kind, string? previous, string value)
    {
        _stopping.ThrowIfCancellationRequested();
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.BuildImport.HasPending)
            throw new InvalidOperationException("Character is leaving");
        var owner = OwnedCharacter(new SqliteAccountStore(Saves.Db), player);
        if (Receipt(player, kind) != previous) throw new InvalidOperationException($"{kind} changed");
        char slot = previous is ['0', ..] ? '1' : '0';
        string path = SnapshotSlot(player, kind, slot);
        WriteSnapshot(path, [value]);
        string receipt = slot + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        CharacterSaves.ChangeModuleData(owner.Name, SnapshotKey(player, kind), _ => receipt);
        Saves.FlushSession(owner.Name, player.Character.Account, owner.League);
        return receipt;
    }
}
