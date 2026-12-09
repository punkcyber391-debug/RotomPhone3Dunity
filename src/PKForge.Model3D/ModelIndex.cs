using System.Text.Json;

namespace PKForge.Model3D;

/// <summary>One converted model, as written to index.json by tools/ModelPipeline.</summary>
public sealed record ModelEntry(string File, int Dex, int Form, int Bytes, int Triangles, int Joints, string[] Clips,
    bool HasEyeLayer, bool HasFlame, string[] Warnings)
{
    /// <summary>A model is shown only when it has animations; a motionless export falls back to the flat picture.</summary>
    public bool Usable => Clips.Length > 0;
}

/// <summary>The list of models the app ships, and the rule that finds the right one for a Pokémon.</summary>
public sealed class ModelIndex
{
    // Species that have Mega Evolutions: the game files them as form 51 (and 52 for the second Mega of Charizard and
    // Mewtwo), while the save format calls them form 1 and 2.
    private static readonly HashSet<int> MegaSpecies =
    [
        3, 6, 9, 15, 18, 65, 80, 94, 115, 127, 130, 142, 150, 181, 208, 212, 214, 229, 248, 254, 257, 260, 282, 302, 303, 306,
        308, 310, 319, 323, 334, 354, 359, 362, 373, 376, 380, 381, 384, 428, 445, 448, 460, 475, 531, 719,
    ];

    private readonly Dictionary<(int Dex, int Form), ModelEntry> _byKey;

    private ModelIndex(IEnumerable<ModelEntry> entries)
    {
        _byKey = new Dictionary<(int, int), ModelEntry>();
        foreach (var e in entries) _byKey[(e.Dex, e.Form)] = e;
    }

    public static ModelIndex Empty { get; } = new([]);

    public int Count => _byKey.Count;

    public static ModelIndex Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("models", out var models)) return Empty;
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var list = new List<ModelEntry>();
        foreach (var m in models.EnumerateArray())
            if (m.Deserialize<ModelEntry>(options) is { } entry) list.Add(entry);
        return new ModelIndex(list);
    }

    /// <summary>The model for a Pokémon, or null when there is none that is correct for it: shiny Pokémon are not
    /// shown in 3D (only the normal-colour textures exist), and forms without a known file number stay flat.</summary>
    public ModelEntry? Find(int species, int form, bool shiny)
    {
        if (shiny) return null;
        var fileForm = FileForm(species, form);
        if (fileForm is null) return null;
        return _byKey.TryGetValue((species, fileForm.Value), out var entry) && entry.Usable ? entry : null;
    }

    /// <summary>Maps the save format's form number to the game file's form number, or null when unknown.</summary>
    public static int? FileForm(int species, int form)
    {
        if (form == 0) return 0;
        if (form is 1 or 2 && MegaSpecies.Contains(species)) return 50 + form;
        return null;
    }
}
