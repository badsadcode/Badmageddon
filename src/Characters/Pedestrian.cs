using Badmageddon.Core;
using Badmageddon.Gore;
using Godot;

namespace Badmageddon.Characters;

/// <summary>
/// A town resident (or dog). Deliberately dumb:
///  - Idle: stands at home (walks back there after a scare).
///  - Patrol: walks between home and home + PatrolOffset.
///  - Panic: runs away from the last mayhem for a few seconds.
///  - Knocked: ragdoll, gets back up (from back or front) once it comes to rest.
///  - Dead: ragdoll for good, still leaks when thrown around.
///
/// Upright, it's a RigidBody3D capsule with rotation locked. With a BadCharacters model it goes
/// limp as a real skeletal <see cref="Ragdoll"/>: the capsule freezes and stops colliding, and
/// impacts are read from sudden velocity changes of the ragdoll's bones. Without a model
/// (placeholder, dog) "ragdoll" is the capsule tumbling with rotation unlocked.
///
/// Scene contract: child "Visual" (faces +Z). Either set <see cref="Model"/> to a generated
/// BadCharacters GLB (animated), or leave it empty and keep the placeholder
/// "Visual/Body" + "Visual/Head" meshes, tinted with ShirtColor / SkinColor.
/// </summary>
[GlobalClass]
public partial class Pedestrian : RigidBody3D, IImpactSource
{
    public enum State { Idle, Patrol, Panic, Knocked, Dead }

    /// Generated BadCharacters model. Empty = placeholder capsule.
    [Export] public PackedScene Model { get; set; }
    /// Clip used when standing around ("Idle", "Talk"...).
    [Export] public string IdleClip { get; set; } = "Idle";
    /// Clip used when walking ("Walk", "WalkOld"...).
    [Export] public string WalkClip { get; set; } = "Walk";
    [Export] public Color ShirtColor { get; set; } = new(0.35f, 0.55f, 0.9f);
    [Export] public Color SkinColor { get; set; } = new(1f, 0.8f, 0.66f);
    [Export] public Vector3 PatrolOffset { get; set; }
    [Export] public float FacingDegrees { get; set; }
    [Export] public float WalkSpeed { get; set; } = 1.4f;
    [Export] public float RunSpeed { get; set; } = 4.5f;
    [Export] public float Health { get; set; } = 100f;

    const float ImpactThreshold = 5f;    // relative m/s before anything hurts
    const float ImpactDamageScale = 1.2f;
    const float WallMass = 80f;          // static things hit like this, and mass caps here
    const float KnockDamage = 15f;
    const float HeadPopDamage = 70f;
    const float PanicRadius = 14f;
    const double HitCooldown = 0.15;
    const float RagdollImpactThreshold = 6f; // sudden m/s change of a bone before it hurts
    const float RagdollDamageScale = 8f;
    const uint CharacterLayer = 0b0100;
    const uint CharacterMask = 0b0111;

    public State CurrentState { get; private set; }
    public Vector3 PreStepVelocity { get; private set; }
    public bool IsDead => CurrentState == State.Dead;
    public bool IsRagdoll => _ragdoll?.Active == true;

    /// <summary>Where to grab / kick this person: the ragdoll's chest, or the capsule's middle.</summary>
    public Vector3 GrabPoint => IsRagdoll ? _ragdoll.Center : ToGlobal(new Vector3(0, 0.675f, 0));

    /// <summary>The physics body to steer when carrying this person.</summary>
    public PhysicsBody3D HoldBody => IsRagdoll ? _ragdoll.Core : this;

    Node3D _visual;
    CharacterModel _model;   // null = placeholder
    Ragdoll _ragdoll;        // null = placeholder (capsule tumbles instead)
    Vector3 _standUpAt;
    MeshInstance3D _head;    // placeholder only
    double _gettingUpFor;    // > 0 while the get-up clip plays
    Vector3 _home;
    bool _headingOut;
    Vector3 _desired;
    Vector3 _threat;
    double _panicLeft;
    double _knockedFor;
    double _hitCooldown;
    bool _held;
    bool _standUpRequested;

