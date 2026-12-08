using System.Linq;
using Badmageddon.Characters;
using Badmageddon.Core;
using Badmageddon.Gore;
using Godot;

namespace Badmageddon.Props;

/// <summary>
/// A BadGun weapon lying around: a normal throwable prop until someone picks it up.
///
/// Ammo is deliberately scarce and there's no reloading: when it clicks empty, the gun is just
/// a heavy object to throw at someone. Improvising stays the main event.
///
/// Scene contract: a "Model" child holding the BadGun GLB at identity. BadGun puts the origin
/// on the grip (SOCKET_Hand_Grip) with +Y up, +Z toward the muzzle, which is exactly how
/// BadCharacters' Socket_RightHand_Weapon is oriented, so equipping is a plain reparent.
/// </summary>
[GlobalClass]
public partial class Gun : Prop
{
    public enum HoldStyle { Pistol, Rifle }

    [Export] public string DisplayName { get; set; } = "Gun";
    /// Which BadCharacters clip set to hold it with (Pistol* / Rifle*).
    [Export] public HoldStyle Hold { get; set; } = HoldStyle.Pistol;
    [Export] public int Ammo { get; set; } = 8;
    [Export] public float Damage { get; set; } = 45f;
    [Export] public int Pellets { get; set; } = 1;
    [Export] public float SpreadDegrees { get; set; } = 1.5f;
    [Export] public float FireInterval { get; set; } = 0.25f;
    [Export] public bool Automatic { get; set; }
    [Export] public float Range { get; set; } = 80f;

    const uint ShotMask = 0b1111;       // world, props, characters, ragdolls
    const float GunshotPanicRadius = 25f;

    Node3D _muzzle;
    AnimationPlayer _anim;
    double _cooldown;
    uint _layer, _mask;

    public bool Equipped { get; private set; }
    public bool Empty => Ammo <= 0;

    public override void _Ready()
    {
        var model = GetNode("Model");
        _muzzle = model.FindChild("SOCKET_Muzzle", true, false) as Node3D;
        _anim = model.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>().FirstOrDefault();
        _layer = CollisionLayer;
        _mask = CollisionMask;
    }

    public override void _Process(double delta) => _cooldown -= delta;

    public Vector3 MuzzlePosition => _muzzle?.GlobalPosition ?? GlobalPosition;

    // --------------------------------------------------------------- holding

    /// <summary>Sits the gun in a hand socket (grip origin, +Z forward).</summary>
    public void Equip(Node3D socket)
    {
        Equipped = true;
        Freeze = true;
        CollisionLayer = 0;
        CollisionMask = 0;
        RemoveFromGroup("grabbable");
        Reparent(socket, keepGlobalTransform: false);
        Transform = Transform3D.Identity;
    }

    /// <summary>Back into the world as a loose prop, where it currently is.</summary>
    public void Unequip(Node world)
    {
        Equipped = false;
        Reparent(world, keepGlobalTransform: true);
        Freeze = false;
        CollisionLayer = _layer;
        CollisionMask = _mask;
        AddToGroup("grabbable");
    }

    // ---------------------------------------------------------------- firing

    public bool CanFire => !Empty && _cooldown <= 0;

    /// <summary>Fires toward <paramref name="target"/> (usually what the crosshair is on).
    /// Rays start at the muzzle. Returns false if empty or still cycling.</summary>
    public bool FireAt(Vector3 target, Godot.Collections.Array<Rid> exclude)
    {
        if (!CanFire) return false;
        Ammo--;
        _cooldown = FireInterval;

        var from = MuzzlePosition;
        var aim = (target - from).Normalized();
        if (!aim.IsFinite() || aim == Vector3.Zero) aim = GlobalBasis.Z;
        var space = GetWorld3D().DirectSpaceState;

        for (int i = 0; i < Pellets; i++)
        {
            var dir = Scatter(aim, SpreadDegrees);
            var query = PhysicsRayQueryParameters3D.Create(from, from + dir * Range, ShotMask, exclude);
            var hit = space.IntersectRay(query);
            var end = hit.Count > 0 ? hit["position"].AsVector3() : from + dir * Range;
            Effects.Tracer(this, from, end);
            if (hit.Count > 0) Impact(hit, dir);
        }

        Effects.MuzzleFlash(this, from);
        _anim?.Play("Fire");
        _anim?.Seek(0, true);
        GameEvents.RaiseMayhem(from, GunshotPanicRadius);
        return true;
    }

    void Impact(Godot.Collections.Dictionary hit, Vector3 dir)
    {
        var at = hit["position"].AsVector3();
        var collider = hit["collider"].AsGodotObject() as Node;
        var person = collider != null ? Pedestrian.FromCollider(collider) : null;

        if (person != null)
        {
            person.TakeHit(Damage, at, dir);
            person.Shove(dir * Damage * 0.04f);
        }
        else if (collider is RigidBody3D body)
            body.ApplyImpulse(dir * Damage * 0.06f, at - body.GlobalPosition);
    }

    static Vector3 Scatter(Vector3 aim, float degrees)
    {
        if (degrees <= 0f) return aim;
        float spread = Mathf.DegToRad(degrees);
        var side = aim.Cross(Mathf.Abs(aim.Y) < 0.99f ? Vector3.Up : Vector3.Right).Normalized();
        var up = side.Cross(aim);
        float angle = GD.Randf() * Mathf.Tau;
        float r = Mathf.Sqrt(GD.Randf()) * spread;
        return (aim + (side * Mathf.Cos(angle) + up * Mathf.Sin(angle)) * Mathf.Tan(r)).Normalized();
    }

    /// <summary>Cheap, throwaway shot visuals.</summary>
    static class Effects
    {
        static readonly StandardMaterial3D TracerMaterial = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1f, 0.9f, 0.55f),
        };

        public static void Tracer(Node owner, Vector3 from, Vector3 to)
        {
            var mesh = new ImmediateMesh();
            mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, TracerMaterial);
            mesh.SurfaceAddVertex(from);
            mesh.SurfaceAddVertex(to);
            mesh.SurfaceEnd();
            var line = new MeshInstance3D { Mesh = mesh, TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            SpawnBriefly(owner, line, 0.06);
        }

        public static void MuzzleFlash(Node owner, Vector3 at)
        {
            var light = new OmniLight3D { LightColor = new Color(1f, 0.75f, 0.4f), LightEnergy = 4f, OmniRange = 4f, TopLevel = true };
            SpawnBriefly(owner, light, 0.05);
            light.GlobalPosition = at;
        }

        static void SpawnBriefly(Node owner, Node3D node, double seconds)
        {
            var world = owner.GetTree().CurrentScene ?? owner;
            world.AddChild(node);
            owner.GetTree().CreateTimer(seconds).Timeout += () =>
            {
                if (GodotObject.IsInstanceValid(node)) node.QueueFree();
            };
        }
    }
}
