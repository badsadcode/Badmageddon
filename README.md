# Badmageddon

Slapstick chibi mayhem on foot. Carmageddon energy, Goat Simulator physics, a pinch of Saints Row.
A small town of staged little scenes, where everything is a weapon and an ordinary street
becomes a disaster in about four seconds.

Godot 4.7.2 (.NET) · C# · Forward+ · Jolt physics.

## Run

Open the folder in Godot 4.7.2 mono and press Play, or:

```
Godot --path .
```

Controls: WASD, Shift sprint, Space jump, E grab/drop, LMB throw, F kick,
G smite (debug gore at the crosshair), R reset street, Esc free mouse.

Smoke test (headless; exit code 0 = someone got hurt and blood landed). Add a scene path to test another map:

```
Godot --headless --path . -- --smoke
Godot --headless --path . res://scenes/maps/juniper_city.tscn -- --smoke
```

## Maps

- `scenes/maps/test_street.tscn`: default. Tiny CSG greybox street.
- `scenes/maps/juniper_city.tscn`: test/blockout map built from the Spark export
  `assets/maps/juniper/Juniper-City-Expansion.glb` (~450 × 250 m). `CityMap` hides the mall's
  removable roof and gives every mesh trimesh collision at load. Fine for testing; the
  proper level gets hand-made collision.

## Layout

| Path | What |
|---|---|
| `src/Core` | Bootstrap autoload (input map, reset), `GameEvents` bus, `IImpactSource`, smoke test |
| `src/Props/Prop.cs` | Any loose physics object. Remembers pre-step velocity for impact damage |
| `src/Characters` | `Player` (grab/throw/kick) and `Pedestrian` (idle/patrol/panic/knocked/dead) |
| `src/World/CityMap.cs` | Makes an imported blockout GLB playable (hide nodes, trimesh collision) |
| `src/Gore` | `GoreSystem` autoload: red cube particle clouds + raycast blood decals |
| `scenes/props` | Chair, table, bin, crate, cone, dump truck |
| `scenes/vignettes` | Self-contained little scenes: chess pensioners, road workers, dog walker |
| `scenes/maps` | Playable maps (see above) |
| `scenes/env/daylight.tscn` | Shared sky, sun and environment |
| `scenes/ui/hud.tscn` | Crosshair + controls help |

## Conventions

- Physics layers: 1 world, 2 props, 3 characters.
- Anything the player can pick up goes in the `grabbable` group; its main shape is named `Collision`.
- Characters' visuals face +Z.
- Damage comes from relative impact speed × √mass. Thrown pensioner into a wall = very dead.
- Placeholder art everywhere. Characters will come from BadCharacters and guns from BadGun,
  as files (GLB + Noor Interchange manifest), never as code dependencies.
