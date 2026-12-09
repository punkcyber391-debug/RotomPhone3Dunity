using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace PKForge.Model3D;

/// <summary>Reads a binary glTF (.glb) file into a <see cref="GlbModel"/>. Supports what FBX2glTF writes and what
/// gltf-transform produces: float and normalised-integer attributes, skins, node animations (linear / step),
/// embedded PNG / JPEG / WebP images. Sparse accessors, morph targets and cubic-spline tangents are ignored.</summary>
public static class GlbReader
{
    private const uint MagicGltf = 0x46546C67, ChunkJson = 0x4E4F534A, ChunkBin = 0x004E4942;

    public static GlbModel LoadFile(string path) => Load(File.ReadAllBytes(path), Path.GetFileNameWithoutExtension(path));

    public static GlbModel Load(byte[] data, string name) => new Parser(data).Parse(name);

    private sealed class Parser
    {
        private readonly byte[] _data;
        private JsonElement _root;
        private int _binStart;
        private int _binLength;
        private JsonElement[] _accessors = [];
        private JsonElement[] _bufferViews = [];

        public Parser(byte[] data) { _data = data; }

        public GlbModel Parse(string name)
        {
            if (_data.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(_data) != MagicGltf)
                throw new InvalidDataException("Not a .glb file.");
            var version = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(4));
            if (version != 2) throw new InvalidDataException($"Unsupported glTF version {version}.");

