using System.Numerics;

namespace PKForge.Model3D;

/// <summary>Plays the animation clips of one <see cref="GlbModel"/>: samples the skeleton, cross-fades between
/// clips, and skins the vertices on the CPU. One model has about 5,000 vertices, so this costs a fraction of a
/// millisecond per frame, needs no shader uniform space and behaves the same on every phone.</summary>
public sealed class ModelAnimator
{
    private readonly GlbModel _model;
    private readonly int[] _order;
    private readonly Vector3[] _t, _s, _t2, _s2;
    private readonly Quaternion[] _r, _r2;
    private readonly Matrix4x4[] _world;
    private readonly Matrix4x4[][] _skin;

    private GlbAnimation? _clip;
    private float _time;
    private bool _loop;
    private GlbAnimation? _previous;
    private float _previousTime;
    private float _fade, _fadeLength;

    public ModelAnimator(GlbModel model)
    {
        _model = model;
        var n = model.Nodes.Length;
        _t = new Vector3[n]; _s = new Vector3[n]; _r = new Quaternion[n];
        _t2 = new Vector3[n]; _s2 = new Vector3[n]; _r2 = new Quaternion[n];
        _world = new Matrix4x4[n];
        _skin = model.Skins.Select(s => new Matrix4x4[s.Joints.Length]).ToArray();
        _order = ParentsFirst(model.Nodes);
        Evaluate();
    }

    public GlbModel Model => _model;
    /// <summary>Name of the clip that is playing now (null before the first <see cref="Play"/>).</summary>
    public string? CurrentClip => _clip?.Name;
    /// <summary>True once a non-looping clip has reached its last frame.</summary>
    public bool Finished => _clip is not null && !_loop && _time >= _clip.Duration;

    public bool Has(string clip) => _model.FindAnimation(clip) is not null;

    /// <summary>Starts a clip, easing from whatever was playing over <paramref name="fadeSeconds"/>. Returns false if the model has no such clip.</summary>
    public bool Play(string clip, bool loop, float fadeSeconds = 0.18f)
    {
        var next = _model.FindAnimation(clip);
        if (next is null) return false;
        if (_clip is not null && fadeSeconds > 0f)
        {
            _previous = _clip; _previousTime = _time; _fade = 0f; _fadeLength = fadeSeconds;
        }
        else _previous = null;
        _clip = next; _time = 0f; _loop = loop;
        Evaluate();
        return true;
    }

    public void Update(float dt)
    {
        if (_clip is null) return;
        _time += dt;
        if (_clip.Duration > 0f && _loop) _time %= _clip.Duration;
        else if (_time > _clip.Duration) _time = _clip.Duration;
        if (_previous is not null)
        {
            _previousTime += dt;
            _previousTime = _previous.Duration > 0f ? _previousTime % _previous.Duration : 0f;
            _fade += dt;
            if (_fade >= _fadeLength) _previous = null;
        }
        Evaluate();
    }

    /// <summary>The bone matrices of a skin for the current pose (bind-pose inverse times current bone transform).</summary>
    public Matrix4x4[] SkinMatrices(int skin) => _skin[skin];

    public Matrix4x4 NodeWorld(int node) => _world[node];

    // ── pose ─────────────────────────────────────────────────────────────────

    private void Evaluate()
    {
        Sample(_clip, _time, _t, _r, _s);
        if (_previous is not null && _fadeLength > 0f)
        {
            var w = Math.Clamp(_fade / _fadeLength, 0f, 1f);
            Sample(_previous, _previousTime, _t2, _r2, _s2);
            for (var i = 0; i < _t.Length; i++)
            {
                _t[i] = Vector3.Lerp(_t2[i], _t[i], w);
                _s[i] = Vector3.Lerp(_s2[i], _s[i], w);
                _r[i] = Quaternion.Slerp(_r2[i], _r[i], w);
            }
        }
        foreach (var i in _order)
        {
            var local = Matrix4x4.CreateScale(_s[i]) * Matrix4x4.CreateFromQuaternion(_r[i]) * Matrix4x4.CreateTranslation(_t[i]);
            var parent = _model.Nodes[i].Parent;
            _world[i] = parent >= 0 ? local * _world[parent] : local;
        }
        for (var k = 0; k < _skin.Length; k++)
        {
            var skin = _model.Skins[k];
            for (var j = 0; j < skin.Joints.Length; j++) _skin[k][j] = skin.InverseBind[j] * _world[skin.Joints[j]];
        }
    }

