using System.Text;
using System.Text.Json;

namespace PKForge.Model3D.Tests;

/// <summary>Builds a tiny skinned model in memory: a quad on a two-bone skeleton where the child bone turns 90° about Z
/// over one second. Lets the tests check skinning, animation and rules without shipping any game asset.</summary>
internal static class TestGlb
{
    public static byte[] Build(string[]? clips = null, string material = "Body00", string image = "x_Body1.png", string meshNode = "pm_BodySkin")
    {
        clips ??= ["waitA01"];
        var bin = new List<byte>();
        var views = new List<object>();
        void Block(Action<BinaryWriter> write)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) write(w);
            var bytes = ms.ToArray();
            views.Add(new { buffer = 0, byteOffset = bin.Count, byteLength = bytes.Length });
            bin.AddRange(bytes);
            while (bin.Count % 4 != 0) bin.Add(0);
        }
        float[] pos = [1, 0, 0, 2, 0, 0, 1, 1, 0, 2, 1, 0];
        Block(w => { foreach (var f in pos) w.Write(f); });                                     // 0 positions
        Block(w => { for (var i = 0; i < 4; i++) { w.Write(0f); w.Write(0f); w.Write(1f); } });   // 1 normals
        Block(w => { for (var i = 0; i < 8; i++) w.Write(0f); });                                 // 2 uvs
        Block(w => { for (var i = 0; i < 4; i++) { w.Write((byte)1); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0); } }); // 3 joints
        Block(w => { for (var i = 0; i < 4; i++) { w.Write(1f); w.Write(0f); w.Write(0f); w.Write(0f); } });                     // 4 weights
        Block(w => { foreach (var i in new ushort[] { 0, 1, 2, 2, 1, 3 }) w.Write(i); });         // 5 indices
        Block(w => { for (var m = 0; m < 2; m++) foreach (var f in new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }) w.Write(f); }); // 6 inverse bind
        Block(w => { w.Write(0f); w.Write(1f); });                                                // 7 key times
        var s = MathF.Sqrt(0.5f);
        Block(w => { foreach (var f in new float[] { 0, 0, 0, 1, 0, 0, s, s }) w.Write(f); });    // 8 rotations: identity -> 90° about Z
        Block(w => w.Write(Encoding.ASCII.GetBytes("PNG!")));                                      // 9 image bytes

        object Acc(int view, int type, int count, string kind) => new { bufferView = view, componentType = type, count, type = kind };
        var accessors = new[]
        {
            Acc(0, 5126, 4, "VEC3"), Acc(1, 5126, 4, "VEC3"), Acc(2, 5126, 4, "VEC2"), Acc(3, 5121, 4, "VEC4"),
            Acc(4, 5126, 4, "VEC4"), Acc(5, 5123, 6, "SCALAR"), Acc(6, 5126, 2, "MAT4"), Acc(7, 5126, 2, "SCALAR"), Acc(8, 5126, 2, "VEC4"),
        };
        var animations = clips.Select(name => new
        {
            name,
            samplers = new[] { new { input = 7, output = 8, interpolation = "LINEAR" } },
            channels = new[] { new { sampler = 0, target = new { node = 1, path = "rotation" } } },
        }).ToArray();
        var json = JsonSerializer.Serialize(new
        {
            asset = new { version = "2.0" },
            scene = 0,
            scenes = new[] { new { nodes = new[] { 0, 2 } } },
            nodes = new object[] { new { name = "root", children = new[] { 1 } }, new { name = "child" }, new { name = meshNode, mesh = 0, skin = 0 } },
            skins = new[] { new { joints = new[] { 0, 1 }, inverseBindMatrices = 6 } },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0, NORMAL = 1, TEXCOORD_0 = 2, JOINTS_0 = 3, WEIGHTS_0 = 4 }, indices = 5, material = 0 } } } },
            materials = new[] { new { name = material, pbrMetallicRoughness = new { baseColorTexture = new { index = 0 } } } },
            textures = new[] { new { source = 0 } },
            images = new[] { new { name = image, mimeType = "image/png", bufferView = 9 } },
            accessors,
            bufferViews = views,
            buffers = new[] { new { byteLength = bin.Count } },
            animations,
        });

        var jsonBytes = new List<byte>(Encoding.UTF8.GetBytes(json));
        while (jsonBytes.Count % 4 != 0) jsonBytes.Add((byte)' ');
        using var output = new MemoryStream();
        using var o = new BinaryWriter(output);
        o.Write(0x46546C67u); o.Write(2u); o.Write((uint)(12 + 8 + jsonBytes.Count + 8 + bin.Count));
        o.Write((uint)jsonBytes.Count); o.Write(0x4E4F534Au); o.Write(jsonBytes.ToArray());
        o.Write((uint)bin.Count); o.Write(0x004E4942u); o.Write(bin.ToArray());
        return output.ToArray();
    }
}
