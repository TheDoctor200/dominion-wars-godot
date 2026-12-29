# Models, space and effects

Code: `src/Formats/Model.cs`, `src/Formats/ModelCatalog.cs` (plain C#), `src/Game/Space/*` (Godot), viewer `src/Game/ModelViewer.cs`.
Addresses are those of ds9dw.exe.

## Coordinates

Original: left-handed, X right, Y up, Z forward, metres, maps centred on (500000, 500000, 500000), rows times matrices.
Godot here: map centre at the origin, `(x - 500000, y - 500000, 500000 - z)`. Only `Coords` converts. A nose points to -Z.
Rotations: the original turns about Z, X, Y in that order (0x452f50), so `Basis.FromEuler(-x, -y, z)`, order YXZ.
Visible faces are counter-clockwise in the data; the triangle order is swapped for Godot.

Original camera: 53.1 x 31.9 degrees at 4:3 (the 3D view above the console), near 150 m, far about 1500 km.
Use a far plane of at least 1600 km: planets stand that far out.

## Model resource (0x1b)

`u32 flags`, then a memory image; every pointer is an offset from byte 4. Version 0x16. Pairs of (pointer, count):

| at | what | size |
|----|------|------|
| 0x14 | materials | 0xec |
| 0x1c | indices | u16, relative to the mesh's vertices |
| 0x24 | vertices | 32 |
| 0x2c | draw groups: material, first index, count | 12 |
| 0x34 | meshes: vertices, count, groups, count, runtime | 40 |
| 0x3c | keys: quaternion wxyz, position, scale | 40 |
| 0x44 | animations: key, count (always 1 key: the placement) | 8 |
| 0x4c | nodes | 0xa8 |
| 0x54 | first root, number of roots | |

0x08 name (12 bytes), 0x5c bounding box (stored without the first part's scale and rotation, 0x4ac240; `HitShape` applies them, `ModelNode.Bounds` is measured).

- Node: parent, prev, next, first child, last child, child count, flags, name, mesh, mesh count, animation, count, box.
  Flags: 2 hidden, 4 unlit with vertex colours.
- Vertex: position, normal, uv; unlit: position, 0, ARGB diffuse, ARGB specular, uv.
- Material: flags, name, texture path (its bare name is looked up among all 0x1c materials), at 0x28 a D3DMATERIAL.
  Flags: 0x10/0x20 wrap u/v, 0x400 additive without depth write.
- Palette index 0 is transparent if material flag 1 or picture flag 2 is set (0x4a9670). Such pictures get the colour of their neighbours there
  (`Textures.Add`), otherwise the filter brings the key colour back as a dark edge.
- Names are not unique: the original takes the material loaded last (0x4aac90), which is the one of the model's own group. Some copies differ in the
  transparency flag: `ct_astroide`, `ct_ionstorm`, `vts2_akiraa`, `vts2_akirab`. `MaterialIndex.Find` does the same.
- Only `vts0_galaxyclassa_l1` (mesh 600) is missing in the archive; the original draws it untextured, here its full-size picture is used.

Ships: roots = levels of detail 0..2, their children = damage states 0..3, each with hull 2, hull 1, engine 1, engine 2.
Every part shows its own state, placed where the intact one sits (0x4ac860).
The placement of the level's root itself is never used (0x4ac2f0): the Galaxy's is 62 m off, the Breen's 22 m; glows, lights and weapons are made for the hull without it.
The port always draws level 0, at any distance. Switched part by part, up to 97 m of distance had neither level, and the coarse ones lost details.
Other models: all roots are drawn.

There are no hardpoints in the models. Weapon and fire positions are tables in the exe (fires: 0x4e8e38 -> `ModelCatalog.Fires`, engines only).

## Mesh ids

Table 0x4c1230, 32 bytes per id: 4 distances, 4 model handles (group << 8 | entry). The distances switch the level of detail;
the last hides the object (the port uses only this one, for wreck pieces). `ModelCatalog` holds it as runs, with the ship type -> mesh id list and the overlay models
(glow 0x42c530, lights 0x42d9f0). Ids next to a ship's are its wreck pieces, by section (`ModelCatalog.Debris`, 0x4d088c).

| ids | |
|---|---|
| 7-18, 47-55, 262, 276, 287, 301, 315-323, 337, 350, 361, 375, 380, 385, 390, 436, 460, 499 | ships and stations |
| 29-34 | asteroids |
| 35-37 | badlands clouds and core, 38-44 gas panel |
| 46, 91, 562-565, 569-571, 576, 585, 587, 588, 591, 592 | planets and moons |
| 566-568, 572-575, 577-584, 586, 589, 590, 593-596 | clouds, haze, stars, rings, storms |
| 597-600 | second Defiant, B'rel, Akira, Galaxy |
| 1 | nebula region without a model |

## Environment

- Uni-ball n: group 75 + n, around the camera. Uni-parallax n: group 86 + n, at the map centre, additive (0x48a4e0, 0x402dd0).
  Both are drawn first and never cover anything.
- Planet flags: 1 turns (degrees per tick), 4 atmosphere sprite 0xa01a (0x403650).
- Storm panels: a white spot wanders over the vertices, all fade to 0x40 (0x45ccf0) -> `StormLights`.
- Asteroid field: 0x48a010. Nebula region tint: 0x45cdf0 -> `SpaceEnvironment.NebulaTint`.

## Effects

148 sprite programs at 0x4bd560, read from the exe (`Strings.FindEffects`), interpreter 0x48e710 -> `EffectScripts`, `SpriteEffect` (opcodes are commented there).
Beams are ribbons facing the camera with 4 pictures (0x4047e0). Weapon type -> look: 0x49aea0 -> `Effects.Weapon`.
`MissionShots.cs`: a beam starts at the emitter of the ship as drawn and ends on the shield (if it holds there) or the hull; the strike is a child of the struck
ship. Not like the original: a beam that misses flies on instead of bursting at the edge of the target's box, and the tip never shows inside a ship.
Shield 0x404130 -> `ShieldEffect`, shockwaves 0x405fc0, explosions 0x406240, sparks 0x48e430, warp 0x499a50, cloak 0x41c220 (fades to 0.4 in 210 ticks).

## Light

- Normals: computed from the shape (`Normals`), because those in the files point inwards on 5 to 60 % of the hull, depending on the ship. The winding is right.
- `Lights`: every shot, burst, shield hit and burning part registers a glow (`Lights.Add`); the 24 most important ones (brightness, reach, distance to the
  camera) get a real light. All fade in 3 and out 12 ticks, also when they win or lose their lamp. The exe's flashes keep their colour, reach (at most 5000 m)
  and duration, but weaken with distance; the original's shine evenly up to the edge (0x406c70).
- Colours: mean of the bright, saturated parts of the original picture of the beam, torpedo, shield or explosion (`Lights.ColorOf`).
- Strikes: `HitShape.Surface` gives the point on the hull; the simulation ends shots somewhere inside a section's box.
- Shield (`Shield.cs`): the original's bubble at 40 %, plus a spot with a ripple where the line of the shot enters the ellipsoid. Up to six at once.
- Damage (`Embers.cs`): the textures of states 2 and 3 contain painted embers; those pixels shine in patches that swell and die, with a light at the biggest
  cluster. Engine glows falter in state 2 or while an engine component of that section is out. Everything follows from the ship's state.
- Ambient (`Ambient.cs`): the layout's even value, plus per direction what the sky panels, planets and suns send to the map centre, plus 3 % of the
  map's lights as scattered light (guess). Inside a nebula region its tint is added.

## Loading
`MissionView.Start` shows `LoadingDialog` (0x4344b0) after 0.2 s, builds the battle on another thread and then runs `Preload`: ships with all damage states,
overlays and wreck pieces, planets, sky, all effect pictures. Archive (`Bolt.Read` is thread-safe), parsing and decoding run on worker threads, Godot
resources are made on the main thread, 25 ms per frame. Then one effect of each kind is drawn under the black cover, so that the shaders are built.
The mission is switched off until the window closes. New effect: a line in `Effects.Pictures`, and in `Preload.Samples` if its material is of a new kind.

The caches are never emptied: all 26 missions one after the other need 230 MB of textures and 60 MB of meshes.
`MissionView.Loading` is the task to wait for; `--click` and the time of `--shot-after` start when it is done.

## Ship damage (`Damage`)

Watches the battle and never changes it. Lasting effects are derived from the ships' state every tick, so they are there after loading or when a ship comes
into view (the last 100 ticks of smoke are made up then); the others start with events. Hidden, cloaked and far ships (30 km) show nothing. Glowing damage textures and their light: `Embers`; the small explosions here bring a light too (`Lights`).
All sprites are one MultiMesh per picture size (at most 2400), the programs are written down once by `SpriteEffect.Record`. At most 150 wreck pieces.

| | original | added here |
|---|---|---|
| hit section | arcs and flashes at random vertices for 7 s, ever more seldom; look by weapon (0x483430, 0x482a50) | |
| shot on the hull | 5 embers per torpedo, on shields as well (0x49cd00) | fragments and embers away from the hull, few for beams; none on shields |
| smoke | left engine only: plasma from 30 % loss, fire from 60 %, none when it is gone (0x482f80) | all sections, thicker the worse, also when lost |
| badly damaged (over 66 %) | | arcs and small explosions now and then |
| section lost | pieces fly off at 2 m per tick for 1.5 to 4.5 s, dropping fragments, without the ship's speed (0x4280d0, 0x428320) | with the ship's speed, 10 to 16 s, fading |
| dying ship | sparks on hull and engines every 32 ticks (0x483430) | smoke and small explosions as above |
| ship gone | nothing is left (0x4806f0) | the pieces of all sections it still had and of the hull, 20 to 30 s |

`--damage=A,B,C,D` leaves that share of command, hull, left and right engine of the followed ship (less than 0 destroys), `--shot-after=1,3,8` takes a series.

`TransportEffect` is a shimmer of original texture 0x901f at both ends of a transport, coloured by race. The original draws nothing there (0x4967f0), it only plays
the sounds.

## Viewer

    ./shot.sh "$(pwd -W)/shots/x.png" --screen=ModelViewer --mesh=7 [--state=3]
    ... --mesh=8 --weapon=18 --from=-300,400,1500 [--shield=1 | --past=1]     a shot every two seconds, at the ship or past it
    FPS=60 ./shot.sh ... --shots=N,STEP     a sequence in steps of 1/60 s, x_00.png ..
    ./shot.sh ... --ui=Mission --auto=1 --near=2500 --cam=30,25,4200     a fight close up: the first enemy is set down ahead of the active ship; without --auto it is
                                                                         disabled and without shields; --near=3500,ID a ship, or a planet to stop beside
    ... --meshes=7,8,9 | --effects=1 | --layout=10 [--at=X,Y,Z --look=X,Y,Z] | --ball=1 --parallax=3
