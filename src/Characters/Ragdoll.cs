using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Badmageddon.Characters;

/// <summary>
/// A ragdoll built at runtime on a BadCharacters skeleton (Unity humanoid bone names,
/// identity rest rotations, T-pose; see BadCharacters docs/RIG.md).
///
/// Ten simulated bones: Hips, Chest, Head, upper/lower arms, upper/lower legs. Everything
/// else (spine segments, neck, hands, feet) rides along with its parent's pose.
/// Shapes are sized from the skeleton itself, so any style/height works; the head is a
/// sphere sized from the mesh top (chibi heads are big).
///
/// While not simulating, the bones have no collision: the owner's capsule does that job.
/// </summary>
public sealed class Ragdoll
{
    const uint RagdollLayer = 1u << 3;            // layer 4 "ragdolls"
    const uint RagdollMask = 0b0001 | 0b0010 | RagdollLayer; // world, props, other ragdolls

    enum Joint { Ball, Hinge }

    /// bone, the bone its shape reaches toward, share of total mass, joint
    static readonly (string Bone, string Toward, float Mass, Joint Joint)[] Layout =
    [
        ("Hips", "Chest", 0.20f, Joint.Ball),
        ("Chest", "Neck", 0.22f, Joint.Ball),
        ("Head", null, 0.16f, Joint.Ball),
        ("LeftUpperArm", "LeftLowerArm", 0.04f, Joint.Ball),
        ("LeftLowerArm", "LeftHand", 0.03f, Joint.Hinge),
        ("RightUpperArm", "RightLowerArm", 0.04f, Joint.Ball),
        ("RightLowerArm", "RightHand", 0.03f, Joint.Hinge),
        ("LeftUpperLeg", "LeftLowerLeg", 0.08f, Joint.Ball),
        ("LeftLowerLeg", "LeftFoot", 0.06f, Joint.Hinge),
        ("RightUpperLeg", "RightLowerLeg", 0.08f, Joint.Ball),
        ("RightLowerLeg", "RightFoot", 0.06f, Joint.Hinge),
    ];

    readonly Skeleton3D _skeleton;
    readonly PhysicalBoneSimulator3D _simulator;
    readonly List<PhysicalBone3D> _bones = [];
    readonly Dictionary<PhysicalBone3D, Vector3> _lastVelocity = [];
    int _settleFrames;

    public bool Active { get; private set; }

    /// <summary>The body to hold and steer the whole ragdoll by.</summary>
    public PhysicalBone3D Core { get; }

    public PhysicalBone3D HeadBone { get; private set; }

    public Vector3 Center => Core.GlobalPosition;

    public Vector3 HipsPosition => _bones[0].GlobalPosition;

    /// <summary>Fastest bone speed, m/s. Near zero = it has come to rest.</summary>
    public float Speed => _bones.Max(b => b.LinearVelocity.Length());

    /// <summary>Returns null if the skeleton lacks the humanoid bones we need.</summary>
    public static Ragdoll Build(Skeleton3D skeleton, float totalMass)
    {
        if (Layout.Any(l => skeleton.FindBone(l.Bone) < 0)) return null;
        return new Ragdoll(skeleton, totalMass);
    }

    Ragdoll(Skeleton3D skeleton, float totalMass)
    {
        _skeleton = skeleton;
        _simulator = new PhysicalBoneSimulator3D { Name = "Ragdoll" };
        skeleton.AddChild(_simulator);

        float meshTop = skeleton.FindChildren("*", "MeshInstance3D", true, false)
            .OfType<MeshInstance3D>()
            .Select(m => m.GetAabb().End.Y)
            .DefaultIfEmpty(0f).Max();
        // Torso radius from hip width: leg sockets sit at the torso's edge.
        float hipHalfWidth = Mathf.Abs(RestPosition("LeftUpperLeg").X);
        float torsoRadius = Mathf.Max(hipHalfWidth + 0.04f, 0.08f);

        foreach (var (bone, toward, massShare, joint) in Layout)
        {
            var pb = bone == "Head"
                ? HeadPart(bone, meshTop)
                : LimbPart(bone, toward, bone is "Hips" or "Chest" ? torsoRadius : 0f);
            pb.Name = bone;
            pb.Mass = Mathf.Max(totalMass * massShare, 0.5f);
            pb.Friction = 0.8f;
            pb.LinearDamp = 0.1f;
            pb.AngularDamp = 1.5f;
            pb.CollisionLayer = 0;
            pb.CollisionMask = 0;
            if (bone == "Hips") pb.JointType = PhysicalBone3D.JointTypeEnum.None; // root of the chain
            else ConfigureJoint(pb, joint);
            _simulator.AddChild(pb);
            _bones.Add(pb);
            if (bone == "Head") HeadBone = pb;
        }

        Core = _bones.First(b => b.Name == "Chest");

        // Chibi proportions overlap a lot (big head on short shoulders): no self-collision.
        foreach (var a in _bones)
        foreach (var b in _bones)
            if (a != b) a.AddCollisionExceptionWith(b);
    }

