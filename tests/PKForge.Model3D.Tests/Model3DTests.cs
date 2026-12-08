using Xunit;

namespace PKForge.Model3D.Tests;

public class GlbReaderTests
{
    [Fact]
    public void Reads_nodes_skin_mesh_image_and_clips()
    {
        var model = GlbReader.Load(TestGlb.Build(["waitA01", "buturi01"]), "test");
        Assert.Equal(3, model.Nodes.Length);
        Assert.Equal(-1, model.Nodes[0].Parent); // the root has no parent
        Assert.Equal(0, model.Nodes[1].Parent);  // the child bone hangs under it
        Assert.Equal(1, model.Skins.Length);
        Assert.Equal(2, model.Skins[0].Joints.Length);
        Assert.Equal(1, model.Primitives.Length);
        Assert.Equal(4, model.Primitives[0].VertexCount);
        Assert.Equal(6, model.Primitives[0].Indices.Length);
        Assert.Equal(2, model.Animations.Length);
        Assert.Equal(1f, model.Animations[0].Duration);
        Assert.Equal("x_Body1.png", model.Materials[0].TextureName);
        Assert.Equal(4, model.Images[0].Length);
    }

    [Fact]
    public void Rejects_data_that_is_not_a_glb()
    {
        Assert.Throws<InvalidDataException>(() => GlbReader.Load(new byte[32], "bad"));
    }

    [Fact]
    public void Finds_clips_even_when_the_game_prefixed_their_names()
    {
        var model = GlbReader.Load(TestGlb.Build(["ba10_waitA01", "ba01_landA01"]), "test");
        Assert.NotNull(model.FindAnimation("waitA01"));
        Assert.NotNull(model.FindAnimationStartingWith("land"));
        Assert.Null(model.FindAnimation("down01"));
    }
}

public class ModelAnimatorTests
{
    private static (float X, float Y) FirstVertex(ModelAnimator animator)
    {
        var p = animator.Model.Primitives[0];
        var pos = new float[p.VertexCount * 3];
        var nrm = new float[p.VertexCount * 3];
        animator.Skin(p, pos, nrm);
        return (pos[0], pos[1]);
    }

    [Fact]
    public void Skinned_vertex_follows_the_turning_bone()
    {
        var animator = new ModelAnimator(GlbReader.Load(TestGlb.Build(), "test"));
        Assert.True(animator.Play("waitA01", loop: false, fadeSeconds: 0f));
        animator.Update(0.5f);
        var half = FirstVertex(animator);
        Assert.InRange(half.X, 0.70710f, 0.70712f); // 45° about Z: (1,0) -> (cos, sin)
        Assert.InRange(half.Y, 0.70710f, 0.70712f);
        animator.Update(1.0f);
        var end = FirstVertex(animator);
        Assert.InRange(end.X, -0.0001f, 0.0001f);   // 90°: (1,0) -> (0,1)
        Assert.InRange(end.Y, 0.9999f, 1.0001f);
    }

    [Fact]
    public void One_shot_clips_finish_and_looping_clips_wrap()
    {
        var animator = new ModelAnimator(GlbReader.Load(TestGlb.Build(["waitA01", "buturi01"]), "test"));
        animator.Play("buturi01", loop: false, fadeSeconds: 0f);
        Assert.False(animator.Finished);
        animator.Update(1.5f);
        Assert.True(animator.Finished);

        animator.Play("waitA01", loop: true, fadeSeconds: 0f);
        animator.Update(1.25f);
        Assert.False(animator.Finished);
        var wrapped = FirstVertex(animator); // 0.25 s into the loop = 22.5°
        Assert.InRange(wrapped.X, 0.9238f, 0.9240f);
    }

    [Fact]
    public void Unknown_clip_is_refused_and_leaves_playback_alone()
    {
        var animator = new ModelAnimator(GlbReader.Load(TestGlb.Build(), "test"));
        Assert.False(animator.Play("nope", loop: true));
        Assert.Null(animator.CurrentClip);
    }

    [Fact]
    public void Bounds_cover_the_model()
    {
        var animator = new ModelAnimator(GlbReader.Load(TestGlb.Build(), "test"));
        var (min, max) = animator.MeasureBounds(null, 1, _ => true);
        Assert.InRange(min.X, 0.999f, 1.001f);
        Assert.InRange(max.X, 1.999f, 2.001f);
        Assert.InRange(max.Y, 0.999f, 1.001f);
    }
}

public class AnimationDirectorTests
{
    private static ModelAnimator Animator() =>
        new(GlbReader.Load(TestGlb.Build(["land01", "waitA01", "waitB01", "tokusyu01", "buturi01", "damageS01"]), "test"));

    [Fact]
    public void Arrives_then_settles_into_the_idle_loop()
    {
        var animator = Animator();
        var director = new AnimationDirector(animator, new Random(1));
        director.Start();
        Assert.True(director.Busy);
        Assert.Equal("land01", animator.CurrentClip);
        director.Update(1.2f);
        Assert.False(director.Busy);
        Assert.Equal("waitA01", animator.CurrentClip);
    }

