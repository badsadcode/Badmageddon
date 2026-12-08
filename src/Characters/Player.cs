using Badmageddon.Core;
using Badmageddon.Gore;
using Badmageddon.Props;
using Godot;

namespace Badmageddon.Characters;

/// <summary>
/// Third-person chibi menace. Walk, jump, grab anything in the "grabbable" group,
/// throw it, kick things. Pick up a <see cref="Gun"/> with E: LMB fires it, and once it's empty
/// LMB throws it. G = debug hitscan ("smite") to test gore anywhere.
///
/// Scene contract: "Visual" (faces +Z), "CameraPivot/SpringArm/Camera".
/// Set <see cref="Model"/> to a generated BadCharacters GLB to replace the placeholder.
/// The body itself never rotates; only Visual and CameraPivot do.
/// </summary>
[GlobalClass]
public partial class Player : CharacterBody3D
{
    /// Generated BadCharacters model. Empty = placeholder capsule.
    [Export] public PackedScene Model { get; set; }
    /// More exports of the same character whose clips get merged in (the pistol and rifle sets).
    [Export] public Godot.Collections.Array<PackedScene> ExtraClips { get; set; } = [];
    [Export] public float WalkSpeed { get; set; } = 5f;
    [Export] public float SprintSpeed { get; set; } = 9f;
    [Export] public float JumpVelocity { get; set; } = 6f;
    [Export] public float MouseSensitivity { get; set; } = 0.0025f;
    [Export] public float GrabRange { get; set; } = 1.8f;
    [Export] public float ThrowSpeed { get; set; } = 20f;
    [Export] public float KickRange { get; set; } = 1.6f;
    [Export] public float KickSpeed { get; set; } = 9f;
    [Export] public float KickDamage { get; set; } = 30f;
    [Export] public float PushStrength { get; set; } = 2f;

    const string GrabbableGroup = "grabbable";
    const uint SmiteMask = 0b1111; // world, props, characters, ragdolls

    Node3D _visual;
    CharacterModel _model;
    double _actionFor; // > 0 while a one-shot clip (kick, throw) plays
    Node3D _pivot;
    SpringArm3D _arm;
    Camera3D _camera;
    float _gravity;

    RigidBody3D _heldProp;     // holding a prop...
    Pedestrian _heldPerson;    // ...or a person (steered by their HoldBody: capsule or ragdoll chest)
    Vector3 _heldAnchor;       // local point on the held body that we carry it by

    Gun _gun;                  // in the right hand, separate from whatever else we carry
    double _aimFor;            // > 0 shortly after a shot: hold the aim pose
    Node3D _placeholderHand;   // where a gun sits without a model

    bool Holding => _heldProp != null || _heldPerson != null;
    PhysicsBody3D HeldBody => _heldPerson?.HoldBody ?? (PhysicsBody3D)_heldProp;

    public override void _Ready()
    {
        _visual = GetNode<Node3D>("Visual");
        _model = CharacterModel.Attach(_visual, Model);
        foreach (var clips in ExtraClips) _model?.AddClipsFrom(clips);
        _pivot = GetNode<Node3D>("CameraPivot");
        _arm = GetNode<SpringArm3D>("CameraPivot/SpringArm");
        _camera = GetNode<Camera3D>("CameraPivot/SpringArm/Camera");

        _arm.AddExcludedObject(GetRid());
        _arm.Rotation = new Vector3(-0.3f, 0, 0);
        var aim = AimFlat(); // start facing where the camera looks, not at the camera
        _visual.Rotation = new Vector3(0, Mathf.Atan2(aim.X, aim.Z), 0);
        _gravity = ProjectSettings.GetSetting("physics/3d/default_gravity").AsSingle();
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e.IsActionPressed("toggle_mouse"))
        {
            Input.MouseMode = Input.MouseMode == Input.MouseModeEnum.Captured
                ? Input.MouseModeEnum.Visible
                : Input.MouseModeEnum.Captured;
            return;
        }

        if (Input.MouseMode != Input.MouseModeEnum.Captured) return;

