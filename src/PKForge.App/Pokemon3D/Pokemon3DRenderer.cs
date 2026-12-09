// The Android bindings change their nullability annotations between SDK versions; this file talks to them directly,
// so nullable analysis is off here rather than breaking the build on a harmless difference.
#nullable disable
#pragma warning disable CS0618

using System.Diagnostics;
using System.Numerics;
using Android.Graphics;
using Android.Opengl;
using Java.Nio;
using PKForge.Model3D;

namespace PKForge.App.Pokemon3D;

/// <summary>Draws one animated Pokémon model into a <see cref="SurfaceTexture"/> with OpenGL ES 3. Runs its own
/// thread at 30 frames per second, only while a model is set and the view is not paused. Skinning is done on the CPU
/// (<see cref="ModelAnimator"/>), so the GPU only receives finished triangles: one textured draw per part.</summary>
internal sealed class Pokemon3DRenderer
{
    private const int FrameMs = 33;
    private const float Yaw = -0.35f;          // slight three-quarter turn so the Pokémon is not drawn flat-on
    private const float BottomMargin = 0.03f;  // fraction of the box left under the feet

    // OpenGL ES constants, written out so nothing depends on how the Android bindings name them.
    private static class Gl
    {
        public const int ColorBufferBit = 0x4000, DepthBufferBit = 0x100, DepthTest = 0x0B71, Blend = 0x0BE2, CullFace = 0x0B44;
        public const int PolygonOffsetFill = 0x8037, Lequal = 0x0203, One = 1, OneMinusSrcAlpha = 0x0303;
        public const int Triangles = 4, UnsignedShort = 0x1403, Float = 0x1406;
        public const int ArrayBuffer = 0x8892, ElementArrayBuffer = 0x8893, StaticDraw = 0x88E4, DynamicDraw = 0x88E8;
        public const int Texture2D = 0x0DE1, Texture0 = 0x84C0, MinFilter = 0x2801, MagFilter = 0x2800, WrapS = 0x2802, WrapT = 0x2803;
        public const int Linear = 0x2601, LinearMipmapLinear = 0x2703, Repeat = 0x2901;
        public const int VertexShader = 0x8B31, FragmentShader = 0x8B30, CompileStatus = 0x8B81, LinkStatus = 0x8B82;
    }

    private const string VertexSource = @"#version 300 es
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUv;
uniform mat4 uMvp;
uniform mat3 uNormalMat;
out vec2 vUv;
out vec3 vNormal;
void main() {
    vUv = aUv;
    vNormal = normalize(uNormalMat * aNormal);
    gl_Position = uMvp * vec4(aPos, 1.0);
}";

    // uMode: 0 body (opaque, lit), 1 eye (alpha layer, already premultiplied), 2 flame (procedural, additive-looking).
    private const string FragmentSource = @"#version 300 es
precision mediump float;
in vec2 vUv;
in vec3 vNormal;
uniform sampler2D uTex;
uniform int uMode;
uniform float uTime;
uniform vec3 uLight;
out vec4 fragColor;
void main() {
    if (uMode == 2) {
        float h = clamp(vUv.y, 0.0, 1.0);
        float flick = 0.82 + 0.18 * sin(uTime * 13.0 + vUv.x * 18.0 + vUv.y * 9.0);
        vec3 col = mix(vec3(1.0, 0.92, 0.35), vec3(1.0, 0.38, 0.06), smoothstep(0.0, 1.0, h));
        float a = clamp((1.15 - h) * flick, 0.0, 1.0) * 0.9;
        fragColor = vec4(col * a, a);
        return;
    }
    vec4 t = texture(uTex, vUv);
    if (uMode == 1) { fragColor = t; return; }
    vec3 n = normalize(vNormal);
    float diffuse = max(dot(n, normalize(uLight)), 0.0);
    float rim = pow(1.0 - max(n.z, 0.0), 3.0) * 0.12;
    float light = 0.62 + 0.38 * diffuse;
    fragColor = vec4(t.rgb * light + rim, 1.0);
}";

    private readonly SurfaceTexture _surface;
    private readonly object _gate = new();
    private int _width, _height;
    private Thread _thread;
    private volatile bool _running;
    private volatile bool _paused;
    private GlbModel _pendingModel;
    private bool _modelChanged, _tap;