    State DefaultState => PatrolOffset == Vector3.Zero ? State.Idle : State.Patrol;

    public override void _Ready()
    {
        _visual = GetNode<Node3D>("Visual");
        _model = CharacterModel.Attach(_visual, Model);
        if (_model == null)
        {
            _head = GetNode<MeshInstance3D>("Visual/Head");
            GetNode<MeshInstance3D>("Visual/Body").MaterialOverride = Paint(ShirtColor);
            _head.MaterialOverride = Paint(SkinColor);
        }
        _ragdoll = _model?.BuildRagdoll(Mass);
        _visual.Rotation = new Vector3(0, Mathf.DegToRad(FacingDegrees), 0);

        _home = GlobalPosition;
        CurrentState = DefaultState;
        LockRotation = true;
        ContactMonitor = true;
        MaxContactsReported = 4;

        BodyEntered += OnBodyEntered;
        GameEvents.Mayhem += OnMayhem;
    }

    public override void _ExitTree() => GameEvents.Mayhem -= OnMayhem;

    public override void _PhysicsProcess(double delta)
    {
        _hitCooldown -= delta;
        _gettingUpFor -= delta;

        switch (CurrentState)
        {
            case State.Idle:
                _desired = Seek(_home, WalkSpeed, arriveRadius: 0.4f);
                break;

            case State.Patrol:
                var target = _headingOut ? _home + PatrolOffset : _home;
                if (Flat(target - GlobalPosition).Length() < 0.4f) _headingOut = !_headingOut;
                _desired = Seek(target, WalkSpeed, arriveRadius: 0f);
                break;

            case State.Panic:
                _panicLeft -= delta;
                var away = Flat(GlobalPosition - _threat);
                if (away.LengthSquared() < 0.01f) away = Vector3.Right;
                _desired = away.Normalized() * RunSpeed;
                if (_panicLeft <= 0) CurrentState = DefaultState;
                if (_gettingUpFor > 0) _desired = Vector3.Zero;
                break;

            case State.Knocked:
                _desired = Vector3.Zero;
                _knockedFor += delta;
                if (!_held && _knockedFor > 2.5 && RestingSpeed() < 0.5f) StandUp();
                break;

            case State.Dead:
                _desired = Vector3.Zero;
                break;
        }

        if (IsRagdoll) SenseRagdollImpacts();

        FaceDesired((float)delta);
        Animate();
    }

    public override void _Process(double delta) => _model?.KeepHeadHidden();

    void Animate()
    {
        if (_model == null) return;
        switch (CurrentState)
        {
            case State.Knocked:
            case State.Dead:
                if (_ragdoll == null) _model.Play(IsDead ? "DeathBackward" : "HitTorsoFront");
                break; // with a ragdoll, physics is the animation
            default:
                if (_gettingUpFor > 0) break;
                float speed = _desired.Length();
                if (speed < 0.1f) _model.Play(CurrentState == State.Panic && _model.Has("IdleScared") ? "IdleScared" : IdleClip);
                else if (CurrentState == State.Panic) _model.Play("Run");
                else _model.Play(WalkClip);
                break;
        }
    }

    public override void _IntegrateForces(PhysicsDirectBodyState3D state)
    {
        PreStepVelocity = state.LinearVelocity;

        if (_standUpRequested)
        {
            _standUpRequested = false;
            state.Transform = new Transform3D(Basis.Identity, _standUpAt);
            state.LinearVelocity = Vector3.Zero;
            state.AngularVelocity = Vector3.Zero;
        }

        if (CurrentState is State.Idle or State.Patrol or State.Panic)
            state.LinearVelocity = new Vector3(_desired.X, state.LinearVelocity.Y, _desired.Z);
    }

    // ---------------------------------------------------------------- damage

