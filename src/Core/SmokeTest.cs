using System.Linq;
using Badmageddon.Characters;
using Godot;

namespace Badmageddon.Core;

/// <summary>
/// Headless sanity check. Run:
///   Godot --headless --path . -- --smoke
/// Drops a crate on the pedestrian nearest the camera and smites the second nearest
/// (200 damage: death + head pop), waits, reports what happened, quits.
/// Exit code 0 = both got hurt, the second died, blood landed. 1 = the town is suspiciously safe.
/// </summary>
public partial class SmokeTest : Node
{
    public static bool Requested => OS.GetCmdlineUserArgs().Contains("--smoke");

    double _t;
    bool _thrown;
    Pedestrian _victim;
    Pedestrian _smitten;

    public override void _PhysicsProcess(double delta)
    {
        _t += delta;
        var scene = GetTree().CurrentScene;
        if (scene == null) return;

        if (!_thrown && _t > 1.0)
        {
            _thrown = true;
            var peds = scene.FindChildren("*", "", true, false).OfType<Pedestrian>().ToList();
            var camera = GetViewport().GetCamera3D();
            var origin = camera?.GlobalPosition ?? Vector3.Zero;
            var nearest = peds.OrderBy(p => p.GlobalPosition.DistanceTo(origin)).ToList();
            _victim = nearest[0];
            _smitten = nearest[1];
            GD.Print($"[smoke] {peds.Count} pedestrians. Throwing a crate at {_victim.Name}, smiting {_smitten.Name}.");
            _smitten.TakeHit(200f, _smitten.GlobalPosition + Vector3.Up, Vector3.Forward);

            var crate = GD.Load<PackedScene>("res://scenes/props/crate.tscn").Instantiate<RigidBody3D>();
            scene.AddChild(crate);
            // From above and slightly to the side: ground-level throws get blocked by map clutter.
            var from = _victim.GlobalPosition + new Vector3(-1.5f, 3f, 0);
            crate.GlobalPosition = from;
            crate.LinearVelocity = (_victim.GlobalPosition + Vector3.Up * 0.8f - from).Normalized() * 22f;
        }

        if (_thrown && _t > 5.0)
        {
            int decals = scene.FindChildren("*", "", true, false).OfType<Decal>().Count();
            int clouds = scene.FindChildren("*", "", true, false).OfType<GpuParticles3D>().Count();
            GD.Print($"[smoke] victim state={_victim.CurrentState} health={_victim.Health:0.0} | smitten state={_smitten.CurrentState} | decals={decals} activeClouds={clouds}");
            var skeleton = _smitten.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>().FirstOrDefault();
            int head = skeleton?.FindBone("Head") ?? -1;
            bool headless = head < 0 || skeleton.GetBonePoseScale(head).X < 0.01f; // placeholder or popped
            GD.Print($"[smoke] smitten head popped={headless} ragdoll={_smitten.IsRagdoll} | victim ragdoll={_victim.IsRagdoll}");
            bool ok = _victim.Health < 100f && _smitten.IsDead && headless && decals > 0;
            GD.Print(ok ? "[smoke] PASS" : "[smoke] FAIL");
            GetTree().Quit(ok ? 0 : 1);
        }
    }
}