    private EGLDisplay _display;
    private EGLContext _context;
    private EGLSurface _eglSurface;

    private int _program, _uMvp, _uNormal, _uTex, _uMode, _uTime, _uLight, _whiteTexture;
    private ModelState _state;
    private readonly float[] _mvp = new float[16];
    private readonly float[] _normalMat = new float[9];

    /// <summary>Raised (on the render thread) when the model cannot be shown, so the screen can fall back to the flat picture.</summary>
    public event Action Failed;

    public Pokemon3DRenderer(SurfaceTexture surface, int width, int height)
    {
        _surface = surface; _width = width; _height = height;
    }

    public void Start()
    {
        _running = true;
        _thread = new Thread(Run) { Name = "Pokemon3D", IsBackground = true };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        lock (_gate) Monitor.PulseAll(_gate);
        try { _thread?.Join(1500); } catch (Exception) { /* thread already gone */ }
        _thread = null;
    }

    public void Resize(int width, int height) { lock (_gate) { _width = width; _height = height; } }

    public void SetModel(GlbModel model)
    {
        lock (_gate) { _pendingModel = model; _modelChanged = true; Monitor.PulseAll(_gate); }
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        lock (_gate) Monitor.PulseAll(_gate);
    }

    /// <summary>The Pokémon was tapped: play a reaction clip.</summary>
    public void Tap()
    {
        lock (_gate) { _tap = true; Monitor.PulseAll(_gate); }
    }

    // ── render thread ────────────────────────────────────────────────────────

    private void Run()
    {
        try
        {
            if (!InitEgl() || !InitGl()) { Services.AppLog.Warn("model3d", "OpenGL could not start"); Failed?.Invoke(); return; }
            var clock = Stopwatch.StartNew();
            var last = clock.ElapsedMilliseconds;
            var cleared = false;
            while (_running)
            {
                var frameStart = clock.ElapsedMilliseconds;
                GlbModel next; bool changed, tap;
                lock (_gate) { next = _pendingModel; changed = _modelChanged; _modelChanged = false; tap = _tap; _tap = false; }
                if (changed) { SwapModel(next); cleared = false; }

                if (_state is null)
                {
                    if (!cleared) { Clear(); Swap(); cleared = true; }
                    WaitForWork();
                    last = clock.ElapsedMilliseconds;
                    continue;
                }
                if (_paused)
                {
                    WaitForWork();
                    last = clock.ElapsedMilliseconds;
                    continue;
                }

                var dt = Math.Min((frameStart - last) / 1000f, 0.1f);
                last = frameStart;
                if (tap) _state.Director.Tap();
                _state.Director.Update(dt);
                Draw(frameStart / 1000f);
                Swap();
                var spent = (int)(clock.ElapsedMilliseconds - frameStart);
                if (spent < FrameMs) Thread.Sleep(FrameMs - spent);
            }
        }
        catch (Exception error)
        {
            Services.AppLog.Warn("model3d", $"Render thread stopped: {error.Message}");
            Failed?.Invoke();
        }
        finally
        {
            try { _state?.Release(); _state = null; DestroyGl(); } catch (Exception) { /* context already lost */ }
            DestroyEgl();
        }
    }

    private void WaitForWork()
    {
        lock (_gate)
        {
            if (_running && !_modelChanged) Monitor.Wait(_gate, 250);
        }
    }

    private void SwapModel(GlbModel model)
    {
        _state?.Release();
        _state = null;
        if (model is null) return;
        try { _state = new ModelState(model, _whiteTexture); }
        catch (Exception error)
        {
            Services.AppLog.Warn("model3d", $"Model {model.Name} could not be prepared: {error.Message}");
            Failed?.Invoke();
        }
    }

    // ── EGL ──────────────────────────────────────────────────────────────────

