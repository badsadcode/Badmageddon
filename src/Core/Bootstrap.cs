using Godot;

namespace Badmageddon.Core;

/// <summary>
/// Autoload. Registers default input actions in code so project.godot stays readable.
/// An action already defined in Project Settings wins: we only add missing ones.
/// Also owns global debug keys (R = reload the street).
/// </summary>
public partial class Bootstrap : Node
{
    public override void _EnterTree()
    {
        BindKey("move_forward", Key.W);
        BindKey("move_back", Key.S);
        BindKey("move_left", Key.A);
        BindKey("move_right", Key.D);
        BindKey("jump", Key.Space);
        BindKey("sprint", Key.Shift);
        BindKey("grab", Key.E);
        BindKey("kick", Key.F);
        BindKey("smite", Key.G);          // debug: hitscan gore at the crosshair
        BindKey("restart", Key.R);
        BindKey("toggle_mouse", Key.Escape);
        BindMouse("throw", MouseButton.Left);

        if (SmokeTest.Requested) AddChild(new SmokeTest());
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e.IsActionPressed("restart"))
            GetTree().ReloadCurrentScene();
    }

    static void BindKey(string action, Key key)
    {
        if (InputMap.HasAction(action)) return;
        InputMap.AddAction(action);
        InputMap.ActionAddEvent(action, new InputEventKey { PhysicalKeycode = key });
    }

    static void BindMouse(string action, MouseButton button)
    {
        if (InputMap.HasAction(action)) return;
        InputMap.AddAction(action);
        InputMap.ActionAddEvent(action, new InputEventMouseButton { ButtonIndex = button });
    }
}