        if (e is InputEventMouseMotion motion)
        {
            _pivot.RotateY(-motion.Relative.X * MouseSensitivity);
            var r = _arm.Rotation;
            r.X = Mathf.Clamp(r.X - motion.Relative.Y * MouseSensitivity, -1.2f, 0.5f);
            _arm.Rotation = r;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        Move(dt);
        UpdateHeld();

        if (Input.MouseMode != Input.MouseModeEnum.Captured) return;

        if (Input.IsActionJustPressed("grab"))
        {
            if (_gun != null) DropGun(throwIt: false);
            else if (Holding) Drop();
            else TryGrab();
        }
        if (_gun != null) HandleGun();
        else if (Input.IsActionJustPressed("throw") && Holding) Throw();
        if (Input.IsActionJustPressed("kick")) Kick();
        if (Input.IsActionJustPressed("smite")) Smite();
    }

    public override void _Process(double delta)
    {
        _actionFor -= delta;
        _aimFor -= delta;
        if (_model == null || _actionFor > 0) return;

        var flat = new Vector3(Velocity.X, 0, Velocity.Z).Length();
        if (!IsOnFloor()) { _model.Play(Velocity.Y > 0 ? "Jump" : "Fall"); return; }

        // Armed: the Pistol* / Rifle* versions of the same moves.
        string armed = _gun == null ? "" : _gun.Hold == Gun.HoldStyle.Pistol ? "Pistol" : "Rifle";
        if (flat < 0.3f) PlayArmed(armed, _aimFor > 0 ? "Aim" : "Ready", "Idle");
        else if (flat < WalkSpeed * 0.6f) PlayArmed(armed, "ReadyWalk", "Walk");
        else if (flat < WalkSpeed + 0.5f) PlayArmed(armed, "Run", "Run");
        else PlayArmed(armed, "Sprint", "Sprint");
    }

    void PlayArmed(string armed, string armedClip, string plainClip)
    {
        if (armed != "" && _model.Has(armed + armedClip)) _model.Play(armed + armedClip);
        else _model.Play(plainClip);
    }

    void PlayAction(string clip, float speed = 1.6f)
    {
        if (_model == null) return;
        _actionFor = _model.Play(clip, blend: 0.05f, speed: speed, restart: true) / speed;
    }

    // -------------------------------------------------------------- movement

    void Move(float dt)
    {
        var v = Velocity;
        if (!IsOnFloor()) v.Y -= _gravity * dt;
        else if (Input.IsActionJustPressed("jump")) v.Y = JumpVelocity;

        var input = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
        var wish = _pivot.GlobalBasis * new Vector3(input.X, 0, input.Y);
        wish.Y = 0;
        if (wish.LengthSquared() > 1e-4f) wish = wish.Normalized() * Mathf.Min(input.Length(), 1f);

        float speed = Input.IsActionPressed("sprint") ? SprintSpeed : WalkSpeed;
        float blend = 1f - Mathf.Exp(-(IsOnFloor() ? 12f : 3f) * dt);
        v.X = Mathf.Lerp(v.X, wish.X * speed, blend);
        v.Z = Mathf.Lerp(v.Z, wish.Z * speed, blend);

        Velocity = v;
        MoveAndSlide();
        PushBodies();

        var face = Holding || _gun != null ? AimFlat() : wish;
        if (face.LengthSquared() > 1e-3f)
        {
            float yaw = Mathf.Atan2(face.X, face.Z);
            _visual.Rotation = new Vector3(0, Mathf.LerpAngle(_visual.Rotation.Y, yaw, 1f - Mathf.Exp(-12f * dt)), 0);
        }
    }

    /// CharacterBody3D doesn't shove rigid bodies by itself. Goat energy requires shoving.
    void PushBodies()
    {
        for (int i = 0; i < GetSlideCollisionCount(); i++)
        {
            var c = GetSlideCollision(i);
            if (c.GetCollider() is RigidBody3D rb && rb != _heldProp && rb != _heldPerson)
                rb.ApplyImpulse(-c.GetNormal() * PushStrength, c.GetPosition() - rb.GlobalPosition);
        }
    }

