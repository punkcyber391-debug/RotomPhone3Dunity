// Android bindings differ in nullability annotations between SDK versions; see Pokemon3DRenderer.
#nullable disable
#pragma warning disable CS0618

using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Views;
using PKForge.Model3D;

namespace PKForge.App.Pokemon3D;

/// <summary>The Android view behind <see cref="Pokemon3DView"/>: a transparent TextureView that owns a
/// <see cref="Pokemon3DRenderer"/> for as long as its surface exists.</summary>
internal sealed class Pokemon3DNativeView : TextureView, TextureView.ISurfaceTextureListener
{
    private Pokemon3DRenderer _renderer;
    private GlbModel _model;
    private bool _paused;

    public Pokemon3DNativeView(Context context) : base(context)
    {
        SetOpaque(false); // the Pokémon is drawn over the home screen, so the empty area must stay see-through
        SurfaceTextureListener = this;
    }

    /// <summary>Raised when the model cannot be shown.</summary>
    public event Action Failed;

    public void SetModel(GlbModel model) { _model = model; _renderer?.SetModel(model); }

    public void SetPaused(bool paused) { _paused = paused; _renderer?.SetPaused(paused); }

    public void React() => _renderer?.Tap();

    /// <summary>Stops drawing and frees the GPU resources. Safe to call more than once.</summary>
    public void Release()
    {
        SurfaceTextureListener = null;
        StopRenderer();
    }

    private void StopRenderer()
    {
        var renderer = _renderer;
        _renderer = null;
        if (renderer is null) return;
        renderer.Failed -= OnRendererFailed;
        renderer.Stop();
    }

    private void OnRendererFailed() => Failed?.Invoke();

    public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height)
    {
        StopRenderer();
        var renderer = new Pokemon3DRenderer(surface, width, height);
        renderer.Failed += OnRendererFailed;
        renderer.SetPaused(_paused);
        renderer.SetModel(_model);
        _renderer = renderer;
        renderer.Start();
    }

    public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height) => _renderer?.Resize(width, height);

    public bool OnSurfaceTextureDestroyed(SurfaceTexture surface)
    {
        StopRenderer();
        return true; // the surface may be released now: the render thread has ended
    }

    public void OnSurfaceTextureUpdated(SurfaceTexture surface) { }

    /// <summary>No drawing while the app is in the background or the screen is off.</summary>
    protected override void OnWindowVisibilityChanged([GeneratedEnum] ViewStates visibility)
    {
        base.OnWindowVisibilityChanged(visibility);
        _renderer?.SetPaused(_paused || visibility != ViewStates.Visible);
    }
}
