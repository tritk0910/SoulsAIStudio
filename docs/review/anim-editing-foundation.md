# Animation editing foundation (Sekiro hk2016 read/write)

Phase 1 of the Smithbox 3.0 Animation Editor port (CLAUDE.md non-goals, changed 2026-11-30). This is the layer every
editing feature uses: read a clip of the loaded anibnd as frames, change it, write it back as a valid Sekiro HKX.
UI features (keyframes/bones/curves, layers, constraints, pose library, batch, speed/trim, root motion scaling, FBX,
retarget) are phase 2 and call the API below.

Source: Smithbox 3.0.0 (https://github.com/vawser/Smithbox, GPLv3, (c) 2025-2026 Vawser and Smithbox contributors).
Every ported file starts with a credit header naming its Smithbox path.

## Files

| Where | What |
|---|---|
| `Lib/SmithboxHavok/` | Smithbox's unified Havok library, vendored: `Havok.Core` (type model, profiles, registry), `Havok.Formats` (tagfile + packfile engines), `Havok.Shared` (animation/skeleton views), `Havok.Files` (`HavokFile.Read/Write` facade), `Classes/Havok.hk2016` (generated Sekiro class set). Retargeted to net9.0; only the hk2016 class set and `HavokTypeRegistry20160200.xml` kept; `LICENSE` = Smithbox's GPLv3. Local changes are marked `[SAS]`: SoulsAssetPipeline's `BinaryReaderEx`/`WriterEx` take `byte[]` (TagfileIO), registry folder is `Res/SmithboxHavok/` (DSAS has its own `Res/`). |
| `src/SoulsAiStudio.Core/Anim/Editing/Havok/` | Editing model + encoder (Smithbox `Utilities/Havok` + `Renderer/Animation/HavokAnimationData.cs`, `ModelRig.cs`): `EditableClip`, `EditableClipOperations`, `OffsetLayer`, `BoneOffsetKey`, `ClipConstraints`, `LimbIk`, `SkeletonRetarget`, `TimeMap`, `SplineCompressedEncoder/Layout/Animation`, `HavokClipWriter`, `HavokInterchange`, `FlverInterchange`, `HavokAnimationReader`, `HavokSkeletonData`, `HavokClip`… |
| `src/SoulsAiStudio.Core/Anim/Editing/Fbx/`, `Interchange/` | Smithbox's FBX reader/writer (ASCII + binary) and the interchange model, for FBX import/export (phase 2). |
| `src/SoulsAiStudio.Core/Anim/Editing/SekiroAnimSource.cs` | **Entry point.** Skeleton + compendium of one anibnd; `ReadClip`, `WriteClip`; `ClipDifference` for error checks. |
| `src/SoulsAiStudio.Core/Anim/Editing/ProjectType.cs`, `Utils.cs` | Small stand-ins for Smithbox's `ProjectType`, `Utils`, `AnimationPackage.OpenBinder`, `FlverResource.GetRigidVertexNode`. |
| `SoulsAIStudio/SoulsAiStudio/AnimEditBridge.cs` | App side: clip of the selected animation from DSAS's loaded binder; apply an edited clip. |
| `SoulsAIStudio/SoulsAiStudio/AnimSlotsBridge.cs` | +`BinderFileBytes(id)`, +`BinderIdentity` (used by the bridge). |
| `tests/SoulsAiStudio.Core.Tests/Anim/AnimEditingRoundTripTests.cs` | Real Owl/Isshin clips (game files, read only). |
| `tests/SoulsAiStudio.Anim.Interop.Tests/` | net9.0-windows: written clips decoded by DSAS's own reader (SoulsAssetPipeline). |

Not ported (not needed, or DSAS has its own): Smithbox's other SDK class sets, `NewAnimSkeleton`/`NewHavokAnimation*`
(legacy playback; DSAS plays clips itself), renderer/UI, `AnimationWorkStore` (work files) and the editor screens.

## Sekiro anibnd layout

Binder IDs: `skeleton.hkx` = 1000000, type compendium `cXXXX.compendium` (TCM0) = 7000000, TAE = 3000000,
clip `aXXX_YYYYYY.hkx` = 1000000000 + full animation ID (category × 1,000,000 + sub ID). All HKX are hk2016 tagfiles
whose types are in the compendium. `SekiroAnimSource` constants: `SkeletonBinderId`, `CompendiumBinderId`, `ClipBinderId(id)`.

## API (what phase 2 calls)

Core (UI-free, `SoulsAiStudio.Core.Anim.Editing`):

```csharp
var src  = SekiroAnimSource.FromBinder(anibnd);          // or FromFiles(skeletonHkx, compendium)
var clip = src.ReadClip(hkxBytes);                        // EditableClip or null
// frames: clip.Frames[frame][track] (local HavokTransformData), clip.Floats, clip.RootMotion (xyz + turn w),
// clip.TrackToBone / BoneOf(track), clip.FrameDuration (1/30), clip.Duration, src.Skeleton (names, parents, ref pose)
// sampling: clip.Sample(track, frame), clip.ModelPose(src.Skeleton, frame), clip.RootSampleAt(frame)

// edits are immutable: each returns a new clip (good for undo snapshots)
clip = clip.WithKey(track, new BoneOffsetKey(frame, rotation, translation, BoneOffsetEase.Smooth));
clip = clip.WithoutKey(track, frame);  clip.KeyedToModelPose(skeleton, bone, track, frame, pos, rot, …);
clip = clip.WithNewLayer("name") / WithLayer(i, l => { l.Weight = .5f; l.Mute = …; l.Mask = …; }) / WithActiveLayer(i);
clip = clip.KeyedRoot(frame, position, turn);             // root motion keys (EditableClip.RootTrack = -1)
EditableClipOperations.Trim / Retime / Speed / Reverse / Splice / Mirror / Smooth / RetimeRange / HoldFrames /
    RemoveFrames / ScaleRootMotion / AddRootMotionFromBone / AddRootMotionPath   // RangeResult carries a TimeMap
ClipConstraints.ChildOf / Aim;  LimbIk.ChainOf / KeyedReach / Plant / PlantAll / FindContacts
SkeletonRetarget.AutoMap / AutoScale / Retarget;  HavokInterchange.Clip / FromImport / RetargetImport (FBX)
FbxAnimationImport.Sample(scene, settings); FbxAnimationExport.Build(skeleton, clip, settings)

byte[] hkx = src.WriteClip(clip, originalHkx, out HavokClipWriteResult r);   // layers baked; r.Format, r.WorstErrorRatio
ClipDifference d = ClipDifference.Of(a, b);              // max mm / degrees, for checks and UI
```

App (`SoulsAiStudio.App.AnimEditBridge`, UI thread):

```csharp
string? why = AnimEditBridge.WhyUnavailable(app);         // read-only game view, not an anibnd, …
int hkxId   = AnimEditBridge.PlayedHkxId();               // own HKX, or Override-HKX / ImportOtherAnim source
EditableClip? clip = AnimEditBridge.ReadClip(hkxId);
HavokClipWriteResult r = AnimEditBridge.ApplyClip(app, hkxId, edited);   // one DSAS global undo step
```

`ApplyClip` → `AnimSlotsBridge.ApplyReplace`: replaces the binder file and DSAS's anim container entry (the viewport
replays the new clip), Ctrl+Z restores the old bytes, and Ctrl+S saves the anibnd through `SasHooks.WriteBinder`
(mod folder only, atomic, backup first). Nothing is written to disk by `ApplyClip` itself.