    // ------------------------------------------------------------ grab/throw

    void TryGrab()
    {
        var probe = GlobalPosition + Vector3.Up * 0.8f + AimFlat() * 1.0f;
        RigidBody3D best = null;
        float bestDistance = GrabRange;

        foreach (var node in GetTree().GetNodesInGroup(GrabbableGroup))
        {
            if (node is not RigidBody3D rb) continue;
            float d = PointOf(rb).DistanceTo(probe);
            if (d < bestDistance) { best = rb; bestDistance = d; }
        }

        if (best is Gun gun)
        {
            EquipGun(gun);
            return;
        }
        if (best is Pedestrian person)
        {
            person.SetHeld(true); // goes limp: from here on we steer the ragdoll's chest
            _heldPerson = person;
            _heldAnchor = Vector3.Zero;
        }
        else if (best != null)
        {
            _heldProp = best;
            _heldAnchor = AnchorOf(best);
        }
        else return;

        AddCollisionExceptionWith(HeldBody);
    }

    void UpdateHeld()
    {
        if (!Holding) return;
        var body = HeldBody;
        if (!IsInstanceValid(body)) { _heldProp = null; _heldPerson = null; return; }

        var target = GlobalPosition + Vector3.Up * 1.2f + AimFlat() * 1.3f;
        var to = target - body.ToGlobal(_heldAnchor);
        if (to.Length() > 3f) { Drop(); return; }

        SetVelocity(body, to * 15f);
    }

    void Throw()
    {
        var prop = _heldProp;
        var person = _heldPerson;
        Drop();
        var velocity = (-_camera.GlobalBasis.Z + Vector3.Up * 0.1f).Normalized() * ThrowSpeed;
        if (person != null) person.Fling(velocity);
        else
        {
            prop.LinearVelocity = velocity;
            prop.AngularVelocity = new Vector3(GD.Randf() - 0.5f, GD.Randf() - 0.5f, GD.Randf() - 0.5f) * 10f;
        }
        PlayAction("Punch");
    }

    void Drop()
    {
        var body = HeldBody;
        _heldPerson?.SetHeld(false);
        _heldProp = null;
        _heldPerson = null;
        if (body == null || !IsInstanceValid(body)) return;

        // Let it clear us before it can collide with us again.
        GetTree().CreateTimer(0.3).Timeout += () =>
        {
            if (IsInstanceValid(body)) RemoveCollisionExceptionWith(body);
        };
    }

    // ----------------------------------------------------------------- kick

    void Kick()
    {
        var forward = AimFlat();
        var dir = (forward + Vector3.Up * 0.35f).Normalized();
        var probe = GlobalPosition + Vector3.Up * 0.6f + forward * 0.9f;

        foreach (var node in GetTree().GetNodesInGroup(GrabbableGroup))
        {
            if (node is not RigidBody3D rb || rb == _heldProp || rb == _heldPerson) continue;
            var at = PointOf(rb);
            if (at.DistanceTo(probe) > KickRange) continue;

            if (rb is Pedestrian p)
            {
                p.TakeHit(KickDamage, at, dir); // knocks first, so the shove lands on the ragdoll
                p.Shove(dir * KickSpeed);
            }
            else rb.LinearVelocity += dir * KickSpeed;
        }
        _visual.Rotation = new Vector3(0, Mathf.Atan2(forward.X, forward.Z), 0);
        PlayAction("KickRightMid");
    }

    // ------------------------------------------------------------------ guns

    public Gun Gun => _gun;

    /// <summary>Puts a gun in the right hand (also used by the smoke test).</summary>
    public void EquipGun(Gun gun)
    {
        _gun = gun;
        gun.Equip(_model?.WeaponSocket ?? PlaceholderHand());
        GameEvents.RaiseAmmoChanged(gun.DisplayName, gun.Ammo);
    }

