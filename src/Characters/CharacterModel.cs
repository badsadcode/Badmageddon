using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Badmageddon.Characters;

/// <summary>
/// A generated BadCharacters model (GLB scene) living under a character's "Visual" node.
///
/// BadCharacters contract (its docs/RIG.md): metres, faces +Z, origin between the feet,
/// Unity humanoid bone names ("Head", "Hips"...), clips in place.
/// glTF has no loop flag, so looping clips are listed here.
/// </summary>
public sealed class CharacterModel
{
    static readonly HashSet<string> Looping =
        ["Idle", "Walk", "Run", "Sprint", "WalkOld", "WalkScared", "IdleScared", "SitIdle", "Talk", "Fall"];

    const string HeadBone = "Head";
    const float HiddenScale = 0.001f;

    readonly AnimationPlayer _anim;
    readonly Skeleton3D _skeleton;
    readonly int _headBone = -1;
    string _current;

    public bool HeadHidden { get; private set; }

    /// <summary>Replaces everything under <paramref name="visual"/> (placeholder meshes) with the model.
    /// Returns null when no model is set, so callers keep their placeholder.</summary>
    public static CharacterModel Attach(Node3D visual, PackedScene model)
    {
        if (model == null) return null;
        foreach (var child in visual.GetChildren())
        {
            visual.RemoveChild(child);
            child.QueueFree();
        }
        var instance = model.Instantiate<Node3D>();
        visual.AddChild(instance);
        return new CharacterModel(instance);
    }

    CharacterModel(Node root)
    {
        _anim = root.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>().FirstOrDefault();
        _skeleton = root.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>().FirstOrDefault();
        if (_skeleton != null) _headBone = _skeleton.FindBone(HeadBone);

        if (_anim == null) return;
        foreach (var name in _anim.GetAnimationList())
            if (Looping.Contains(name))
                _anim.GetAnimation(name).LoopMode = Animation.LoopModeEnum.Linear;
    }

    public bool Has(string clip) => _anim != null && _anim.HasAnimation(clip);

    /// <summary>Builds a ragdoll on this model's skeleton (null if it isn't a humanoid rig).</summary>
    public Ragdoll BuildRagdoll(float totalMass) => _skeleton == null ? null : Ragdoll.Build(_skeleton, totalMass);

    /// <summary>Freeze the current clip (the ragdoll drives the body meanwhile).</summary>
    public void Pause()
    {
        _anim?.Pause();
        _current = null;
    }

    /// <summary>Plays a clip unless it's already playing (or <paramref name="restart"/>).
    /// One-shot clips hold their last frame. Returns the clip length in seconds (0 if missing).</summary>
    public float Play(string clip, float blend = 0.2f, float speed = 1f, bool restart = false)
    {
        if (!Has(clip)) return 0f;
        if (clip != _current || restart)
        {
            _current = clip;
            _anim.Play(clip, blend, speed);
        }
        return (float)_anim.GetAnimation(clip).Length;
    }

    /// <summary>Global position of the head bone (falls back to null if the rig has none).</summary>
    public Vector3? HeadPosition =>
        _headBone < 0 ? null : _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(_headBone).Origin);

    /// <summary>Head pop: squash the head bone to nothing. Call <see cref="KeepHeadHidden"/>
    /// every frame afterwards in case a clip animates the head's scale.</summary>
    public void HideHead()
    {
        if (_headBone < 0) return;
        HeadHidden = true;
        KeepHeadHidden();
    }

    public void KeepHeadHidden()
    {
        if (HeadHidden) _skeleton.SetBonePoseScale(_headBone, Vector3.One * HiddenScale);
    }
}
