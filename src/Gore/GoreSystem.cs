using System.Collections.Generic;
using Godot;

namespace Badmageddon.Gore;

/// <summary>
/// Autoload "Gore". Call <see cref="Burst"/> from anywhere, including physics callbacks.
///
/// A burst is two things:
///  1. A juicy cloud of little red cubes (one-shot GPU particles that land and settle
///     thanks to the GPUParticlesCollisionHeightField3D in the level).
///  2. Spatter: a handful of raycasts from the burst point; every hit gets a blood Decal,
///     placed after a short delay so it lands roughly when the cubes would.
///
/// Requests are queued and handled in _PhysicsProcess, because raycasting while the
/// physics space is flushing body_entered signals is not allowed.
/// </summary>
public partial class GoreSystem : Node
{
    public static GoreSystem Instance { get; private set; }

    [Export] public int MaxDecals { get; set; } = 400;
    [Export] public int MaxActiveBursts { get; set; } = 32;

    const uint SpatterMask = 0b011;   // world + props (not characters)
    const float CubeSize = 0.07f;
    const float DropletSpeed = 10f;   // used only to time decal arrival

    readonly record struct Request(Vector3 Position, Vector3 Direction, float Intensity);

    readonly Queue<Request> _pending = new();
    readonly Queue<Decal> _decals = new();
    ParticleProcessMaterial _processTemplate;
    BoxMesh _cube;
    Texture2D[] _splats;
    int _activeBursts;

