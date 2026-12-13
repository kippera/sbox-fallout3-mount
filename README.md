# Fallout 3 mount for s&box

Lets s&box load Fallout 3 (Game of the Year or original, Steam apps 22370 / 22300) from your own installed copy,
read at runtime. Nothing from the game is stored in this repo. Mount ident: `fallout3`.

Only the official archives are read (`Fallout - Meshes/Textures/Misc.bsa` and each DLC's `Main.bsa`), in load order,
so mods in the Data folder don't leak in.

## What it mounts (step 1)

| Path | What |
| --- | --- |
| `mount://fallout3/meshes/<path>.vmdl` | Every NIF model as a static prop; skinned ones (armour, bodies) in their bind pose |
| `mount://fallout3/textures/<path>.vtex` | Every DDS texture |
| `mount://fallout3/creatures/<name>.vmdl` | Every distinct creature (135) as a skinned ragdoll, from the creature records in the master files |
| `mount://fallout3/cells/<editor id>.scene` | Every interior cell (637 with DLC): placed objects with exact collision, lights, the cell's ambient and fill light, a start at its entry marker |

Distant LOD models, markers and sky meshes are loadable but hidden from the spawn list. Models are drawn with their
diffuse texture and alpha testing; normal maps, glow, specular and vertex colours aren't used yet. Small props collide
as a convex hull so they can be thrown around; anything over about 2.5 m uses its real shape.

Large props (over about 2.5 m) collide as up to 256 thin slabs following their surface, so they can move and still
be walked into. Creatures get one physics body per bone the game gave collision (capsules, spheres, boxes, hulls from
its Havok data) joined by limited ball joints to the nearest physical ancestor; the game's own hinge and cone limits
aren't read yet.

Next: interior cells as scenes (from `Fallout3.esm`), then characters, then the exterior.

## Notes on the formats

- Materials: diffuse, normal map (its alpha is the specular mask), glow map times emissive colour, environment mask,
  specular colour and glossiness from NiMaterialProperty, vertex colours when the shader flags ask for them.
- Placed objects turn by X·Y·Z with each angle clockwise (from the decompiled `NiMatrix3::FromEulerAnglesXYZ`).
- Dismemberment caps (skin partitions tagged body part 100 and up) are left out.

- BSA 104: folders of files, zlib compressed per file (a size bit flips the archive default); the textures
  archive also prefixes each file with its name.
- NIF 20.2.0.7: every block's size is in the header, so unknown blocks are skipped. Rotations are stored row-major
  and applied as R·v (checked against skinned meshes, where every bone then agrees). Faces wind counter-clockwise.
- Units: 128 Bethesda units is a six foot character, so 1 unit = 0.5625 inches. Axes are already Z up.

## Scripts

```bash
tools/build.sh      # compile with s&box's own compiler (and the shader) into ./build
tools/install.sh    # compile and copy into <s&box>/mounts/Fallout3
tools/verify.sh     # run the readers over every model in the archives, no s&box needed
```

`SBOX_DIR` and `FALLOUT3_DIR` override the default locations. To uninstall, delete `<s&box>/mounts/Fallout3`.
