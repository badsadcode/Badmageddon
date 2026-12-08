using Godot;

namespace Badmageddon.Core;

/// <summary>
/// A physics body that remembers its velocity from BEFORE the last physics step.
/// body_entered fires after the solver has already resolved the collision, so the
/// body's current velocity is useless for "how hard did that chair hit me?".
/// </summary>
public interface IImpactSource
{
    Vector3 PreStepVelocity { get; }
    float Mass { get; }
}
