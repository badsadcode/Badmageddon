using Badmageddon.Core;
using Godot;

namespace Badmageddon.Props;

/// <summary>
/// Any loose physics object: chairs, bins, cones, trucks.
/// Add the node to the "grabbable" group to let the player pick it up.
/// Convention: the main CollisionShape3D child is named "Collision";
/// the player holds the object by that shape's position.
/// </summary>
[GlobalClass]
public partial class Prop : RigidBody3D, IImpactSource
{
    public Vector3 PreStepVelocity { get; private set; }

    public override void _PhysicsProcess(double delta) => PreStepVelocity = LinearVelocity;
}
