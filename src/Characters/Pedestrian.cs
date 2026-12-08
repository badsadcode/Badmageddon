using Badmageddon.Core;
using Badmageddon.Gore;
using Godot;

namespace Badmageddon.Characters;

/// <summary>
/// A town resident (or dog). Deliberately dumb:
///  - Idle: stands at home (walks back there after a scare).
///  - Patrol: walks between home and home + PatrolOffset.
///  - Panic: runs away from the last mayhem for a few seconds.
///  - Knocked: tumbles around, gets back up when it stops rolling.
///  - Dead: stays a tumbling prop, still leaks when thrown around.
///
/// Physically a RigidBody3D with rotation locked while upright. "Ragdoll" is just
/// unlocking rotation. Proper skeletal ragdolls arrive with BadCharacters models.
///
/// Scene contract: children "Visual", "Visual/Body", "Visual/Head" (MeshInstance3D),
/// visual faces +Z.
/// </summary>
[GlobalClass]
public partial class Pedestrian : RigidBody3D, IImpactSource
{
    public enum State { Idle, Patrol, Panic, Knocked, Dead }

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

    public State CurrentState { get; private set; }
    public Vector3 PreStepVelocity { get; private set; }
    public bool IsDead => CurrentState == State.Dead;

    Node3D _visual;
    MeshInstance3D _head;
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
        _head = GetNode<MeshInstance3D>("Visual/Head");
        GetNode<MeshInstance3D>("Visual/Body").MaterialOverride = Paint(ShirtColor);
        _head.MaterialOverride = Paint(SkinColor);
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
                break;

            case State.Knocked:
                _desired = Vector3.Zero;
                _knockedFor += delta;
                if (!_held && _knockedFor > 3.0 && LinearVelocity.Length() < 0.6f) StandUp();
                break;

            case State.Dead:
                _desired = Vector3.Zero;
                break;
        }

        FaceDesired((float)delta);
    }

    public override void _IntegrateForces(PhysicsDirectBodyState3D state)
    {
        PreStepVelocity = state.LinearVelocity;

        if (_standUpRequested)
        {
            _standUpRequested = false;
            state.Transform = new Transform3D(Basis.Identity, state.Transform.Origin + Vector3.Up * 0.4f);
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

        if (!wasAlive) return;
        if (Health <= 0) Die(direction, damage);
        else if (damage >= KnockDamage) Knock();
    }

    /// <summary>Called by the player when picked up / let go.</summary>
    public void SetHeld(bool held)
    {
        _held = held;
        if (held && CurrentState != State.Dead) Knock();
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

        TakeHit(damage, point, spray);
    }

    void Knock()
    {
        if (IsDead) return;
        CurrentState = State.Knocked;
        _knockedFor = 0;
        LockRotation = false;
        ApplyTorqueImpulse(RandomHorizontal() * 20f);
    }

    void StandUp()
    {
        LockRotation = true;
        _standUpRequested = true;
        CurrentState = State.Panic;
        _panicLeft = 3.0;
    }

    void Die(Vector3 direction, float damage)
    {
        CurrentState = State.Dead;
        LockRotation = false;
        GoreSystem.Burst(GlobalPosition + Vector3.Up * 0.8f, direction, 2.2f);

        if (damage >= HeadPopDamage && _head.Visible)
        {
            var headAt = _head.GlobalPosition;
            _head.Visible = false;
            GoreSystem.Burst(headAt, Vector3.Up + direction.Normalized() * 0.5f, 3f);
        }

        ApplyTorqueImpulse(RandomHorizontal() * 30f);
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

    static Vector3 RandomHorizontal() =>
        Vector3.Right.Rotated(Vector3.Up, GD.Randf() * Mathf.Tau);

    static StandardMaterial3D Paint(Color c) => new() { AlbedoColor = c, Roughness = 0.75f };
}