    public void TakeHit(float damage, Vector3 point, Vector3 direction)
    {
        _hitCooldown = HitCooldown;
        bool wasAlive = !IsDead;
        Health -= damage;

        GoreSystem.Burst(point, direction, Mathf.Clamp(damage / 50f, 0.3f, 2f));
        GameEvents.RaiseMayhem(point, PanicRadius);

        // Big hits shove the body: a crate to the face should send you somewhere.
        var push = SafeNormal(direction) * Mathf.Clamp(damage * 0.08f, 1f, 8f);
        if (!wasAlive) { _ragdoll?.AddVelocity(push * 0.5f); return; }
        if (Health <= 0) Die(direction, damage, push);
        else if (damage >= KnockDamage) Knock(push);
    }

    /// <summary>Called by the player when picked up / let go.</summary>
    public void SetHeld(bool held)
    {
        _held = held;
        if (held && CurrentState != State.Dead) Knock(Vector3.Zero);
        if (held) _knockedFor = 0;
    }

    /// <summary>Adds velocity to the whole body (kicks).</summary>
    public void Shove(Vector3 velocity)
    {
        if (IsRagdoll) _ragdoll.AddVelocity(velocity);
        else LinearVelocity += velocity;
    }

    /// <summary>Sets the whole body's velocity (throws).</summary>
    public void Fling(Vector3 velocity)
    {
        if (IsRagdoll) _ragdoll.SetVelocity(velocity);
        else LinearVelocity = velocity;
    }

    /// <summary>The pedestrian a collider belongs to: the capsule itself or one of its ragdoll bones.</summary>
    public static Pedestrian FromCollider(Node collider)
    {
        for (var n = collider; n != null; n = n.GetParent())
            if (n is Pedestrian p) return p;
        return null;
    }

    void OnBodyEntered(Node body)
    {
        if (_hitCooldown > 0) return;

        Vector3 otherVelocity;
        float otherMass;
        switch (body)
        {
            case IImpactSource source:
                otherVelocity = source.PreStepVelocity;
                otherMass = Mathf.Min(source.Mass, WallMass);
                break;
            case CharacterBody3D:
                return; // the player hurts you on purpose (kick), not by bumping
            default:
                otherVelocity = Vector3.Zero; // walls, ground, CSG
                otherMass = WallMass;
                break;
        }

        var relative = PreStepVelocity - otherVelocity;
        float speed = relative.Length();
        if (speed < ImpactThreshold) return;

        float damage = (speed - ImpactThreshold) * Mathf.Sqrt(otherMass) * ImpactDamageScale;
        // Spray in the direction of whoever was moving faster.
        var spray = otherVelocity.LengthSquared() > PreStepVelocity.LengthSquared() ? otherVelocity : PreStepVelocity;
        var point = body is Node3D n && body is not StaticBody3D
            ? (GlobalPosition + Vector3.Up * 0.8f + n.GlobalPosition) * 0.5f
            : GlobalPosition + Vector3.Up * 0.6f;

        // Going limp adds and removes physics bodies: not allowed mid-flush, so defer.
        Callable.From(() => TakeHit(damage, point, spray)).CallDeferred();
    }

    // ------------------------------------------------------------- ragdolling

    void Knock(Vector3 push)
    {
        if (IsDead) return;
        CurrentState = State.Knocked;
        _knockedFor = 0;
        GoLimp(push, torque: 20f);
    }

    void GoLimp(Vector3 push, float torque)
    {
        if (_ragdoll == null)
        {
            LockRotation = false;
            LinearVelocity += push;
            ApplyTorqueImpulse(RandomHorizontal() * torque);
            return;
        }
        if (_ragdoll.Active) { _ragdoll.AddVelocity(push); return; }

        _model.Pause();
        Freeze = true;
        CollisionLayer = 0;
        CollisionMask = 0;
        _ragdoll.Start(PreStepVelocity + push);
    }

    /// While limp, impacts come from bones suddenly changing speed (wall, floor, flying chair).
    void SenseRagdollImpacts()
    {
        var (deltaV, bone, before) = _ragdoll.SampleImpact();
        if (bone == null || deltaV < RagdollImpactThreshold || _hitCooldown > 0) return;
        TakeHit((deltaV - RagdollImpactThreshold) * RagdollDamageScale, bone.GlobalPosition, before);
    }