    void HandleGun()
    {
        bool pressed = Input.IsActionJustPressed("throw");
        if (_gun.Empty)
        {
            if (pressed) DropGun(throwIt: true); // no reloads: it's a brick now
            return;
        }
        if (pressed || (_gun.Automatic && Input.IsActionPressed("throw"))) Shoot();
    }

    void Shoot()
    {
        // Bullets leave the muzzle but go where the crosshair points.
        var from = _camera.GlobalPosition;
        var forward = -_camera.GlobalBasis.Z;
        var query = PhysicsRayQueryParameters3D.Create(from, from + forward * _gun.Range, 0b1111, [GetRid()]);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        ShootAt(hit.Count > 0 ? hit["position"].AsVector3() : from + forward * _gun.Range);
    }

    /// <summary>Fires the held gun at a world point, turning to face it. False if unarmed, empty or cycling.</summary>
    public bool ShootAt(Vector3 target)
    {
        if (_gun == null || !_gun.FireAt(target, [GetRid()])) return false;
        _aimFor = 1.0;
        var aim = target - GlobalPosition;
        aim.Y = 0;
        if (aim.LengthSquared() > 1e-4f) _visual.Rotation = new Vector3(0, Mathf.Atan2(aim.X, aim.Z), 0);
        GameEvents.RaiseAmmoChanged(_gun.DisplayName, _gun.Ammo);
        return true;
    }

    void DropGun(bool throwIt)
    {
        var gun = _gun;
        _gun = null;
        gun.Unequip(GetTree().CurrentScene);
        AddCollisionExceptionWith(gun);
        GetTree().CreateTimer(0.3).Timeout += () =>
        {
            if (IsInstanceValid(gun)) RemoveCollisionExceptionWith(gun);
        };

        if (throwIt)
        {
            gun.LinearVelocity = (-_camera.GlobalBasis.Z + Vector3.Up * 0.1f).Normalized() * ThrowSpeed;
            gun.AngularVelocity = new Vector3(GD.Randf() - 0.5f, GD.Randf() - 0.5f, GD.Randf() - 0.5f) * 15f;
            PlayAction("Punch");
        }
        else gun.LinearVelocity = Velocity + AimFlat();
        GameEvents.RaiseAmmoChanged(null, 0);
    }

    Node3D PlaceholderHand()
    {
        if (_placeholderHand != null) return _placeholderHand;
        _placeholderHand = new Node3D { Name = "GunHand", Position = new Vector3(-0.25f, 0.75f, 0.3f) };
        _visual.AddChild(_placeholderHand);
        return _placeholderHand;
    }

    // ---------------------------------------------------------------- debug

    void Smite()
    {
        var from = _camera.GlobalPosition;
        var forward = -_camera.GlobalBasis.Z;
        var query = PhysicsRayQueryParameters3D.Create(from, from + forward * 60f, SmiteMask, [GetRid()]);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return;

        var at = hit["position"].AsVector3();
        var person = hit["collider"].AsGodotObject() is Node n ? Pedestrian.FromCollider(n) : null;
        if (person != null) person.TakeHit(200f, at, forward);
        else GoreSystem.Burst(at, hit["normal"].AsVector3(), 1.5f);
    }

    // -------------------------------------------------------------- helpers

    Vector3 AimFlat() => -_pivot.GlobalBasis.Z;

    static Vector3 AnchorOf(RigidBody3D rb) =>
        rb.GetNodeOrNull<CollisionShape3D>("Collision")?.Position ?? Vector3.Zero;

    /// Where a grabbable thing is: a person's grab point (ragdoll aware), else the prop's main shape.
    static Vector3 PointOf(RigidBody3D rb) => rb is Pedestrian p ? p.GrabPoint : rb.ToGlobal(AnchorOf(rb));

    static void SetVelocity(PhysicsBody3D body, Vector3 velocity)
    {
        switch (body)
        {
            case RigidBody3D rb:
                rb.LinearVelocity = velocity;
                rb.AngularVelocity *= 0.8f;
                break;
            case PhysicalBone3D bone:
                bone.LinearVelocity = velocity;
                bone.AngularVelocity *= 0.8f;
                break;
        }
    }
}