    [Fact]
    public void A_tap_plays_a_reaction_and_then_returns_to_idle()
    {
        var animator = Animator();
        var director = new AnimationDirector(animator, new Random(1));
        string? reacted = null;
        director.Reacted += name => reacted = name;
        director.Start();
        director.Update(1.2f);
        Assert.True(director.Tap());
        Assert.Equal("tokusyu01", reacted);
        Assert.True(director.Busy);
        director.Update(1.2f);
        Assert.False(director.Busy);
        Assert.Equal("waitA01", animator.CurrentClip);
        director.Tap();
        Assert.Equal("buturi01", animator.CurrentClip); // taps alternate between the Pokémon's moves
    }

    [Fact]
    public void Idle_now_and_then_plays_the_second_idle_clip()
    {
        var animator = Animator();
        var director = new AnimationDirector(animator, new Random(7));
        director.Start();
        var sawVariation = false;
        for (var i = 0; i < 400; i++)
        {
            director.Update(0.1f);
            if (animator.CurrentClip == "waitB01") sawVariation = true;
        }
        Assert.True(sawVariation);
    }

    [Fact]
    public void A_model_with_no_animations_does_not_throw()
    {
        var animator = new ModelAnimator(GlbReader.Load(TestGlb.Build([]), "test"));
        var director = new AnimationDirector(animator);
        director.Start();
        director.Update(0.1f);
        Assert.False(director.Tap());
    }
}

public class MaterialRulesTests
{
    private static PartKind Kind(string material, string image, string node)
    {
        var model = GlbReader.Load(TestGlb.Build(material: material, image: image, meshNode: node), "test");
        return MaterialRules.Classify(model, model.Primitives[0]);
    }

    [Fact] public void Body_texture_is_a_body() => Assert.Equal(PartKind.Body, Kind("Body00", "pm0005_00_Body1.png", "pm0005_00_BodySkin"));
    [Fact] public void Eye_texture_is_an_eye_layer() => Assert.Equal(PartKind.Eye, Kind("Eye", "pm0005_00_Eye1.png", "pm0005_00_BodySkin"));
    [Fact] public void Fire_material_is_a_flame() => Assert.Equal(PartKind.Flame, Kind("FireCoreA", "FireCoreCombo.png", "pm0005_00_CombinedOnExport"));
    [Fact] public void Vines_are_hidden_at_rest() => Assert.Equal(PartKind.Hidden, Kind("Eye", "pm0001_00_BodyAll1.png", "pm0001_00_LTutaSkin"));

    [Fact]
    public void Texture_name_beats_a_wrong_material_name()
    {
        // Bulbasaur: the body material is called "Eye" but its picture is the body texture.
        Assert.Equal(PartKind.Body, Kind("Eye", "pm0001_00_BodyAll1.png", "pm0001_00_BodySkin"));
    }
}

public class ModelIndexTests
{
    private const string Json = """
    { "version": 1, "models": [
      { "file": "pm0006_00.glb", "dex": 6, "form": 0, "bytes": 1, "triangles": 1, "joints": 1, "clips": ["waitA01"], "hasEyeLayer": true, "hasFlame": true, "warnings": [] },
      { "file": "pm0006_51.glb", "dex": 6, "form": 51, "bytes": 1, "triangles": 1, "joints": 1, "clips": ["waitA01"], "hasEyeLayer": true, "hasFlame": true, "warnings": [] },
      { "file": "pm0004_00.glb", "dex": 4, "form": 0, "bytes": 1, "triangles": 1, "joints": 1, "clips": [], "hasEyeLayer": false, "hasFlame": true, "warnings": ["no animations"] }
    ] }
    """;

    [Fact]
    public void Finds_the_base_model_and_the_mega_by_save_form()
    {
        var index = ModelIndex.Parse(Json);
        Assert.Equal("pm0006_00.glb", index.Find(6, 0, shiny: false)?.File);
        Assert.Equal("pm0006_51.glb", index.Find(6, 1, shiny: false)?.File);
    }

    [Fact]
    public void Shiny_unknown_form_and_motionless_models_fall_back_to_the_flat_picture()
    {
        var index = ModelIndex.Parse(Json);
        Assert.Null(index.Find(6, 0, shiny: true));   // only normal-colour textures exist
        Assert.Null(index.Find(6, 5, shiny: false));  // form number with no known file
        Assert.Null(index.Find(4, 0, shiny: false));  // exported without animations
        Assert.Null(index.Find(25, 0, shiny: false)); // not in the index at all
    }

    [Fact]
    public void An_empty_or_model_less_file_gives_an_empty_index()
    {
        Assert.Equal(0, ModelIndex.Parse("{}").Count);
        Assert.Equal(0, ModelIndex.Empty.Count);
    }
}
