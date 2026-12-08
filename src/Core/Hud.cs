using Godot;

namespace Badmageddon.Core;

/// <summary>HUD: shows the held gun and its remaining ammo (hidden when unarmed).</summary>
public partial class Hud : CanvasLayer
{
    Label _ammo;

    public override void _Ready()
    {
        _ammo = GetNode<Label>("Ammo");
        _ammo.Visible = false;
        GameEvents.AmmoChanged += OnAmmoChanged;
    }

    public override void _ExitTree() => GameEvents.AmmoChanged -= OnAmmoChanged;

    void OnAmmoChanged(string gun, int ammo)
    {
        _ammo.Visible = gun != null;
        if (gun != null) _ammo.Text = ammo > 0 ? $"{gun}  {ammo}" : $"{gun}  EMPTY: throw it!";
    }
}
