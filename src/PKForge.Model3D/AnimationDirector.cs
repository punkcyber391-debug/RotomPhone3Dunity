namespace PKForge.Model3D;

/// <summary>Decides which clip plays when: a short arrival, a calm loop, an occasional idle variation, and a
/// reaction when the Pokémon is tapped. Pure logic, driven by <see cref="Update"/> with the frame time.</summary>
public sealed class AnimationDirector
{
    public const string Arrive = "land01", IdleA = "waitA01", IdleB = "waitB01", Hurt = "damageS01";
    private static readonly string[] Reactions = ["tokusyu01", "buturi01"];

    private readonly ModelAnimator _animator;
    private readonly Random _random;
    private float _idleFor, _nextVariation;
    private int _reaction;

    public AnimationDirector(ModelAnimator animator, Random? random = null)
    {
        _animator = animator;
        _random = random ?? new Random();
    }

    /// <summary>True while a one-shot clip (arrival, reaction or variation) is playing.</summary>
    public bool Busy { get; private set; }

    /// <summary>Raised when a tap starts a reaction clip, with its name.</summary>
    public event Action<string>? Reacted;

    public void Start()
    {
        var arrival = _animator.Model.FindAnimation(Arrive) ?? _animator.Model.FindAnimationStartingWith("land");
        if (arrival is not null && _animator.Play(arrival.Name, loop: false, fadeSeconds: 0f)) { Busy = true; return; }
        GoIdle(fade: 0f);
    }

    /// <summary>The Pokémon was tapped: play the next reaction clip (alternating between its moves).</summary>
    public bool Tap()
    {
        var order = Reactions.Concat([Hurt]).Where(_animator.Has).ToArray();
        if (order.Length == 0) return false;
        var clip = order[_reaction++ % order.Length];
        if (!_animator.Play(clip, loop: false)) return false;
        Busy = true;
        Reacted?.Invoke(clip);
        return true;
    }

    public void Update(float dt)
    {
        _animator.Update(dt);
        if (Busy)
        {
            if (_animator.Finished) GoIdle(fade: 0.2f);
            return;
        }
        _idleFor += dt;
        if (_idleFor >= _nextVariation && _animator.Has(IdleB) && _animator.Play(IdleB, loop: false)) Busy = true;
    }

    private void GoIdle(float fade)
    {
        Busy = false;
        _idleFor = 0f;
        _nextVariation = 6f + (float)_random.NextDouble() * 8f;
        if (!_animator.Play(IdleA, loop: true, fadeSeconds: fade) && _animator.Model.Animations.Length > 0)
            _animator.Play(_animator.Model.Animations[0].Name, loop: true, fadeSeconds: fade);
    }
}
