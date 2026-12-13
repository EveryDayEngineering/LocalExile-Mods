using System.Security.Cryptography;
using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Mods.SpectreManager.Client.Preview;

namespace LocalExile.Mods.SpectreManager.Client;

/// <summary>
/// Idle-loop previews for the cards. Each model is drawn once, on a background thread, from the player's own game
/// files, and kept only while on the current page. A ready preview is served to the game as virtual
/// textures. The game only reads a texture named in the markup when the window is built, so the window rebuilds
/// when a preview of the page it shows becomes ready (<see cref="Ready"/>).
/// </summary>
sealed class PreviewCache : IDisposable
{
    public const int Size = 128, FrameCount = 16;
    const string Version = "1"; // bump when the drawing changes: old caches are then redrawn
    const string VirtualDir = "Art/2DArt/Mods/SpectreManager/Preview/";


    readonly IClientContext _ctx;
    readonly Action<Action> _onGameThread;
    HashSet<string> _page = [];
    // Game thread only.
    readonly Dictionary<string, int> _ready = []; // key -> frames served (0: this model has no preview)
    readonly HashSet<string> _pending = [];
    readonly Dictionary<string, List<IDisposable>> _files = [];
    // Worker queue.
    readonly object _gate = new();
    readonly Queue<(string Key, string Model)> _queue = new();
    Task? _worker;
    readonly CancellationTokenSource _stop = new();
    bool _noDecoderLogged; // worker only
    volatile bool _disposed;

    /// <summary>Raised on the game thread when a model's preview is ready (or known to be missing).</summary>
    public event Action<string>? Ready;

    public PreviewCache(IClientContext ctx, Action<Action> onGameThread)
    {
        _ctx = ctx;
        _onGameThread = onGameThread;
    }

    public static string Key(string model) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{Version}|{Size}|{FrameCount}|{model.ToLowerInvariant()}")))[..16].ToLowerInvariant();

    public static string FramePath(string key, int frame) => $"{VirtualDir}{key}/f_{frame:D2}.dds";

    public void KeepPage(IEnumerable<string> models)
    {
        _page = models.Select(Key).ToHashSet();
        foreach (var key in _ready.Keys.Where(k => !_page.Contains(k)).ToArray())
        {
            if (_files.Remove(key, out var files))
                foreach (var file in files) file.Dispose();
            _ready.Remove(key);
        }
        lock (_gate)
        {
            int count = _queue.Count;
            while (count-- > 0)
            {
                var job = _queue.Dequeue();
                if (_page.Contains(job.Key)) _queue.Enqueue(job);
                else _pending.Remove(job.Key);
            }
        }
    }

    /// <summary>Game thread: the frames ready for this model (0 while drawing or when it has none); starts drawing it.</summary>
    public int Frames(string model)
    {
        if (_disposed || model.Length == 0) return 0;
        string key = Key(model);
        if (_ready.TryGetValue(key, out int n)) return n;
        if (_pending.Add(key))
        {
            lock (_gate)
            {
                _queue.Enqueue((key, model));
                _worker ??= Task.Run(Work);
            }
        }
        return 0;
    }

    void Work()
    {
        while (!_disposed)
        {
            (string Key, string Model) job;
            lock (_gate)
            {
                if (!_queue.TryDequeue(out job)) { _worker = null; return; }
            }
            List<(byte[] Dds, byte[] Header)> frames;
            try { frames = Load(job.Model); }
            catch (OperationCanceledException) when (_disposed) { return; }
            catch (Exception e)
            {
                _ctx.Logger.Warn($"Preview of {job.Model} failed: {e.Message}");
                frames = [];
            }
            if (!_disposed) _onGameThread(() => Serve(job.Key, frames));
        }
    }

    List<(byte[] Dds, byte[] Header)> Load(string model)
    {
        IFileOverlayService gameFiles = _ctx.Game.Files;
        if (!gameFiles.CanDecompressOodle())
        {
            if (!_noDecoderLogged)
            {
                _noDecoderLogged = true;
                _ctx.Logger.Warn("Previews: the game's decompressor is unavailable through the client extender (missing, or turned off after an error); new cards show no picture.");
            }
            return [];
        }

        var files = new GameFiles(path =>
        {
            _stop.Token.ThrowIfCancellationRequested();
            return gameFiles.ReadStockGameFile(path);
        }, (packed, output) =>
        {
            _stop.Token.ThrowIfCancellationRequested();
            gameFiles.DecompressOodle(packed, output);
        });
        var images = MonsterRenderer.Render(files, model, Size, FrameCount, [], _stop.Token);
        return [.. images.Select(DdsWriter.Write)];
    }

    void Serve(string key, List<(byte[] Dds, byte[] Header)> frames)
    {
        if (_disposed) return;
        _pending.Remove(key);
        if (!_page.Contains(key)) return;
        var files = _files[key] = [];
        for (int f = 0; f < frames.Count; f++)
        {
            string path = FramePath(key, f);
            files.Add(_ctx.Game.Files.RegisterVirtualFile(path, frames[f].Dds, priority: 60));
            files.Add(_ctx.Game.Files.RegisterVirtualFile(path + ".header", frames[f].Header, priority: 60));
        }
        _ready[key] = frames.Count;
        Ready?.Invoke(key);
    }

    public void Dispose()
    {
        _disposed = true;
        _stop.Cancel();
        Task? worker;
        lock (_gate) { _queue.Clear(); worker = _worker; }
        worker?.GetAwaiter().GetResult();
        _stop.Dispose();
        Ready = null;
        foreach (var file in _files.Values.SelectMany(files => files)) file.Dispose();
        _files.Clear();
        _ready.Clear();
        _pending.Clear();
    }
}
