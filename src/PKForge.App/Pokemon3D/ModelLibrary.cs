using PKForge.Domain;
using PKForge.Model3D;

namespace PKForge.App.Pokemon3D;

/// <summary>Finds and loads the 3D model of a Pokémon from the app package (Resources/Models3D, produced by
/// tools/ModelPipeline). Everything is local: no network. Returns null whenever there is no correct model, and
/// callers then keep drawing the flat picture, so an app built without models behaves exactly as before.</summary>
public sealed class ModelLibrary
{
    private const int CacheSize = 3;
    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly List<(string File, GlbModel Model)> _cache = new();
    private ModelIndex? _index;

    public async Task<GlbModel?> LoadAsync(SpriteLook look)
    {
        try
        {
            var index = await GetIndexAsync().ConfigureAwait(false);
            var entry = index.Find(look.Species, look.Form, look.Shiny);
            if (entry is null) return null;
            lock (_cacheLock)
            {
                var hit = _cache.FindIndex(c => c.File == entry.File);
                if (hit >= 0)
                {
                    var cached = _cache[hit];
                    _cache.RemoveAt(hit);
                    _cache.Add(cached); // most recently used goes last
                    return cached.Model;
                }
            }
            await using var stream = await FileSystem.OpenAppPackageFileAsync("models3d/" + entry.File).ConfigureAwait(false);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory).ConfigureAwait(false);
            var bytes = memory.ToArray();
            var model = await Task.Run(() => GlbReader.Load(bytes, entry.File)).ConfigureAwait(false);
            lock (_cacheLock)
            {
                _cache.Add((entry.File, model));
                while (_cache.Count > CacheSize) _cache.RemoveAt(0);
            }
            return model;
        }
        catch (Exception error)
        {
            Services.AppLog.Warn("model3d", $"No 3D model for species {look.Species}: {error.Message}");
            return null;
        }
    }

    private async Task<ModelIndex> GetIndexAsync()
    {
        if (_index is not null) return _index;
        await _indexLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_index is not null) return _index;
            try
            {
                await using var stream = await FileSystem.OpenAppPackageFileAsync("models3d/index.json").ConfigureAwait(false);
                using var reader = new StreamReader(stream);
                _index = ModelIndex.Parse(await reader.ReadToEndAsync().ConfigureAwait(false));
            }
            catch (Exception)
            {
                _index = ModelIndex.Empty; // the app was built without 3D models
            }
            return _index;
        }
        finally { _indexLock.Release(); }
    }
}