    float RestingSpeed() => _ragdoll != null ? _ragdoll.Speed : LinearVelocity.Length();

    void StandUp()
    {
        CurrentState = State.Panic;
        _panicLeft = 3.0;
        LockRotation = true;
        _standUpRequested = true;

        if (_ragdoll == null)
        {
            _standUpAt = GlobalPosition + Vector3.Up * 0.4f;
            return;
        }

        // Get up where the body ended up, facing the way the get-up clip expects.
        bool faceUp = _ragdoll.FaceUp;
        var headDir = _ragdoll.HeadDirection;
        _standUpAt = GroundBelow(_ragdoll.HipsPosition);
        _ragdoll.Stop();
        Freeze = false;
        CollisionLayer = CharacterLayer;
        CollisionMask = CharacterMask;

        var facing = faceUp ? -headDir : headDir; // sit up toward the feet / push up toward the head
        _visual.Rotation = new Vector3(0, Mathf.Atan2(facing.X, facing.Z), 0);
        _gettingUpFor = _model.Play(faceUp ? "GetUpFromBack" : "GetUpFromFront", blend: 0.05f, restart: true);
    }

    Vector3 GroundBelow(Vector3 from)
    {
        var query = PhysicsRayQueryParameters3D.Create(from + Vector3.Up * 0.5f, from + Vector3.Down * 3f, 0b0011);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        return hit.Count > 0 ? hit["position"].AsVector3() + Vector3.Up * 0.02f : from;
    }

    void Die(Vector3 direction, float damage, Vector3 push)
    {
        CurrentState = State.Dead;
        GoreSystem.Burst(GlobalPosition + Vector3.Up * 0.8f, direction, 2.2f);
        GoLimp(push, torque: 30f);
        if (damage >= HeadPopDamage) PopHead(direction);
    }

    void PopHead(Vector3 direction)
    {
        Vector3? headAt = null;
        if (_model != null && !_model.HeadHidden)
        {
            headAt = _model.HeadPosition;
            _ragdoll?.DetachHead();
            _model.HideHead();
        }
        else if (_head != null && _head.Visible)
        {
            headAt = _head.GlobalPosition;
            _head.Visible = false;
        }
        if (headAt is Vector3 at) GoreSystem.Burst(at, Vector3.Up + direction.Normalized() * 0.5f, 3f);
    }

    void OnMayhem(Vector3 position, float radius)
    {
        if (CurrentState is State.Knocked or State.Dead) return;
        if (position.DistanceTo(GlobalPosition) > radius) return;
        _threat = position;
        _panicLeft = GD.RandRange(4.0, 7.0);
        CurrentState = State.Panic;
    }

    // --------------------------------------------------------------- helpers

    Vector3 Seek(Vector3 target, float speed, float arriveRadius)
    {
        var to = Flat(target - GlobalPosition);
        return to.Length() <= Mathf.Max(arriveRadius, 0.05f) ? Vector3.Zero : to.Normalized() * speed;
    }

    void FaceDesired(float delta)
    {
        if (_desired.LengthSquared() < 0.04f) return;
        float yaw = Mathf.Atan2(_desired.X, _desired.Z);
        float current = _visual.Rotation.Y;
        _visual.Rotation = new Vector3(0, Mathf.LerpAngle(current, yaw, 1f - Mathf.Exp(-10f * delta)), 0);
    }

    static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);

    static Vector3 SafeNormal(Vector3 v) => v.LengthSquared() > 1e-6f ? v.Normalized() : Vector3.Up;

    static Vector3 RandomHorizontal() =>
        Vector3.Right.Rotated(Vector3.Up, GD.Randf() * Mathf.Tau);

    static StandardMaterial3D Paint(Color c) => new() { AlbedoColor = c, Roughness = 0.75f };
}