### TAE retiming (speed / trim / range edits)

`EditableClipOperations.RetimeRange/HoldFrames/RemoveFrames` return a `RangeResult` with a `TimeMap` (old → new seconds);
`Speed`/`Trim` map as `TimeMap.Affine(1/speed, 0)` / `TimeMap.Affine(1, -first*frameDuration)`. Apply it to the
anim's TAE event start/end times through DSAS's undo (see `TaeTrackTools` / `MassEditPanel` for creating DSAS undo
actions), in the same user action as `ApplyClip` (two undo steps today: DSAS global + per-anim; phase 2 should group).

## Verified

- Round trip (read → write unchanged → read) on Owl a000_003000/003001/005400/012000/400000 and Isshin a000_003000/003010:
  same frame count, duration, track map; worst bone error 0.95–1.26 mm and 0.112–0.119° (the encoder's character
  tolerance is 1 mm / ~0.115° per encode, applied on top of the game's own fit); root motion kept within 1e-3.
- A 30° / 5 cm key on one bone: that bone has exactly the offset on every frame, every other bone stays within tolerance.
- Speed 0.5: twice the frames, duration doubled, writes and reads back.
- DSAS reads what we write: SoulsAssetPipeline `HKX.GenFakeFromTagFile` + `HavokAnimationData_SplineCompressed` (the
  path DSAS plays Sekiro clips with) decodes written clips — unchanged and edited — to our model within 1.26 mm / 0.12°;
  on untouched game clips both readers agree within 1 mm.
- App builds; `Res/SmithboxHavok/HavokTypeRegistry20160200.xml` and `Havok.*.dll` are copied next to the exe.

## Clips written by other tools (mods)

Mod anibnds hold clips written by the Havoc library (DS Anim Studio / SoulsAssetPipeline, used by mod tools) instead of
Havok's own writer. Smithbox 3.0 couldn't read them (7 of Owl's, 55 of Isshin's clips in Severance-dev). Fixed in the
vendored copy, every change marked `[SAS]`:

| Where | Difference in Havoc-written files | Fix |
|---|---|---|
| `HavokTagfileSerializer.ReadTNA1` | Type count without the null type 0 (Havok counts it) | Entries read raw; one more when non-zero bytes remain in the section |
| `HavokTagfileSerializer.GetTypesFromRegistry` | `char*` for the string type; types game files never have (`hkMemoryResource*`) | Strings map to the registry's `hkStringPtr`; other unknown types use the file's own definition |
| `HavokTagfileSerializer.ReadTHSH` | Other type hashes | A wrong hash only fails when the file's definition has another layout than the registry's (size, alignment, fields, parents) |
| `TagfileContext.GetItem` | A "Resource Data" `hkMemoryResourceContainer` (no C# class) next to the animation | Reads as null |
| `HavokFile.Read` | (the null above) | Root-container entries with a null object are dropped, so they aren't written back (DSAS fails on a null entry) |
| `hk2016 AnimationEdits.ReplaceAnimation` | The binding's animation and the container's entry are two separate copies | Replaced at the binding's position instead of appended (an appended copy broke DSAS) |

Verified (`tests/SoulsAiStudio.Anim.Interop.Tests/ModClipsTests.cs`, reads the Severance-dev mod when present): every
clip DSAS plays in Owl's and Isshin's mod anibnds reads to the same poses (< 1 mm / 0.12°); a Havoc-written clip edited
and written back decodes in DSAS (0.45 mm / 0.11°).

Still not read: **32-bit Havok files** (4-byte pointers, older tools; 1 Owl and 3 Isshin clips in Severance-dev). They
fail with an explicit "32-bit Havok file" message; DSAS still plays them. Reading them needs pointer/array sizes from
the file's own types in the format handlers.

**DSAS bug found on the way**: on a spline clip of more than one block (> 256 frames), DSAS decodes the very last frame
wrong (vanilla c5060/c5400: only that frame differs; DSAS jumps metres from the frame before, ours moves on smoothly). A
one-frame pop at the end of long clips in the viewport; our reader is right there.

## Clip Tools window (Trim / Speed / Reverse / Mirror)

Souls AI menu → "Clip Tools…" (`SoulsAIStudio/SoulsAiStudio/ClipToolsPanel.cs`, after Smithbox's clip view). Works on the
HKX the selected entry plays (its own, or the Override-HKX / ImportOtherAnim source: then every entry playing it changes).

- **Trim** first..last frame (Playhead buttons), **Speed** as a speed or a frame count (warns when a bone would turn more
  than 180° per frame), **Reverse**, **Mirror** (L_/R_ bone pairs; disabled for additive clips; lists bones whose pair
  has no track).
- **TAE events follow** (`Core/Tae/TaeRetime.cs`, Smithbox's rules): Trim/Speed map every event, rounded to frames;
  events wholly outside the new clip are removed, one partly before 0 starts at 0, an open end stays open. Reverse
  flips event times only when "flip event times too" is on (off by default: Blend / cancel windows at the start stay
  there). Mirror leaves events alone (attack dummy polys are not swapped). Optionally the other entries that play the same
  HKX. The window shows how many events move / are removed before applying.
- **One undo step**: the HKX replace and the event retime run in one DSAS global action (`AnimSlotsBridge.ApplyReplace`
  with `taeEdit`; DSAS's project snapshot restores the TAE on undo, our undo delegate the HKX bytes). It is a [Global]
  action: plain Ctrl+Z (per-animation undo) does not undo it; Ctrl+Shift+Z does (DSAS warns it restores the whole file).
  The window's "Undo last clip edit" undoes exactly that edit, and is refused (with the reason) when a later global action
  or any per-animation edit would be lost (`AnimSlotsBridge.WhyCantUndo`, as for Swap).

Verified (`tests/SoulsAiStudio.Anim.Interop.Tests/ClipToolsTests.cs`, `tests/.../Tae/TaeRetimeTests.cs`): each operation on
Owl a000_003000 (76 frames) and Isshin a100_003023 (321 frames, two blocks) writes a clip DSAS decodes to the model within
1.35 mm / 0.12°; reverse is exactly the frames backwards; speed keeps the first and last pose; Sekiro's skeleton pairs 92
of 120 bones and mirroring twice gives the original back (0.001 mm). Not yet clicked through in the running app.

## Not verified / limits

- Not played in the game. Same file format and class set as vanilla, but no in-game test yet.
- `ApplyClip` not exercised in the running app (no GUI run in phase 1): needs a central GUI test (edit a key → viewport
  shows it → Ctrl+Z → Ctrl+S writes the mod anibnd with a backup).
- Re-encoding grows clips 0–50% (the game's own encoder packs tighter); harmless for loading, worth watching for big batches.
- Annotation tracks are kept from the base file, not edited (vanilla Sekiro clips have only empty ones).
- Only Sekiro (hk2016); other SDK class sets were dropped from the vendored copy.
- Interleaved output (`HavokClipFormat.Interleaved`/Auto fallback) is supported by the writer but only the spline path is
  covered by the tests (every tested clip encoded as spline).