            var offset = 12;
            JsonDocument? doc = null;
            while (offset + 8 <= _data.Length)
            {
                var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset));
                var type = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset + 4));
                var start = offset + 8;
                if (start + length > _data.Length) throw new InvalidDataException("Truncated chunk.");
                if (type == ChunkJson) doc = JsonDocument.Parse(_data.AsMemory(start, length));
                else if (type == ChunkBin && _binLength == 0) { _binStart = start; _binLength = length; }
                offset = start + ((length + 3) & ~3);
            }
            if (doc is null) throw new InvalidDataException("No JSON chunk.");
            _root = doc.RootElement;
            _accessors = Array(_root, "accessors");
            _bufferViews = Array(_root, "bufferViews");

            var images = ReadImages(out var imageNames);
            var textureToImage = ReadTextureMap();
            var materials = ReadMaterials(textureToImage, imageNames);
            var skins = ReadSkins();
            var nodes = ReadNodes();
            var primitives = ReadPrimitives(nodes);
            var animations = ReadAnimations();
            return new GlbModel(name, nodes, primitives, materials, skins, images, animations);
        }

        // ── JSON helpers ─────────────────────────────────────────────────────

        private static JsonElement[] Array(JsonElement el, string prop) =>
            el.TryGetProperty(prop, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToArray() : [];

        private static int Int(JsonElement el, string prop, int fallback) =>
            el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : fallback;

        private static string Str(JsonElement el, string prop, string fallback) =>
            el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

        // ── accessors ────────────────────────────────────────────────────────

        private static int ComponentCount(string type) => type switch
        {
            "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16,
            _ => throw new InvalidDataException($"Unknown accessor type {type}."),
        };

        private static int ComponentSize(int componentType) => componentType switch
        {
            5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4,
            _ => throw new InvalidDataException($"Unknown component type {componentType}."),
        };

        private (int Start, int Stride, int Count, int Components, int ComponentType, bool Normalized, bool Present) Locate(int index)
        {
            var acc = _accessors[index];
            var count = Int(acc, "count", 0);
            var components = ComponentCount(Str(acc, "type", "SCALAR"));
            var componentType = Int(acc, "componentType", 5126);
            var normalized = acc.TryGetProperty("normalized", out var n) && n.ValueKind == JsonValueKind.True;
            if (!acc.TryGetProperty("bufferView", out var bvEl)) return (0, 0, count, components, componentType, normalized, false);
            var bv = _bufferViews[bvEl.GetInt32()];
            var size = ComponentSize(componentType) * components;
            var stride = Int(bv, "byteStride", 0);
            if (stride == 0) stride = size;
            var start = _binStart + Int(bv, "byteOffset", 0) + Int(acc, "byteOffset", 0);
            if (count > 0 && start + (count - 1) * stride + size > _binStart + _binLength)
                throw new InvalidDataException("Accessor runs past the end of the buffer.");
            return (start, stride, count, components, componentType, normalized, true);
        }

        private float[] ReadFloats(int index, out int components)
        {
            var (start, stride, count, comps, ct, normalized, present) = Locate(index);
            components = comps;
            var result = new float[count * comps];
            if (!present) return result;
            var csize = ComponentSize(ct);
            for (var i = 0; i < count; i++)
            {
                var row = start + i * stride;
                for (var c = 0; c < comps; c++)
                {
                    var span = _data.AsSpan(row + c * csize);
                    float v = ct switch
                    {
                        5126 => BinaryPrimitives.ReadSingleLittleEndian(span),
                        5120 => normalized ? Math.Max(((sbyte)span[0]) / 127f, -1f) : (sbyte)span[0],
                        5121 => normalized ? span[0] / 255f : span[0],
                        5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(span) / 32767f, -1f) : BinaryPrimitives.ReadInt16LittleEndian(span),
                        5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(span) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(span),
                        5125 => BinaryPrimitives.ReadUInt32LittleEndian(span),
                        _ => 0f,
                    };
                    result[i * comps + c] = v;
                }
            }
            return result;
        }

        private int[] ReadInts(int index, out int components)
        {
            var (start, stride, count, comps, ct, _, present) = Locate(index);
            components = comps;
            var result = new int[count * comps];
            if (!present) return result;
            var csize = ComponentSize(ct);
            for (var i = 0; i < count; i++)
            {
                var row = start + i * stride;
                for (var c = 0; c < comps; c++)
                {
                    var span = _data.AsSpan(row + c * csize);
                    result[i * comps + c] = ct switch
                    {
                        5120 => (sbyte)span[0],
                        5121 => span[0],
                        5122 => BinaryPrimitives.ReadInt16LittleEndian(span),
                        5123 => BinaryPrimitives.ReadUInt16LittleEndian(span),
                        5125 => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(span)),
                        _ => 0,
                    };
                }
            }
            return result;
        }

        // ── images, materials, skins ─────────────────────────────────────────

        private byte[][] ReadImages(out string[] names)
        {
            var list = new List<byte[]>();
            var nameList = new List<string>();
            foreach (var img in Array(_root, "images"))
            {
                nameList.Add(Str(img, "name", ""));
                if (img.TryGetProperty("bufferView", out var bvEl))
                {
                    var bv = _bufferViews[bvEl.GetInt32()];
                    var start = _binStart + Int(bv, "byteOffset", 0);
                    list.Add(_data.AsSpan(start, Int(bv, "byteLength", 0)).ToArray());
                }
                else list.Add([]);
            }
            names = nameList.ToArray();
            return list.ToArray();
        }

        private int[] ReadTextureMap()
        {
            var map = new List<int>();
            foreach (var tex in Array(_root, "textures"))
            {
                var source = Int(tex, "source", -1);
                if (source < 0 && tex.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("EXT_texture_webp", out var webp))
                    source = Int(webp, "source", -1);
                map.Add(source);
            }
            return map.ToArray();
        }

        private GlbMaterial[] ReadMaterials(int[] textureToImage, string[] imageNames)
        {
            var list = new List<GlbMaterial>();
            foreach (var m in Array(_root, "materials"))
            {
                var texture = -1;
                var color = Vector4.One;
                if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    if (pbr.TryGetProperty("baseColorTexture", out var bct))
                    {
                        var t = Int(bct, "index", -1);
                        if (t >= 0 && t < textureToImage.Length) texture = textureToImage[t];
                    }
                    if (pbr.TryGetProperty("baseColorFactor", out var f) && f.GetArrayLength() == 4)
                        color = new Vector4(f[0].GetSingle(), f[1].GetSingle(), f[2].GetSingle(), f[3].GetSingle());
                }
                list.Add(new GlbMaterial(Str(m, "name", ""), texture, texture >= 0 && texture < imageNames.Length ? imageNames[texture] : "", color, Str(m, "alphaMode", "OPAQUE"),
                    m.TryGetProperty("doubleSided", out var ds) && ds.ValueKind == JsonValueKind.True));
            }
            return list.ToArray();
        }

        private GlbSkin[] ReadSkins()
        {
            var list = new List<GlbSkin>();
            foreach (var s in Array(_root, "skins"))
            {
                var joints = s.GetProperty("joints").EnumerateArray().Select(j => j.GetInt32()).ToArray();
                var ibm = new Matrix4x4[joints.Length];
                if (s.TryGetProperty("inverseBindMatrices", out var acc))
                {
                    var f = ReadFloats(acc.GetInt32(), out _);
                    for (var i = 0; i < joints.Length && (i + 1) * 16 <= f.Length; i++) ibm[i] = ToMatrix(f, i * 16);
                }
                else System.Array.Fill(ibm, Matrix4x4.Identity);
                list.Add(new GlbSkin(joints, ibm));
            }
            return list.ToArray();
        }

        // glTF stores matrices column-major for column vectors; System.Numerics is row-vector, so the same 16
        // numbers read in order are the transpose we need (translation lands in M41..M43 either way).
        private static Matrix4x4 ToMatrix(float[] f, int o) => new(
            f[o], f[o + 1], f[o + 2], f[o + 3], f[o + 4], f[o + 5], f[o + 6], f[o + 7],
            f[o + 8], f[o + 9], f[o + 10], f[o + 11], f[o + 12], f[o + 13], f[o + 14], f[o + 15]);

        // ── nodes and meshes ─────────────────────────────────────────────────

        private GlbNode[] ReadNodes()
        {
            var raw = Array(_root, "nodes");
            var parents = new int[raw.Length];
            System.Array.Fill(parents, -1);
            for (var i = 0; i < raw.Length; i++)
                if (raw[i].TryGetProperty("children", out var ch))
                    foreach (var c in ch.EnumerateArray()) parents[c.GetInt32()] = i;

            var nodes = new GlbNode[raw.Length];
            for (var i = 0; i < raw.Length; i++)
            {
                var n = raw[i];
                var t = Vector3.Zero; var r = Quaternion.Identity; var s = Vector3.One;
                if (n.TryGetProperty("matrix", out var mat) && mat.GetArrayLength() == 16)
                {
                    var f = mat.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    if (Matrix4x4.Decompose(ToMatrix(f, 0), out var ds, out var dr, out var dt)) { s = ds; r = dr; t = dt; }
                }
                else
                {
                    if (n.TryGetProperty("translation", out var tr)) t = new Vector3(tr[0].GetSingle(), tr[1].GetSingle(), tr[2].GetSingle());
                    if (n.TryGetProperty("rotation", out var ro)) r = Quaternion.Normalize(new Quaternion(ro[0].GetSingle(), ro[1].GetSingle(), ro[2].GetSingle(), ro[3].GetSingle()));
                    if (n.TryGetProperty("scale", out var sc)) s = new Vector3(sc[0].GetSingle(), sc[1].GetSingle(), sc[2].GetSingle());
                }
                nodes[i] = new GlbNode(Str(n, "name", "node" + i), parents[i], t, r, s, Int(n, "mesh", -1), Int(n, "skin", -1));
            }
            return nodes;
        }

        private GlbPrimitive[] ReadPrimitives(GlbNode[] nodes)
        {
            var meshes = Array(_root, "meshes");
            var list = new List<GlbPrimitive>();
            for (var nodeIndex = 0; nodeIndex < nodes.Length; nodeIndex++)
            {
                var node = nodes[nodeIndex];
                if (node.Mesh < 0 || node.Mesh >= meshes.Length) continue;
                if (!meshes[node.Mesh].TryGetProperty("primitives", out var prims)) continue;
                foreach (var p in prims.EnumerateArray())
                {
                    if (Int(p, "mode", 4) != 4) continue; // triangles only
                    var attrs = p.GetProperty("attributes");
                    if (!attrs.TryGetProperty("POSITION", out var posAcc)) continue;
                    var positions = ReadFloats(posAcc.GetInt32(), out _);
                    var vertexCount = positions.Length / 3;

                    var indices = p.TryGetProperty("indices", out var idxAcc)
                        ? ReadInts(idxAcc.GetInt32(), out _)
                        : Enumerable.Range(0, vertexCount).ToArray();

                    var uvs = attrs.TryGetProperty("TEXCOORD_0", out var uvAcc) ? ReadFloats(uvAcc.GetInt32(), out _) : new float[vertexCount * 2];
                    var normals = attrs.TryGetProperty("NORMAL", out var nAcc) ? ReadFloats(nAcc.GetInt32(), out _) : SmoothNormals(positions, indices);

                    int[]? joints = null; float[]? weights = null;
                    if (node.Skin >= 0 && attrs.TryGetProperty("JOINTS_0", out var jAcc) && attrs.TryGetProperty("WEIGHTS_0", out var wAcc))
                    {
                        joints = ReadInts(jAcc.GetInt32(), out _);
                        weights = ReadFloats(wAcc.GetInt32(), out _);
                        NormaliseWeights(joints, weights);
                    }
                    list.Add(new GlbPrimitive(nodeIndex, node.Name, joints is null ? -1 : node.Skin, Int(p, "material", -1),
                        positions, normals, uvs, joints, weights, indices));
                }
            }
            return list.ToArray();
        }

        private static void NormaliseWeights(int[] joints, float[] weights)
        {
            for (var v = 0; v + 3 < weights.Length; v += 4)
            {
                var sum = weights[v] + weights[v + 1] + weights[v + 2] + weights[v + 3];
                if (sum > 1e-6f) { for (var k = 0; k < 4; k++) weights[v + k] /= sum; }
                else { weights[v] = 1f; weights[v + 1] = weights[v + 2] = weights[v + 3] = 0f; joints[v] = 0; }
            }
        }

        private static float[] SmoothNormals(float[] pos, int[] idx)
        {
            var normals = new float[pos.Length];
            for (var i = 0; i + 2 < idx.Length; i += 3)
            {
                int a = idx[i] * 3, b = idx[i + 1] * 3, c = idx[i + 2] * 3;
                var pa = new Vector3(pos[a], pos[a + 1], pos[a + 2]);
                var n = Vector3.Cross(new Vector3(pos[b], pos[b + 1], pos[b + 2]) - pa, new Vector3(pos[c], pos[c + 1], pos[c + 2]) - pa);
                foreach (var o in new[] { a, b, c }) { normals[o] += n.X; normals[o + 1] += n.Y; normals[o + 2] += n.Z; }
            }
            for (var v = 0; v + 2 < normals.Length; v += 3)
            {
                var n = new Vector3(normals[v], normals[v + 1], normals[v + 2]);
                n = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.UnitY;
                normals[v] = n.X; normals[v + 1] = n.Y; normals[v + 2] = n.Z;
            }
            return normals;
        }

        // ── animations ───────────────────────────────────────────────────────

        private GlbAnimation[] ReadAnimations()
        {
            var list = new List<GlbAnimation>();
            var index = 0;
            foreach (var a in Array(_root, "animations"))
            {
                var samplers = Array(a, "samplers");
                var channels = new List<GlbChannel>();
                var duration = 0f;
                foreach (var ch in Array(a, "channels"))
                {
                    var target = ch.GetProperty("target");
                    if (!target.TryGetProperty("node", out var nodeEl)) continue;
                    ChannelPath path;
                    switch (Str(target, "path", ""))
                    {
                        case "translation": path = ChannelPath.Translation; break;
                        case "rotation": path = ChannelPath.Rotation; break;
                        case "scale": path = ChannelPath.Scale; break;
                        default: continue; // morph weights are not used
                    }
                    var sampler = samplers[Int(ch, "sampler", 0)];
                    var times = ReadFloats(sampler.GetProperty("input").GetInt32(), out _);
                    var values = ReadFloats(sampler.GetProperty("output").GetInt32(), out var comps);
                    var interpolation = Str(sampler, "interpolation", "LINEAR");
                    if (interpolation == "CUBICSPLINE") values = KeepCubicValues(values, comps, times.Length);
                    if (times.Length == 0) continue;
                    duration = Math.Max(duration, times[^1]);
                    channels.Add(new GlbChannel(nodeEl.GetInt32(), path, times, values, interpolation == "STEP"));
                }
                list.Add(new GlbAnimation(Str(a, "name", "anim" + index), duration, channels.ToArray()));
                index++;
            }
            return list.ToArray();
        }

        // Cubic-spline output holds in-tangent, value, out-tangent per key; only the value is kept (played as linear).
        private static float[] KeepCubicValues(float[] values, int comps, int keys)
        {
            if (values.Length != keys * comps * 3) return values;
            var result = new float[keys * comps];
            for (var k = 0; k < keys; k++) System.Array.Copy(values, (k * 3 + 1) * comps, result, k * comps, comps);
            return result;
        }
    }
}
