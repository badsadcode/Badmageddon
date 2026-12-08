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

## Characters

Chibi characters come from [BadCharacters](https://github.com/badsadcode/BadCharacters) as GLBs
(+ `.badchar.json` recipe + `manifest.json` per folder) in `assets/characters/chibi/`.
Set a pedestrian's or the player's `Model` to one; `IdleClip` / `WalkClip` pick its clips
(pensioners use `Talk` and `WalkOld`). Without a model they fall back to the placeholder capsule.
Head pops squash the `Head` bone.

Regenerate (from a BadCharacters checkout; same seeds give the same people):

```
npm run cli -- batch --count 6 --seed 1   --style chibi --theme casual --recipes --out <badmageddon>/assets/characters/chibi/townsfolk --clips Idle,Walk,Run,Sprint,Jump,WalkOld,WalkScared,IdleScared,DeathForward,DeathBackward,GetUpFromBack,GetUpFromFront,HitTorsoFront,Punch,SitIdle,Talk
npm run cli -- batch --count 3 --seed 500 --style chibi --theme worker --recipes --out <badmageddon>/assets/characters/chibi/workers  --clips Idle,Walk,Run,Sprint,Jump,WalkOld,WalkScared,DeathForward,DeathBackward,GetUpFromBack,GetUpFromFront,HitTorsoFront,Punch,SitIdle,Talk
npm run cli -- batch --count 1 --seed 900 --style chibi --theme casual --recipes --out <badmageddon>/assets/characters/chibi/player   --clips Idle,Walk,Run,Sprint,Jump,Fall,FallLand,Punch,KickRightMid,HitTorsoFront,DeathForward
```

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

- Physics layers: 1 world, 2 props, 3 characters (upright capsules), 4 ragdolls (built at runtime on the BadCharacters skeleton by `Ragdoll`).
- Anything the player can pick up goes in the `grabbable` group; its main shape is named `Collision`.
- Characters' visuals face +Z.
- Damage comes from relative impact speed × √mass. Thrown pensioner into a wall = very dead.
- Placeholder props and maps. Guns will come from BadGun,
  as files (GLB + Noor Interchange manifest), never as code dependencies.
