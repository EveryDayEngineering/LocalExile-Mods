using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.SpectreManager;

// One atomic file per account and league, including both sides of a change of scope.
sealed class SpectreSave(Guid account, string league)
{
    readonly string _path = Path.Combine("data", "mods", "spectremanager",
        $"{account:N}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(league)))}.json");
    readonly Lock _gate = new();
    Dictionary<string, string>? _saved;

    public T Update<T>(string owner, Func<ISavedData, ISavedData, T> edit)
    {
        lock (_gate)
        {
            _saved ??= Read();
            var next = new Dictionary<string, string>(_saved);
            var character = new Section(next, owner + "/");
            var shared = new Section(next, "account/");
            var result = edit(character, shared);
            if (!character.Dirty && !shared.Dirty) return result;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(file, next);
                File.Move(temp, _path, overwrite: true);
                _saved = next;
            }
            finally { File.Delete(temp); }
            return result;
        }
    }

    Dictionary<string, string> Read()
    {
        try
        {
            using var file = File.OpenRead(_path);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(file)
                ?? throw new InvalidDataException("Invalid spectre library.");
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    sealed class Section(Dictionary<string, string> data, string prefix) : ISavedData
    {
        public bool Dirty { get; private set; }
        public string? Get(string key) => data.GetValueOrDefault(prefix + key);
        public bool Change(string key, Func<string?, string?> change)
        {
            string? old = Get(key);
            if (change(old) is not { } value || value == old) return false;
            data[prefix + key] = value;
            return Dirty = true;
        }
        public bool Remove(string key)
        {
            if (!data.Remove(prefix + key)) return false;
            return Dirty = true;
        }
        public IReadOnlyList<string> Keys(string? filter = null) =>
            [.. data.Keys.Where(k => k.StartsWith(prefix + filter, StringComparison.Ordinal))
                .Select(k => k[prefix.Length..]).Order(StringComparer.Ordinal)];
    }
}