    /// <param name="intensity">~0.3 = scratch, 1 = solid hit, 3 = head pop.</param>
    public static void Burst(Vector3 position, Vector3 direction, float intensity = 1f)
        => Instance?._pending.Enqueue(new Request(position, direction, intensity));

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
    }

    public override void _Ready()
    {
        _processTemplate = BuildProcessMaterial();
        _cube = BuildCube();
        _splats = SplatTextures.Generate(count: 4, size: 128, seed: 1337);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_pending.Count == 0) return;

        if (GetTree().CurrentScene is not Node3D scene)
        {
            _pending.Clear();
            return;
        }

        var space = scene.GetWorld3D().DirectSpaceState;
        while (_pending.TryDequeue(out var r))
        {
            SpawnCloud(scene, r);
            SpawnSpatter(scene, space, r);
        }
    }

    // ---------------------------------------------------------------- cloud

    void SpawnCloud(Node3D scene, Request r)
    {
        if (_activeBursts >= MaxActiveBursts) return;

        var dir = SafeNormal(r.Direction);
        var mat = (ParticleProcessMaterial)_processTemplate.Duplicate();
        mat.Direction = (dir + Vector3.Up * 0.5f).Normalized();
        float punch = Mathf.Sqrt(r.Intensity);
        mat.InitialVelocityMin = 2.0f * punch;
        mat.InitialVelocityMax = 7.5f * punch;

        var particles = new GpuParticles3D
        {
            Amount = Mathf.Clamp((int)(70 * r.Intensity), 16, 400),
            Lifetime = 2.5,
            OneShot = true,
            Explosiveness = 0.92f,
            Randomness = 0.5f,
            ProcessMaterial = mat,
            DrawPass1 = _cube,
            CollisionBaseSize = CubeSize,
            VisibilityAabb = new Aabb(new Vector3(-10, -10, -10), new Vector3(20, 20, 20)),
        };

        scene.AddChild(particles);
        particles.GlobalPosition = r.Position;
        particles.Emitting = true;

        _activeBursts++;
        particles.TreeExiting += () => _activeBursts--;
        particles.Finished += particles.QueueFree;
    }

    // -------------------------------------------------------------- spatter

    void SpawnSpatter(Node3D scene, PhysicsDirectSpaceState3D space, Request r)
    {
        var dir = SafeNormal(r.Direction);
        int rays = Mathf.Clamp((int)(5 + 8 * r.Intensity), 4, 30);
        float reach = 2.5f + 2.5f * r.Intensity;

        for (int i = 0; i < rays; i++)
        {
            var rayDir = (dir * 0.8f + RandomUnit() + Vector3.Down * 0.6f).Normalized();
            var query = PhysicsRayQueryParameters3D.Create(r.Position, r.Position + rayDir * reach, SpatterMask);
            var hit = space.IntersectRay(query);
            if (hit.Count == 0) continue;

            var at = hit["position"].AsVector3();
            var normal = hit["normal"].AsVector3();
            // Blood on a chair should leave with the chair.
            Node3D parent = hit["collider"].AsGodotObject() is RigidBody3D body ? body : scene;
            float size = (float)GD.RandRange(0.35, 1.0) * Mathf.Sqrt(r.Intensity);
            double delay = at.DistanceTo(r.Position) / DropletSpeed;

            GetTree().CreateTimer(delay).Timeout += () =>
            {
                if (IsInstanceValid(parent)) PlaceDecal(parent, at, normal, size);
            };
        }
    }

    void PlaceDecal(Node3D parent, Vector3 at, Vector3 normal, float size)
    {
        var decal = new Decal
        {
            TextureAlbedo = _splats[GD.RandRange(0, _splats.Length - 1)],
            Size = new Vector3(size, 0.5f, size),
            Modulate = new Color(1, 1, 1, (float)GD.RandRange(0.75, 1.0)),
            UpperFade = 0.3f,
            LowerFade = 0.3f,
            DistanceFadeEnabled = true,
            DistanceFadeBegin = 45f,
            DistanceFadeLength = 10f,
        };
        parent.AddChild(decal);
        // Decals project along their local -Y, so +Y points out of the surface.
        decal.GlobalTransform = new Transform3D(OrientToNormal(normal, GD.Randf() * Mathf.Tau), at);

        _decals.Enqueue(decal);
        while (_decals.Count > MaxDecals)
        {
            var old = _decals.Dequeue();
            if (IsInstanceValid(old)) old.QueueFree();
        }
    }

    // ------------------------------------------------------------- builders

    static ParticleProcessMaterial BuildProcessMaterial()
    {
        var blood = new Gradient
        {
            Offsets = [0f, 1f],
            Colors = [new Color(0.35f, 0.0f, 0.02f), new Color(0.95f, 0.05f, 0.08f)],
        };

        var shrink = new Curve();
        shrink.AddPoint(new Vector2(0f, 1f));
        shrink.AddPoint(new Vector2(0.75f, 1f));
        shrink.AddPoint(new Vector2(1f, 0f));

        return new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.12f,
            Spread = 45f,
            Gravity = new Vector3(0, -16f, 0),
            DampingMin = 0.5f,
            DampingMax = 2f,
            ScaleMin = 0.5f,
            ScaleMax = 1.6f,
            ScaleCurve = new CurveTexture { Curve = shrink },
            ColorInitialRamp = new GradientTexture1D { Gradient = blood },
            CollisionMode = ParticleProcessMaterial.CollisionModeEnum.Rigid,
            CollisionFriction = 0.9f,
            CollisionBounce = 0.05f,
            CollisionUseScale = true,
        };
    }

    static BoxMesh BuildCube() => new()
    {
        Size = Vector3.One * CubeSize,
        Material = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            Roughness = 0.25f,   // wet highlights = juicy
        },
    };

    // -------------------------------------------------------------- helpers

    static Vector3 SafeNormal(Vector3 v) => v.LengthSquared() > 1e-6f ? v.Normalized() : Vector3.Up;

    static Vector3 RandomUnit()
    {
        var v = new Vector3(GD.Randf() * 2 - 1, GD.Randf() * 2 - 1, GD.Randf() * 2 - 1);
        return SafeNormal(v);
    }

    static Basis OrientToNormal(Vector3 normal, float spin)
    {
        var y = normal.Normalized();
        var helper = Mathf.Abs(y.Y) < 0.99f ? Vector3.Up : Vector3.Right;
        var x = helper.Cross(y).Normalized();
        var z = x.Cross(y);
        return new Basis(y, spin) * new Basis(x, y, z);
    }
}