    private void Sample(GlbAnimation? clip, float time, Vector3[] t, Quaternion[] r, Vector3[] s)
    {
        for (var i = 0; i < _model.Nodes.Length; i++)
        {
            var n = _model.Nodes[i];
            t[i] = n.Translation; r[i] = n.Rotation; s[i] = n.Scale;
        }
        if (clip is null) return;
        foreach (var ch in clip.Channels)
        {
            if (ch.Node < 0 || ch.Node >= t.Length) continue;
            var times = ch.Times;
            int hi = UpperKey(times, time), lo = Math.Max(hi - 1, 0);
            hi = Math.Min(hi, times.Length - 1);
            var span = times[hi] - times[lo];
            var f = ch.Step || span <= 1e-6f ? 0f : Math.Clamp((time - times[lo]) / span, 0f, 1f);
            switch (ch.Path)
            {
                case ChannelPath.Translation: t[ch.Node] = Vector3.Lerp(V3(ch.Values, lo), V3(ch.Values, hi), f); break;
                case ChannelPath.Scale: s[ch.Node] = Vector3.Lerp(V3(ch.Values, lo), V3(ch.Values, hi), f); break;
                case ChannelPath.Rotation: r[ch.Node] = Quaternion.Normalize(Quaternion.Slerp(Q(ch.Values, lo), Q(ch.Values, hi), f)); break;
            }
        }
    }

    private static Vector3 V3(float[] v, int k) => new(v[k * 3], v[k * 3 + 1], v[k * 3 + 2]);
    private static Quaternion Q(float[] v, int k) => new(v[k * 4], v[k * 4 + 1], v[k * 4 + 2], v[k * 4 + 3]);

    /// <summary>Index of the first key whose time is greater than <paramref name="time"/> (keys.Length if none).</summary>
    private static int UpperKey(float[] times, float time)
    {
        int lo = 0, hi = times.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (times[mid] <= time) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private static int[] ParentsFirst(GlbNode[] nodes)
    {
        var order = new List<int>(nodes.Length);
        var state = new byte[nodes.Length];
        void Visit(int i)
        {
            if (state[i] != 0) return;
            state[i] = 1;
            if (nodes[i].Parent >= 0) Visit(nodes[i].Parent);
            order.Add(i);
        }
        for (var i = 0; i < nodes.Length; i++) Visit(i);
        return order.ToArray();
    }

    // ── skinning ─────────────────────────────────────────────────────────────

    /// <summary>Writes the skinned positions and normals of a primitive for the current pose. Output arrays must
    /// hold at least 3 floats per vertex.</summary>
    public void Skin(GlbPrimitive p, float[] positions, float[] normals)
    {
        var count = p.VertexCount;
        if (p.Skin < 0 || p.Joints is null || p.Weights is null)
        {
            var world = _world[p.NodeIndex];
            for (var v = 0; v < count; v++)
            {
                var pos = Vector3.Transform(new Vector3(p.Positions[v * 3], p.Positions[v * 3 + 1], p.Positions[v * 3 + 2]), world);
                var nrm = Vector3.TransformNormal(new Vector3(p.Normals[v * 3], p.Normals[v * 3 + 1], p.Normals[v * 3 + 2]), world);
                Store(positions, normals, v, pos, nrm);
            }
            return;
        }
        var bones = _skin[p.Skin];
        for (var v = 0; v < count; v++)
        {
            var m = default(Matrix4x4);
            for (var k = 0; k < 4; k++)
            {
                var w = p.Weights[v * 4 + k];
                if (w <= 0f) continue;
                var j = p.Joints[v * 4 + k];
                if ((uint)j >= (uint)bones.Length) continue;
                m += bones[j] * w;
            }
            var pos = Vector3.Transform(new Vector3(p.Positions[v * 3], p.Positions[v * 3 + 1], p.Positions[v * 3 + 2]), m);
            var nrm = Vector3.TransformNormal(new Vector3(p.Normals[v * 3], p.Normals[v * 3 + 1], p.Normals[v * 3 + 2]), m);
            Store(positions, normals, v, pos, nrm);
        }
    }

    private static void Store(float[] positions, float[] normals, int v, Vector3 pos, Vector3 nrm)
    {
        positions[v * 3] = pos.X; positions[v * 3 + 1] = pos.Y; positions[v * 3 + 2] = pos.Z;
        var len = nrm.Length();
        if (len > 1e-8f) nrm /= len;
        normals[v * 3] = nrm.X; normals[v * 3 + 1] = nrm.Y; normals[v * 3 + 2] = nrm.Z;
    }

    /// <summary>The box that contains every kept primitive over the given clip (or the bind pose when null),
    /// sampled <paramref name="samples"/> times. Used to centre and scale a Pokémon to fit its box.</summary>
    public (Vector3 Min, Vector3 Max) MeasureBounds(string? clip, int samples, Func<GlbPrimitive, bool> include)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        var saved = (_clip, _time, _loop, _previous);
        var animation = clip is null ? null : _model.FindAnimation(clip);
        _previous = null;
        _clip = animation;
        samples = Math.Max(samples, 1);
        foreach (var p in _model.Primitives.Where(include))
        {
            var pos = new float[p.VertexCount * 3]; var nrm = new float[p.VertexCount * 3];
            for (var k = 0; k < samples; k++)
            {
                _time = animation is null ? 0f : animation.Duration * k / samples;
                Evaluate();
                Skin(p, pos, nrm);
                for (var v = 0; v < p.VertexCount; v++)
                {
                    var q = new Vector3(pos[v * 3], pos[v * 3 + 1], pos[v * 3 + 2]);
                    min = Vector3.Min(min, q); max = Vector3.Max(max, q);
                }
            }
        }
        (_clip, _time, _loop, _previous) = saved;
        Evaluate();
        return (min, max);
    }
}
