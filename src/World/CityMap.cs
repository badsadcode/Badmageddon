using System.Linq;
using Godot;

namespace Badmageddon.World;

/// <summary>
/// Makes an imported blockout GLB playable:
///  - hides nodes that shouldn't exist during play (e.g. the mall's removable roof),
///  - gives every visible mesh a static trimesh collider on the world layer.
///
/// Meant for blockout / test maps straight out of Spark. A real level should get
/// hand-made (simpler) collision instead of trimesh-everything.
/// </summary>
[GlobalClass]
public partial class CityMap : Node3D
{
    /// Node names hidden at load (and given no collision).
    [Export] public string[] HiddenNodes { get; set; } = ["07 Removable Roof"];

    /// Meshes whose name contains any of these get no collision (flat decals, foliage...).
    [Export] public string[] NoCollisionNameParts { get; set; } = ["Center Lines", "Joints", "Road Patch"];

    const uint WorldLayer = 1;

    public override void _Ready()
    {
        foreach (var name in HiddenNodes)
        {
            if (FindChild(name, true, false) is Node3D hidden) hidden.Visible = false;
            else GD.PushWarning($"CityMap: node '{name}' not found, nothing hidden.");
        }

        ulong start = Time.GetTicksMsec();
        int count = 0;
        foreach (var mesh in FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (!mesh.IsVisibleInTree() || mesh.Mesh == null) continue;
            if (NoCollisionNameParts.Any(part => mesh.Name.ToString().Contains(part))) continue;

            var body = new StaticBody3D { CollisionLayer = WorldLayer, CollisionMask = 0 };
            body.AddChild(new CollisionShape3D { Shape = mesh.Mesh.CreateTrimeshShape() });
            mesh.AddChild(body);
            count++;
        }
        GD.Print($"CityMap: {count} trimesh colliders in {Time.GetTicksMsec() - start} ms.");
    }
}