    private bool InitEgl()
    {
        _display = EGL14.EglGetDisplay(0); // EGL_DEFAULT_DISPLAY
        var version = new int[2];
        if (!EGL14.EglInitialize(_display, version, 0, version, 1)) return false;

        // Red, green, blue, alpha 8 bits each (the picture has transparent areas), 16-bit depth, OpenGL ES 3.
        var config = new EGLConfig[1];
        var count = new int[1];
        int[] Attribs(bool multisample) => multisample
            ? [0x3040, 0x40, 0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3025, 16, 0x3032, 1, 0x3031, 4, 0x3038]
            : [0x3040, 0x40, 0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3025, 16, 0x3038];
        var found = EGL14.EglChooseConfig(_display, Attribs(true), 0, config, 0, 1, count, 0) && count[0] > 0;
        if (!found) found = EGL14.EglChooseConfig(_display, Attribs(false), 0, config, 0, 1, count, 0) && count[0] > 0;
        if (!found) return false;

        _context = EGL14.EglCreateContext(_display, config[0], EGL14.EglNoContext, [0x3098, 3, 0x3038], 0); // CONTEXT_CLIENT_VERSION 3
        _eglSurface = EGL14.EglCreateWindowSurface(_display, config[0], _surface, [0x3038], 0);
        return EGL14.EglMakeCurrent(_display, _eglSurface, _eglSurface, _context);
    }

    private void DestroyEgl()
    {
        try
        {
            EGL14.EglMakeCurrent(_display, EGL14.EglNoSurface, EGL14.EglNoSurface, EGL14.EglNoContext);
            if (_eglSurface is not null) EGL14.EglDestroySurface(_display, _eglSurface);
            if (_context is not null) EGL14.EglDestroyContext(_display, _context);
            // The display is shared with the rest of the app, so it is not terminated.
        }
        catch (Exception) { /* nothing left to release */ }
        _eglSurface = null; _context = null;
    }

    private void Swap() => EGL14.EglSwapBuffers(_display, _eglSurface);

    // ── OpenGL ───────────────────────────────────────────────────────────────

    private bool InitGl()
    {
        var vertex = Compile(Gl.VertexShader, VertexSource);
        var fragment = Compile(Gl.FragmentShader, FragmentSource);
        if (vertex == 0 || fragment == 0) return false;
        _program = GLES20.GlCreateProgram();
        GLES20.GlAttachShader(_program, vertex);
        GLES20.GlAttachShader(_program, fragment);
        GLES20.GlLinkProgram(_program);
        var status = new int[1];
        GLES20.GlGetProgramiv(_program, Gl.LinkStatus, status, 0);
        if (status[0] == 0) { Services.AppLog.Warn("model3d", "Shader link failed: " + GLES20.GlGetProgramInfoLog(_program)); return false; }
        GLES20.GlDeleteShader(vertex);
        GLES20.GlDeleteShader(fragment);
        _uMvp = GLES20.GlGetUniformLocation(_program, "uMvp");
        _uNormal = GLES20.GlGetUniformLocation(_program, "uNormalMat");
        _uTex = GLES20.GlGetUniformLocation(_program, "uTex");
        _uMode = GLES20.GlGetUniformLocation(_program, "uMode");
        _uTime = GLES20.GlGetUniformLocation(_program, "uTime");
        _uLight = GLES20.GlGetUniformLocation(_program, "uLight");
        _whiteTexture = CreateTexture(new byte[] { 255, 255, 255, 255 }, 1, 1);
        return true;
    }

    private static int Compile(int type, string source)
    {
        var shader = GLES20.GlCreateShader(type);
        GLES20.GlShaderSource(shader, source);
        GLES20.GlCompileShader(shader);
        var status = new int[1];
        GLES20.GlGetShaderiv(shader, Gl.CompileStatus, status, 0);
        if (status[0] != 0) return shader;
        Services.AppLog.Warn("model3d", "Shader compile failed: " + GLES20.GlGetShaderInfoLog(shader));
        GLES20.GlDeleteShader(shader);
        return 0;
    }

