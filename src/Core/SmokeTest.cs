using System.Linq;
using Badmageddon.Characters;
using Godot;

namespace Badmageddon.Core;

/// <summary>
/// Headless sanity check. Run:
///   Godot --headless --path . -- --smoke
/// Flings a crate at the nearest pedestrian, waits, reports what happened, quits.
/// Exit code 0 = someone got hurt and blood landed somewhere. 1 = the town is suspiciously safe.
/// </summary>
public partial class SmokeTest : Node
{
    public static bool Requested => OS.GetCmdlineUserArgs().Contains("--smoke");

    double _t;
    bool _thrown;
    Pedestrian _victim;

    public override void _PhysicsProcess(double delta)
    {
        _t += delta;
        var scene = GetTree().CurrentScene;
        if (scene == null) return;

        if (!_thrown && _t > 1.0)
        {
            _thrown = true;
            var peds = scene.FindChildren("*", "", true, false).OfType<Pedestrian>().ToList();
            var crate = scene.FindChild("CrateA", true, false) as RigidBody3D;
            _victim = peds.OrderBy(p => p.GlobalPosition.DistanceTo(crate.GlobalPosition)).First();
            GD.Print($"[smoke] {peds.Count} pedestrians. Throwing CrateA at {_victim.Name}.");

            var from = _victim.GlobalPosition + new Vector3(-3, 1, 0);
            crate.GlobalPosition = from;
            crate.LinearVelocity = (_victim.GlobalPosition + Vector3.Up * 0.8f - from).Normalized() * 22f;
        }

        if (_thrown && _t > 4.0)
        {
            int decals = scene.FindChildren("*", "", true, false).OfType<Decal>().Count();
            int clouds = scene.FindChildren("*", "", true, false).OfType<GpuParticles3D>().Count();
            GD.Print($"[smoke] victim state={_victim.CurrentState} health={_victim.Health:0} decals={decals} activeClouds={clouds}");
            bool ok = _victim.Health < 100f && decals > 0;
            GD.Print(ok ? "[smoke] PASS" : "[smoke] FAIL");
            GetTree().Quit(ok ? 0 : 1);
        }
    }
}
