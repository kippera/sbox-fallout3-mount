# s&box mount creation: what the Fallout 3 mount taught us

Written 2026-12-17 after about a week of building the Fallout 3 (Gamebryo) mount. The first part applies to any
mount. The last section is Gamebryo-specific, but its lessons carry over to other old engines.

## Workflow that worked

- **One project per mount** (`~/Projects/sbox-<game>-mount`), with three scripts in `tools/`:
  - `build.sh` compiles the code and shaders with s&box's own compiler.
  - `install.sh` copies the build to `<sbox>/mounts/<Name>`.
  - `verify.sh` runs a console tool that loads the mount DLL by reflection and checks the game's files offline.
  - None of them launches s&box; the user tests in the game.
- **The offline verify tool is the most valuable thing in the project.** Add an environment-variable probe for
  every question (`RECORDS=TYPE:filter`, `DUMP_NIF=path`, `LIST_FILES=`, `EXTRACT= OUT=`, `FACE=`, `POSE=`,
  `WEAPONS=`, `REGIONS=`), and answer a "why is X wrong" with data before changing code.
- **Render QA images offline** (PIL/numpy from extracted files or the probe's output) to check textures, morphs and
  poses. A picture settled the FaceGen orientation and the race skin rule in minutes. Don't feed game assets to
  generative tools, and don't publish them.
- **Recreate the engine's maths offline** to separate "the data says this" from "our engine side does this". The
  `POSE` probe proved the weapon placement was right in the game's own maths, which pointed at our baking instead.
- **Read `<sbox>/logs/sbox.log`** after the user plays, instead of asking for screenshots of exceptions. Make every
  silent failure path log why. Pickups that returned `false` with no message cost several rounds of guessing.
- **s&box updates break built mounts.** In December 2026, `Sandbox.Internal.SafeDeflateStream` was removed and the
  mount dropped out with a TypeLoadException. A plain rebuild fixed it. When a mount suddenly unmounts, rebuild
  first, and check other mounts (MGS1 broke the same way).
- **Where to find answers:**
  1. The XML docs in `<sbox>/bin/managed/*.xml` (grep `name="P:Sandbox.X.`).
  2. Facepunch's mounts repository, <https://github.com/Facepunch/sbox-mounts>: how official mounts do things
     (ammo as GameResources came from there).
  3. Addon source in `<sbox>/addons/sandbox/Code` (NPC schedules, combat NPC).
  4. Engine shaders in `<sbox>/core/shaders` (water.shader settings).
  - The docs can be stale after an update: `CombatEngageSchedule.RepositionChance` was documented but gone.
- **A decompile of the game, if one exists** (here `momusdigital/f3_decomp`, searchable with `gh search code
  --repo`), answers "how does the game do X" in one query. It showed weapon attachment is a plain node attach, not IK.
- **Commit one fix per report**, install, and tell the user exactly what to look for. Never claim something works
  that hasn't been run in s&box. Say what was only checked offline.

## Mount API essentials

- `BaseGameMount` plus `context.Add( ResourceType.X, "path/no/extension", loader )`. Paths become
  `mount://<ident>/path.vmdl|.vtex|.prefab|.ammo`.
- `ResourceLoader<GameMount>` with `ResolveChild( name, out type )` for variants of one resource
  (`model.vmdl/static.vmdl`, `/animated.vmdl`, `/ragdoll.vmdl`, `/living.vmdl`).
- `ResourceFlags.DeveloperOnly` hides helper resources (body pieces, generated textures) from the asset browser.
- **Spawn menu entries:** `PrefabBuilder` with metadata `Title`, `Group`, `PreviewModel`, and tags `npc` / `weapon`
  / `item`. The spawn menu stands an entity on the floor by its PreviewModel's lowest point: pick a model that
  reaches the feet. A hair preview sank people to the neck.
- **Ammo** must be a mounted `GameResource` (`ammo/<name>.ammo` returning a `BaseAmmoResource`). The inventory keys
  ammo pools by `ResourcePath`, so runtime-created ammo resources don't work. Weapons get theirs with
  `GameResource.Load<BaseAmmoResource>( path )`.
- **Textures:** `Sandbox.Mounting.TextureLoader.FromDds` handles compressed DDS. Decode other formats yourself and
  use `Texture.Create( w, h ).WithData( pixels ).WithMips().Finish()`. A small DXT1/3/5 decoder is worth having for
  generating textures on loader threads.
- **Threading:** parse files on worker threads (`GameTask.RunInThreadAsync`); create Models, Materials and
  GameObjects on the main thread, within a per-frame time budget.

## Engine gotchas (each cost at least one round trip)

**Models and rendering**
- **A model with no meshes gets no scene model.** Pieces bone-merged onto it (`BoneMergeTarget`) silently stay in
  their bind pose: everyone T-posed. Give a skeleton-only model one zero-area triangle.
- **Models with nothing to draw** (markers, particle-only or add-on-only effects) should load empty rather than
  throw. A throw skips placement, and whatever hangs off the model (fires) never appears.
- **`SkinnedModelRenderer.TryGetBoneTransform` is world space.** For a held prop, set its WorldTransform from the
  bone in `OnPreRender`.

**Physics and water**
- **Rigidbody mass:** hulls built without mass get it from the surface's density. Set `MassOverride` from size ×
  material density, using the hull's full volume; the water lifts by that volume. Half the volume made wood float
  like cork. Start placed clutter with `Sleeping = true`.
- **`WaterBody` costs a full water surface per body.** Thousands (one per cell) took Point Lookout to 4 fps. Keep
  real water near the player and draw distant water as a fake glossy sheet with no physics.
- **Overlapping water bodies:** buoyancy goes to one owning body at a time, by contact and then scene order.
  Overlapping bodies at different heights make floating props shake between them.
- **Underwater fog:** `WaterFogColor` and `WaterFogDepthRange` default to 128 units of fog. With a dark colour,
  underwater is pitch black. `Opacity` and `UndersideOpacity` below 1 make the engine render the scene again per
  body.

**NPCs and weapons**
- **NPCs:** the engine's `CombatEngageSchedule` is a gunman routine (close in, burst, pause, reposition). Melee
  creatures need their own schedule (`BaseSchedule` + `MoveToTask( target, stop )` + a custom `BaseTask` that swings
  in reach). Override `SelectSchedule`. Lower `ReactionTimeAlert` / `ReactionTimeRelaxed`; the defaults feel sluggish.
- **A living NPC is hit on its hull collider.** Set `collider.Surface` (flesh, metal), or every hit plays concrete.
- **Weapons:** `BaseCombatWeapon` gives `DisplayName`, `DisplayIcon`, `PreferredSlot`, `SlotOrder`, `HoldType`
  (WeaponHolds names) and `PrimaryAmmoType`. Third-person attack gestures come from `ShootEffects()`; setting animgraph
  parameters by hand gets overwritten.

**Shaders, post-processing and HUD**
- **Post-processing:** the Sandbox game mode keeps its own `ColorAdjustments` at the highest priority, which
  overrides yours. Do grading with `ColorGrading` curves. View models aren't graded.
- **Custom shaders** (old-style `.shader`):
  - Variants come from a define: generate one file per blend mode.
  - Global values go through `Scene.RenderAttributes.Set( name, value )` and an `Attribute( "Name" )` declaration.
  - Refraction uses `BoolAttribute( bWantsFBCopyTexture, true )` plus `g_tFrameBufferCopyTexture`.
  - A local named `reflect` shadows the HLSL intrinsic.
  - Check the compiled `*.shader_c` with `strings` to make sure an attribute made it in.
  - A cube map from the DDS loader may not arrive as a cube. Don't depend on it for visibility; glass reads better
    with a sky-colour Fresnel reflection added over what's behind.
- **Decals:** a `Decal` component plus a `DecalDefinition`. There's no UV sub-rectangle, so crop atlases with
  `texture.GetBitmap( 0 ).Crop( rect ).ToTexture( true )`.
- **HUD:** `Painter` (Texture, Clip, Line, Rect, Circle) through `DrawCrosshair` and `DrawHud` overrides.
- **Protected members:** use `TypeLibrary` to reach whitelisted ones (Health/MaxHealth on other components).

## Data lessons that generalise beyond Gamebryo

- **Check data assumptions on two or three real records before coding.** Field layouts guessed from memory were
  wrong several times:
  - A weather's image spaces were IMAD modifiers, not IMGS.
  - The four `IAD` fields are named `\0IAD`..`\x03IAD`; matching only `\0IAD` silently disabled all grading.
  - A hair's ICON is a menu icon, not its texture.
- **Sentinel values:** `float.MaxValue` meant "use the world default", not "none". That one bug hid all of Point
  Lookout's sea.
- **Leveled lists:** honour the "use all" flag (armour plus helmet), and resolve one level at a time, because a
  nested list can be "use all".
- **Templates:** a record can point at a placeholder model and still expect its template's, without the template
  flag saying so. Fall back to a sane default.
- **Exporter differences matter.** Two kinds of piece hanging from the same bone needed different transform rules,
  told apart by an exporter tag (FaceGen pieces carry `UPB`, hair doesn't).
- **Engine "skin swap" behaviour:** the game replaces any skin texture on clothes with the wearer's own, whatever
  race the clothes were made over. Map every race's skin texture, not just the wearer's.
- **Animation layering:** the game lays an aim pose's upper body over a walk's legs. When baking, a bone an
  animation doesn't move must keep the skeleton's rest, not another clip's. The weapon bone inherited the unarmed
  idle's and dropped guns to the waist.
- **Shared resources:** bake animation sets once per skeleton and weapon kind, and bone-merge per-person pieces onto
  them. Baking per NPC would be far too slow.

## Getting it into Facepunch's mounts repository (not done)

- The README welcomes outside pull requests for new engines and games, and outsiders do get merged.
- **Expect to:**
  - Port into their layout (one project per engine) and style guide.
  - Submit in stages (content, then maps, then NPCs, then weapons) rather than one huge pull request.
  - Keep gameplay systems lean.
- For Bethesda games, watch the open Creation Engine (Skyrim) pull request, #75: no review as of mid-December 2026.
- Asking on their Discord or forums first is cheap.