    /// <summary>Go limp, keeping the current animated pose, moving at <paramref name="velocity"/>.</summary>
    public void Start(Vector3 velocity)
    {
        if (Active) return;
        Active = true;
        foreach (var b in _bones)
        {
            b.CollisionLayer = RagdollLayer;
            b.CollisionMask = RagdollMask;
        }
        _simulator.PhysicalBonesStartSimulation();
        foreach (var b in _bones) b.LinearVelocity = velocity;
        _lastVelocity.Clear();
        _settleFrames = 3;
    }

    public void Stop()
    {
        if (!Active) return;
        Active = false;
        _simulator.PhysicalBonesStopSimulation();
        foreach (var b in _bones)
        {
            b.CollisionLayer = 0;
            b.CollisionMask = 0;
        }
    }

    public void AddVelocity(Vector3 velocity)
    {
        foreach (var b in _bones) b.LinearVelocity += velocity;
    }

    public void SetVelocity(Vector3 velocity)
    {
        foreach (var b in _bones) b.LinearVelocity = velocity;
    }

    /// <summary>Call every physics frame while active. Reports the hardest sudden change of
    /// velocity on any bone this frame: that's an impact (wall, floor, flying chair).</summary>
    public (float DeltaV, PhysicalBone3D Bone, Vector3 Before) SampleImpact()
    {
        (float, PhysicalBone3D, Vector3) worst = (0f, null, Vector3.Zero);
        foreach (var b in _bones)
        {
            if (!GodotObject.IsInstanceValid(b)) continue;
            var v = b.LinearVelocity;
            if (_lastVelocity.TryGetValue(b, out var before) && _settleFrames <= 0)
            {
                float dv = (v - before).Length();
                if (dv > worst.Item1) worst = (dv, b, before);
            }
            _lastVelocity[b] = v;
        }
        _settleFrames--;
        return worst;
    }

    /// <summary>Head pop: the head stops being simulated (and collided) so it can be
    /// squashed by pose scale like any other bone.</summary>
    public void DetachHead()
    {
        if (HeadBone == null) return;
        _bones.Remove(HeadBone);
        _lastVelocity.Remove(HeadBone);
        HeadBone.QueueFree();
        HeadBone = null;
    }

    /// <summary>Lying on its back (chest facing the sky)?</summary>
    public bool FaceUp => Core.GlobalBasis.Z.Y > 0f;

    /// <summary>Horizontal direction from hips to head while lying down.</summary>
    public Vector3 HeadDirection
    {
        get
        {
            var hips = _bones[0].GlobalPosition;
            var up = Core.GlobalPosition - hips;
            up.Y = 0;
            return up.LengthSquared() > 1e-4f ? up.Normalized() : Vector3.Forward;
        }
    }

    // ---------------------------------------------------------------- parts

    Vector3 RestPosition(string bone) => _skeleton.GetBoneGlobalRest(_skeleton.FindBone(bone)).Origin;

    /// Capsule from the bone toward its child, like Godot's "Create Physical Skeleton".
    PhysicalBone3D LimbPart(string bone, string toward, float radiusOverride)
    {
        var from = RestPosition(bone);
        var span = RestPosition(toward) - from;
        float length = span.Length();
        if (toward.EndsWith("Hand")) length *= 1.35f; // mitten hands: reach a bit past the wrist
        float radius = radiusOverride > 0f ? radiusOverride : Mathf.Clamp(length * 0.35f, 0.035f, 0.08f);

        var up = Mathf.Abs(span.Normalized().Dot(Vector3.Up)) > 0.99f ? Vector3.Back : Vector3.Up;
        var basis = Basis.LookingAt(span, up); // -Z runs along the bone
        var pb = new PhysicalBone3D
        {
            BodyOffset = new Transform3D(basis, basis * new Vector3(0, 0, -length * 0.5f)),
            JointOffset = new Transform3D(Basis.Identity, new Vector3(0, 0, length * 0.5f)),
        };
        pb.Set("bone_name", bone); // not a typed C# property in 4.7
        pb.AddChild(new CollisionShape3D
        {
            // Capsules stand along Y; lay this one along the body's Z.
            Transform = new Transform3D(new Basis(Vector3.Right, Mathf.Pi / 2f), Vector3.Zero),
            Shape = new CapsuleShape3D { Radius = radius, Height = Mathf.Max(length + radius, radius * 2f) },
        });
        return pb;
    }

    /// Sphere from the head bone up to the top of the mesh.
    PhysicalBone3D HeadPart(string bone, float meshTop)
    {
        var at = RestPosition(bone);
        float radius = Mathf.Clamp((meshTop - at.Y) * 0.5f, 0.08f, 0.3f);
        var pb = new PhysicalBone3D
        {
            BodyOffset = new Transform3D(Basis.Identity, new Vector3(0, radius, 0)),
            JointOffset = new Transform3D(Basis.Identity, new Vector3(0, -radius, 0)),
        };
        pb.Set("bone_name", bone);
        pb.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = radius } });
        return pb;
    }

    static void ConfigureJoint(PhysicalBone3D pb, Joint joint)
    {
        pb.JointType = PhysicalBone3D.JointTypeEnum.Cone;
        // Hinges are faked as tight cones: no axis bookkeeping, still reads as a knee/elbow.
        pb.Set("joint_constraints/swing_span", joint == Joint.Hinge ? 70f : 55f);
        pb.Set("joint_constraints/twist_span", joint == Joint.Hinge ? 10f : 30f);
    }
}
