using System;
using Godot;

namespace Badmageddon.Core;

/// <summary>
/// Tiny global event bus. Keep it tiny.
/// Subscribers that are Nodes MUST unsubscribe in _ExitTree.
/// </summary>
public static class GameEvents
{
    /// <summary>Something horrible happened at (position). Anyone within radius should care.</summary>
    public static event Action<Vector3, float> Mayhem;

    public static void RaiseMayhem(Vector3 position, float radius) => Mayhem?.Invoke(position, radius);

    /// <summary>The player's gun (name, ammo left) changed. Name null = unarmed.</summary>
    public static event Action<string, int> AmmoChanged;

    public static void RaiseAmmoChanged(string gun, int ammo) => AmmoChanged?.Invoke(gun, ammo);
}
