using PKForge.Model3D;

namespace PKForge.App.Pokemon3D;

/// <summary>A see-through rectangle that shows one animated 3D Pokémon. Give it a <see cref="Model"/>; call
/// <see cref="React"/> when the Pokémon is tapped. If the model cannot be drawn, <see cref="Failed"/> is raised so the
/// screen can go back to the flat picture.</summary>
public sealed class Pokemon3DView : View
{
    /// <summary>Extra room the view needs beside and above the Pokémon's resting box, as a fraction of that box, so
    /// jumps and lunges are not cut off at the edge. The renderer keeps the resting size, so nothing shrinks.</summary>
    public const float HeadroomSide = 0.25f, HeadroomTop = 0.35f;

    private GlbModel? _model;
    private bool _paused;

    public GlbModel? Model
    {
        get => _model;
        set { _model = value; Handler?.UpdateValue(nameof(Model)); }
    }

    /// <summary>While true nothing is drawn and the last picture stays on screen (menu open, page covered).</summary>
    public bool Paused
    {
        get => _paused;
        set { _paused = value; Handler?.UpdateValue(nameof(Paused)); }
    }

    public event EventHandler? Failed;

    internal event EventHandler? ReactRequested;

    /// <summary>Plays a reaction animation (the Pokémon was tapped).</summary>
    public void React() => ReactRequested?.Invoke(this, EventArgs.Empty);

    internal void RaiseFailed() => MainThread.BeginInvokeOnMainThread(() => Failed?.Invoke(this, EventArgs.Empty));
}
