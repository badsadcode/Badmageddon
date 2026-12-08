using Badmageddon.Gore;
using Godot;

namespace Badmageddon.Characters;

/// <summary>
/// Third-person chibi menace. Walk, jump, grab anything in the "grabbable" group,
/// throw it, kick things. G = debug hitscan ("smite") to test gore anywhere.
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
    const uint SmiteMask = 0b111;

    Node3D _visual;
    CharacterModel _model;
    double _actionFor; // > 0 while a one-shot clip (kick, throw) plays
    Node3D _pivot;
    SpringArm3D _arm;
    Camera3D _camera;
    float _gravity;

    RigidBody3D _held;
    Vector3 _heldAnchor; // local point on the held body that we carry it by

    public override void _Ready()
    {
        _visual = GetNode<Node3D>("Visual");
        _model = CharacterModel.Attach(_visual, Model);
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
            if (_held != null) Drop();
            else TryGrab();
        }
        if (Input.IsActionJustPressed("throw") && _held != null) Throw();
        if (Input.IsActionJustPressed("kick")) Kick();
        if (Input.IsActionJustPressed("smite")) Smite();
    }

    public override void _Process(double delta)
    {
        _actionFor -= delta;
        if (_model == null || _actionFor > 0) return;

        var flat = new Vector3(Velocity.X, 0, Velocity.Z).Length();
        if (!IsOnFloor()) _model.Play(Velocity.Y > 0 ? "Jump" : "Fall");
        else if (flat < 0.3f) _model.Play("Idle");
        else if (flat < WalkSpeed * 0.6f) _model.Play("Walk");
        else if (flat < WalkSpeed + 0.5f) _model.Play("Run");
        else _model.Play("Sprint");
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

        var face = _held != null ? AimFlat() : wish;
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
            if (c.GetCollider() is RigidBody3D rb && rb != _held)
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
            float d = rb.ToGlobal(AnchorOf(rb)).DistanceTo(probe);
            if (d < bestDistance) { best = rb; bestDistance = d; }
        }

        if (best == null) return;
        _held = best;
        _heldAnchor = AnchorOf(best);
        AddCollisionExceptionWith(best);
        if (best is Pedestrian p) p.SetHeld(true);
    }

    void UpdateHeld()
    {
        if (_held == null) return;
        if (!IsInstanceValid(_held)) { _held = null; return; }

        var target = GlobalPosition + Vector3.Up * 1.2f + AimFlat() * 1.3f;
        var to = target - _held.ToGlobal(_heldAnchor);
        if (to.Length() > 3f) { Drop(); return; }

        _held.LinearVelocity = to * 15f;
        _held.AngularVelocity *= 0.8f;
    }

    void Throw()
    {
        var body = _held;
        Drop();
        var aim = -_camera.GlobalBasis.Z;
        body.LinearVelocity = (aim + Vector3.Up * 0.1f).Normalized() * ThrowSpeed;
        body.AngularVelocity = new Vector3(GD.Randf() - 0.5f, GD.Randf() - 0.5f, GD.Randf() - 0.5f) * 10f;
        PlayAction("Punch");
    }

    void Drop()
    {
        var body = _held;
        _held = null;
        if (body == null || !IsInstanceValid(body)) return;
        if (body is Pedestrian p) p.SetHeld(false);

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
            if (node is not RigidBody3D rb || rb == _held) continue;
            var anchor = rb.ToGlobal(AnchorOf(rb));
            if (anchor.DistanceTo(probe) > KickRange) continue;

            if (rb is Pedestrian p) p.TakeHit(KickDamage, anchor, dir); // knocks first, so the shove sticks
            rb.LinearVelocity += dir * KickSpeed;
        }
        _visual.Rotation = new Vector3(0, Mathf.Atan2(forward.X, forward.Z), 0);
        PlayAction("KickRightMid");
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
        if (hit["collider"].AsGodotObject() is Pedestrian p) p.TakeHit(200f, at, forward);
        else GoreSystem.Burst(at, hit["normal"].AsVector3(), 1.5f);
    }

    // -------------------------------------------------------------- helpers

    Vector3 AimFlat() => -_pivot.GlobalBasis.Z;

    static Vector3 AnchorOf(RigidBody3D rb) =>
        rb.GetNodeOrNull<CollisionShape3D>("Collision")?.Position ?? Vector3.Zero;
}
