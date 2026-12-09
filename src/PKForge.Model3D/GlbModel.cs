using System.Numerics;

namespace PKForge.Model3D;

/// <summary>How an animation channel moves its node.</summary>
public enum ChannelPath { Translation, Rotation, Scale }

/// <summary>One node of the skeleton / scene tree. Local transform is translation, rotation and scale.</summary>
public sealed class GlbNode
{
    public GlbNode(string name, int parent, Vector3 translation, Quaternion rotation, Vector3 scale, int mesh, int skin)
    {
        Name = name; Parent = parent; Translation = translation; Rotation = rotation; Scale = scale; Mesh = mesh; Skin = skin;
    }
    public string Name { get; }
    /// <summary>Index of the parent node, or -1 for a root.</summary>
    public int Parent { get; }
    public Vector3 Translation { get; }
    public Quaternion Rotation { get; }
    public Vector3 Scale { get; }
    /// <summary>Mesh index (into <see cref="GlbModel.Meshes"/> groups) or -1.</summary>
    public int Mesh { get; }
    public int Skin { get; }
}

/// <summary>A skin: which nodes are the bones and the matrices that bring vertices into each bone's space.</summary>
public sealed class GlbSkin
{
    public GlbSkin(int[] joints, Matrix4x4[] inverseBind) { Joints = joints; InverseBind = inverseBind; }
    public int[] Joints { get; }
    public Matrix4x4[] InverseBind { get; }
}

public sealed class GlbMaterial
{
    public GlbMaterial(string name, int baseColorTexture, string textureName, Vector4 baseColor, string alphaMode, bool doubleSided)
    {
        Name = name; BaseColorTexture = baseColorTexture; TextureName = textureName; BaseColor = baseColor; AlphaMode = alphaMode; DoubleSided = doubleSided;
    }
    public string Name { get; }
    /// <summary>Index into <see cref="GlbModel.Images"/> (already resolved from texture to image), or -1.</summary>
    public int BaseColorTexture { get; }
    /// <summary>File name of the colour texture (e.g. pm0005_00_Eye1.png), empty when there is none. More reliable
    /// than the material name, which some game exports get wrong.</summary>
    public string TextureName { get; }
    public Vector4 BaseColor { get; }
    public string AlphaMode { get; }
    public bool DoubleSided { get; }
}

/// <summary>One drawable chunk: the triangles that share a material, with their skinning data.</summary>
public sealed class GlbPrimitive
{
    public GlbPrimitive(int nodeIndex, string nodeName, int skin, int material, float[] positions, float[] normals, float[] uvs,
        int[]? joints, float[]? weights, int[] indices)
    {
        NodeIndex = nodeIndex; NodeName = nodeName; Skin = skin; Material = material; Positions = positions; Normals = normals; Uvs = uvs;
        Joints = joints; Weights = weights; Indices = indices;
    }
    /// <summary>Index of the scene node that carries this mesh.</summary>
    public int NodeIndex { get; }
    /// <summary>Name of the scene node that carries this mesh (e.g. pm0005_00_BodySkin).</summary>
    public string NodeName { get; }
    /// <summary>Skin index, or -1 when the mesh is not skinned.</summary>
    public int Skin { get; }
    public int Material { get; }
    /// <summary>x,y,z per vertex.</summary>
    public float[] Positions { get; }
    /// <summary>x,y,z per vertex.</summary>
    public float[] Normals { get; }
    /// <summary>u,v per vertex.</summary>
    public float[] Uvs { get; }
    /// <summary>Four bone indices per vertex (index into the skin's joint list).</summary>
    public int[]? Joints { get; }
    /// <summary>Four weights per vertex, normalised to add up to 1.</summary>
    public float[]? Weights { get; }
    public int[] Indices { get; }
    public int VertexCount => Positions.Length / 3;
}

public sealed class GlbChannel
{
    public GlbChannel(int node, ChannelPath path, float[] times, float[] values, bool step)
    {
        Node = node; Path = path; Times = times; Values = values; Step = step;
    }
    public int Node { get; }
    public ChannelPath Path { get; }
    public float[] Times { get; }
    /// <summary>3 floats per key for translation/scale, 4 (x,y,z,w) for rotation.</summary>
    public float[] Values { get; }
    /// <summary>True for stepped (no blending between keys) animation.</summary>
    public bool Step { get; }
}

public sealed class GlbAnimation
{
    public GlbAnimation(string name, float duration, GlbChannel[] channels) { Name = name; Duration = duration; Channels = channels; }
    public string Name { get; }
    public float Duration { get; }
    public GlbChannel[] Channels { get; }
}

/// <summary>A loaded model: scene tree, drawable chunks, skins, materials, encoded textures and animations.</summary>
public sealed class GlbModel
{
    public GlbModel(string name, GlbNode[] nodes, GlbPrimitive[] primitives, GlbMaterial[] materials, GlbSkin[] skins,
        byte[][] images, GlbAnimation[] animations)
    {
        Name = name; Nodes = nodes; Primitives = primitives; Materials = materials; Skins = skins; Images = images; Animations = animations;
    }
    public string Name { get; }
    public GlbNode[] Nodes { get; }
    public GlbPrimitive[] Primitives { get; }
    public GlbMaterial[] Materials { get; }
    public GlbSkin[] Skins { get; }
    /// <summary>Encoded image files (PNG / JPEG / WebP), decoded by the platform.</summary>
    public byte[][] Images { get; }
    public GlbAnimation[] Animations { get; }

    /// <summary>Finds a clip by name. Game exports sometimes prefix names (<c>ba10_waitA01</c> for <c>waitA01</c>),
    /// so an exact match is tried first, then the same name after a prefix such as <c>ba10_</c>.</summary>
    public GlbAnimation? FindAnimation(string name)
    {
        var exact = Animations.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
        return exact ?? Animations.FirstOrDefault(a => string.Equals(BareName(a.Name), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The first clip whose bare name starts with <paramref name="stem"/> (e.g. "land" finds landA01).</summary>
    public GlbAnimation? FindAnimationStartingWith(string stem) =>
        Animations.FirstOrDefault(a => BareName(a.Name).StartsWith(stem, StringComparison.OrdinalIgnoreCase));

    /// <summary>The clip name without a leading two-letter, two-digit prefix such as "ba10_".</summary>
    public static string BareName(string name) =>
        name.Length > 5 && char.IsLetter(name[0]) && char.IsLetter(name[1]) && char.IsDigit(name[2]) && char.IsDigit(name[3]) && name[4] == '_'
            ? name[5..] : name;
}
