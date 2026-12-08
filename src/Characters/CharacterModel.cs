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
        ["Idle", "Walk", "Run", "Sprint", "WalkOld", "WalkScared", "IdleScared", "SitIdle", "Talk", "Fall",
         "PistolAim", "PistolReady", "PistolReadyWalk", "PistolRun", "PistolSprint",
         "RifleAim", "RifleReady", "RifleReadyWalk", "RifleRun", "RifleSprint"];

    const string WeaponSocketName = "Socket_RightHand_Weapon";

    const string HeadBone = "Head";
    const float HiddenScale = 0.001f;

    readonly AnimationPlayer _anim;
    readonly Skeleton3D _skeleton;
    readonly int _headBone = -1;
    string _current;

    public bool HeadHidden { get; private set; }

    /// <summary>BadCharacters' oriented weapon mount in the right fist (grip origin, +Z muzzle).</summary>
    public Node3D WeaponSocket { get; private set; }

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
        WeaponSocket = root.FindChild(WeaponSocketName, true, false) as Node3D;
        SetLooping();
    }

    void SetLooping()
    {
        if (_anim == null) return;
        foreach (var name in _anim.GetAnimationList())
            if (Looping.Contains(name))
                _anim.GetAnimation(name).LoopMode = Animation.LoopModeEnum.Linear;
    }

    /// <summary>Copies clips from another export of the SAME character (same seed, so the same
    /// skeleton and node paths) into this model. BadCharacters bakes weapon clips around the one
    /// weapon a character holds, so the pistol set and the rifle set come from separate exports.</summary>
    public void AddClipsFrom(PackedScene other)
    {
        if (_anim == null || other == null) return;
        var donor = other.Instantiate();
        var donorAnim = donor.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>().FirstOrDefault();
        if (donorAnim != null)
        {
            var library = _anim.GetAnimationLibrary("");
            foreach (var name in donorAnim.GetAnimationList())
                if (!_anim.HasAnimation(name))
                    library.AddAnimation(name, donorAnim.GetAnimation(name));
        }
        donor.Free();
        SetLooping();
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
