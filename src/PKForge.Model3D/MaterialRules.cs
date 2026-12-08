namespace PKForge.Model3D;

/// <summary>How a part of a Pokémon model is drawn.</summary>
public enum PartKind
{
    /// <summary>Skin and body parts: fully opaque, back faces culled, texture alpha ignored (the game stores
    /// specular data there, so reading it as transparency makes whole bodies vanish).</summary>
    Body,
    /// <summary>The eye layer: alpha-blended over the face.</summary>
    Eye,
    /// <summary>Tail flames (Charmander line and others): drawn with a procedural flame, the source textures are
    /// shader masks, not colours.</summary>
    Flame,
    /// <summary>Parts the game hides at rest, such as Bulbasaur's extended vines.</summary>
    Hidden,
}

/// <summary>The rules learned from the game's models. Everything here is decided by names so a new Pokémon
/// needs no code, and one place changes when a new quirk is found.</summary>
public static class MaterialRules
{
    public static PartKind Classify(GlbModel model, GlbPrimitive primitive)
    {
        var m = primitive.Material >= 0 && primitive.Material < model.Materials.Length ? model.Materials[primitive.Material] : null;
        var material = m?.Name ?? "";
        var texture = m?.TextureName ?? "";
        if (primitive.NodeName.Contains("Tuta", StringComparison.OrdinalIgnoreCase)) return PartKind.Hidden;
        if (material.StartsWith("Fire", StringComparison.OrdinalIgnoreCase) || texture.Contains("Fire", StringComparison.OrdinalIgnoreCase)) return PartKind.Flame;
        // The texture decides: Bulbasaur's body material is mis-named "Eye" but its picture is the body texture.
        if (texture.Length > 0) return texture.Contains("Eye", StringComparison.OrdinalIgnoreCase) ? PartKind.Eye : PartKind.Body;
        return material.Contains("Eye", StringComparison.OrdinalIgnoreCase) ? PartKind.Eye : PartKind.Body;
    }

    /// <summary>Primitives that take part in sizing: everything that is drawn except flames and hidden parts.</summary>
    public static bool CountsForSize(GlbModel model, GlbPrimitive primitive) =>
        Classify(model, primitive) is PartKind.Body or PartKind.Eye;
}