    private static int CreateTexture(byte[] rgba, int w, int h)
    {
        var ids = new int[1];
        GLES20.GlGenTextures(1, ids, 0);
        GLES20.GlBindTexture(Gl.Texture2D, ids[0]);
        using var bitmap = Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888);
        for (var i = 0; i < w * h; i++)
            bitmap.SetPixel(i % w, i / w, Android.Graphics.Color.Argb(rgba[i * 4 + 3], rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]));
        GLUtils.TexImage2D(Gl.Texture2D, 0, bitmap, 0);
        GLES20.GlTexParameteri(Gl.Texture2D, Gl.MinFilter, Gl.Linear);
        GLES20.GlTexParameteri(Gl.Texture2D, Gl.MagFilter, Gl.Linear);
        return ids[0];
    }

    private void DestroyGl()
    {
        if (_whiteTexture != 0) GLES20.GlDeleteTextures(1, [_whiteTexture], 0);
        if (_program != 0) GLES20.GlDeleteProgram(_program);
        _whiteTexture = 0; _program = 0;
    }

    private void Clear()
    {
        GLES20.GlViewport(0, 0, _width, _height);
        GLES20.GlClearColor(0f, 0f, 0f, 0f);
        GLES20.GlClear(Gl.ColorBufferBit | Gl.DepthBufferBit);
    }

    private void Draw(float seconds)
    {
        int width, height;
        lock (_gate) { width = _width; height = _height; }
        if (width <= 0 || height <= 0) return;
        var s = _state;

        // Fit: the Pokémon's size over its idle loop fills the box, feet near the bottom, centred sideways.
        var size = s.Max - s.Min;
        var cx = (s.Min.X + s.Max.X) / 2f; var cz = (s.Min.Z + s.Max.Z) / 2f;
        var turn = MathF.Abs(Yaw);
        var halfWidth = MathF.Max(0.5f * (size.X * MathF.Cos(turn) + size.Z * MathF.Sin(turn)), 0.5f * size.X);
        var tall = MathF.Max(size.Y, 1e-4f);
        // The view is larger than the resting box (headroom for jumps and lunges); size to the resting box inside it.
        var coreWidth = width / (1f + 2f * Pokemon3DView.HeadroomSide);
        var coreHeight = height / (1f + Pokemon3DView.HeadroomTop);
        var pixelsPerUnit = MathF.Min(coreWidth * 0.94f / (2f * MathF.Max(halfWidth, 1e-4f)), coreHeight * 0.96f / tall);
        var radius = MathF.Max(0.5f * size.Length(), 1e-4f) * 3f; // wide depth range: lunges move well beyond the idle pose
        var rotation = Matrix4x4.CreateRotationY(Yaw);
        var model = Matrix4x4.CreateTranslation(-cx, -s.Min.Y, -cz) * rotation
                    * Matrix4x4.CreateScale(pixelsPerUnit * 2f / width, pixelsPerUnit * 2f / height, -0.9f / radius)
                    * Matrix4x4.CreateTranslation(0f, -1f + 2f * BottomMargin * coreHeight / height, 0f);
        Fill(model, _mvp);
        _normalMat[0] = rotation.M11; _normalMat[1] = rotation.M12; _normalMat[2] = rotation.M13;
        _normalMat[3] = rotation.M21; _normalMat[4] = rotation.M22; _normalMat[5] = rotation.M23;
        _normalMat[6] = rotation.M31; _normalMat[7] = rotation.M32; _normalMat[8] = rotation.M33;

        GLES20.GlViewport(0, 0, width, height);
        GLES20.GlClearColor(0f, 0f, 0f, 0f);
        GLES20.GlClear(Gl.ColorBufferBit | Gl.DepthBufferBit);
        GLES20.GlUseProgram(_program);
        GLES20.GlUniformMatrix4fv(_uMvp, 1, false, _mvp, 0);
        GLES20.GlUniformMatrix3fv(_uNormal, 1, false, _normalMat, 0);
        GLES20.GlUniform1i(_uTex, 0);
        GLES20.GlUniform1f(_uTime, seconds);
        GLES20.GlUniform3f(_uLight, -0.45f, 0.7f, 0.6f);
        GLES20.GlEnable(Gl.DepthTest);
        GLES20.GlDepthFunc(Gl.Lequal);

        // Bodies: opaque, back faces culled, texture alpha ignored.
        GLES20.GlDisable(Gl.Blend);
        GLES20.GlDepthMask(true);
        GLES20.GlEnable(Gl.CullFace);
        foreach (var part in s.Parts) if (part.Kind == PartKind.Body) DrawPart(s, part, 0);

        // Eyes: blended over the face, nudged toward the viewer so they never z-fight with the skin.
        GLES20.GlEnable(Gl.Blend);
        GLES20.GlBlendFunc(Gl.One, Gl.OneMinusSrcAlpha);
        GLES20.GlDepthMask(false);
        GLES20.GlDisable(Gl.CullFace);
        GLES20.GlEnable(Gl.PolygonOffsetFill);
        GLES20.GlPolygonOffset(-1f, -1f);
        foreach (var part in s.Parts) if (part.Kind == PartKind.Eye) DrawPart(s, part, 1);
        GLES20.GlDisable(Gl.PolygonOffsetFill);

        // Flames: procedural glow.
        foreach (var part in s.Parts) if (part.Kind == PartKind.Flame) DrawPart(s, part, 2);
        GLES20.GlDepthMask(true);
    }

    private void DrawPart(ModelState s, Part part, int mode)
    {
        part.Upload(s.Animator);
        GLES20.GlUniform1i(_uMode, mode);
        GLES20.GlActiveTexture(Gl.Texture0);
        GLES20.GlBindTexture(Gl.Texture2D, part.Texture != 0 ? part.Texture : _whiteTexture);
        GLES20.GlBindBuffer(Gl.ArrayBuffer, part.Vbo);
        GLES20.GlEnableVertexAttribArray(0);
        GLES20.GlVertexAttribPointer(0, 3, Gl.Float, false, 32, 0);
        GLES20.GlEnableVertexAttribArray(1);
        GLES20.GlVertexAttribPointer(1, 3, Gl.Float, false, 32, 12);
        GLES20.GlEnableVertexAttribArray(2);
        GLES20.GlVertexAttribPointer(2, 2, Gl.Float, false, 32, 24);
        GLES20.GlBindBuffer(Gl.ElementArrayBuffer, part.Ebo);
        GLES20.GlDrawElements(Gl.Triangles, part.IndexCount, Gl.UnsignedShort, 0);
    }

    /// <summary>System.Numerics matrices are row-vector; OpenGL reads the same 16 numbers as the column-vector matrix we want.</summary>
    private static void Fill(Matrix4x4 m, float[] d)
    {
        d[0] = m.M11; d[1] = m.M12; d[2] = m.M13; d[3] = m.M14;
        d[4] = m.M21; d[5] = m.M22; d[6] = m.M23; d[7] = m.M24;
        d[8] = m.M31; d[9] = m.M32; d[10] = m.M33; d[11] = m.M34;
        d[12] = m.M41; d[13] = m.M42; d[14] = m.M43; d[15] = m.M44;
    }

    // ── per-model resources ──────────────────────────────────────────────────

    /// <summary>Everything on the GPU for the model on screen, plus its animation state.</summary>
    private sealed class ModelState
    {
        private readonly int[] _textures;
        public readonly ModelAnimator Animator;
        public readonly AnimationDirector Director;
        public readonly List<Part> Parts = new();
        public readonly Vector3 Min, Max;

        public ModelState(GlbModel model, int whiteTexture)
        {
            Animator = new ModelAnimator(model);
            Director = new AnimationDirector(Animator);
            _textures = new int[model.Images.Length];
            foreach (var primitive in model.Primitives)
            {
                var kind = MaterialRules.Classify(model, primitive);
                if (kind == PartKind.Hidden || primitive.VertexCount == 0 || primitive.Indices.Length == 0 || primitive.VertexCount > 65535) continue;
                var image = primitive.Material >= 0 ? model.Materials[primitive.Material].BaseColorTexture : -1;
                Parts.Add(new Part(primitive, kind, kind == PartKind.Flame ? 0 : TextureFor(model, image)));
            }
            var idle = model.FindAnimation(AnimationDirector.IdleA)?.Name;
            var (min, max) = Animator.MeasureBounds(idle, 8, p => MaterialRules.CountsForSize(model, p));
            if (min.X > max.X) { min = new Vector3(-0.5f, 0f, -0.5f); max = new Vector3(0.5f, 1f, 0.5f); } // nothing measurable
            Min = min; Max = max;
            Director.Start();
        }

        private int TextureFor(GlbModel model, int image)
        {
            if (image < 0 || image >= model.Images.Length || model.Images[image].Length == 0) return 0;
            if (_textures[image] != 0) return _textures[image];
            var bytes = model.Images[image];
            using var bitmap = BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length);
            if (bitmap is null) return 0;
            var ids = new int[1];
            GLES20.GlGenTextures(1, ids, 0);
            GLES20.GlBindTexture(Gl.Texture2D, ids[0]);
            GLUtils.TexImage2D(Gl.Texture2D, 0, bitmap, 0);
            GLES20.GlGenerateMipmap(Gl.Texture2D);
            GLES20.GlTexParameteri(Gl.Texture2D, Gl.MinFilter, Gl.LinearMipmapLinear);
            GLES20.GlTexParameteri(Gl.Texture2D, Gl.MagFilter, Gl.Linear);
            GLES20.GlTexParameteri(Gl.Texture2D, Gl.WrapS, Gl.Repeat);
            GLES20.GlTexParameteri(Gl.Texture2D, Gl.WrapT, Gl.Repeat);
            _textures[image] = ids[0];
            return ids[0];
        }

        public void Release()
        {
            foreach (var part in Parts) part.Release();
            Parts.Clear();
            var live = _textures.Where(t => t != 0).ToArray();
            if (live.Length > 0) GLES20.GlDeleteTextures(live.Length, live, 0);
        }
    }

    /// <summary>One drawable chunk on the GPU: a vertex buffer refilled every frame and a fixed index buffer.</summary>
    private sealed class Part
    {
        private readonly GlbPrimitive _primitive;
        private readonly float[] _positions, _normals, _data;
        private readonly Java.Nio.FloatBuffer _buffer;
        public readonly PartKind Kind;
        public readonly int Texture, Vbo, Ebo, IndexCount;

        public Part(GlbPrimitive primitive, PartKind kind, int texture)
        {
            _primitive = primitive; Kind = kind; Texture = texture; IndexCount = primitive.Indices.Length;
            var vertices = primitive.VertexCount;
            _positions = new float[vertices * 3]; _normals = new float[vertices * 3]; _data = new float[vertices * 8];
            for (var v = 0; v < vertices; v++) { _data[v * 8 + 6] = primitive.Uvs[v * 2]; _data[v * 8 + 7] = primitive.Uvs[v * 2 + 1]; }

            var ids = new int[2];
            GLES20.GlGenBuffers(2, ids, 0);
            Vbo = ids[0]; Ebo = ids[1];
            _buffer = ByteBuffer.AllocateDirect(_data.Length * 4).Order(ByteOrder.NativeOrder()).AsFloatBuffer();
            _buffer.Put(_data);
            _buffer.Position(0);
            GLES20.GlBindBuffer(Gl.ArrayBuffer, Vbo);
            GLES20.GlBufferData(Gl.ArrayBuffer, _data.Length * 4, _buffer, Gl.DynamicDraw);

            var shorts = new short[IndexCount];
            for (var i = 0; i < IndexCount; i++) shorts[i] = unchecked((short)primitive.Indices[i]);
            var index = ByteBuffer.AllocateDirect(IndexCount * 2).Order(ByteOrder.NativeOrder()).AsShortBuffer();
            index.Put(shorts);
            index.Position(0);
            GLES20.GlBindBuffer(Gl.ElementArrayBuffer, Ebo);
            GLES20.GlBufferData(Gl.ElementArrayBuffer, IndexCount * 2, index, Gl.StaticDraw);
        }

        /// <summary>Skins the vertices for the current pose and sends them to the GPU.</summary>
        public void Upload(ModelAnimator animator)
        {
            animator.Skin(_primitive, _positions, _normals);
            for (var v = 0; v < _primitive.VertexCount; v++)
            {
                var o = v * 8;
                _data[o] = _positions[v * 3]; _data[o + 1] = _positions[v * 3 + 1]; _data[o + 2] = _positions[v * 3 + 2];
                _data[o + 3] = _normals[v * 3]; _data[o + 4] = _normals[v * 3 + 1]; _data[o + 5] = _normals[v * 3 + 2];
            }
            _buffer.Position(0);
            _buffer.Put(_data);
            _buffer.Position(0);
            GLES20.GlBindBuffer(Gl.ArrayBuffer, Vbo);
            GLES20.GlBufferSubData(Gl.ArrayBuffer, 0, _data.Length * 4, _buffer);
        }

        public void Release() => GLES20.GlDeleteBuffers(2, [Vbo, Ebo], 0);
    }
}
