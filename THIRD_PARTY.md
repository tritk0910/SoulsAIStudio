# Third-party components in Souls AI Studio

Souls AI Studio is a fork of [DS Anim Studio](https://github.com/Meowmaritus/DSAnimStudio) and is licensed GPLv3 (see `LICENSE`).
Components DS Anim Studio itself uses are credited in `README.md` ("Libraries Utilized").
Components added by Souls AI Studio:

| Component | Where | License | Notes |
|---|---|---|---|
| [DSLuaDecompiler](https://github.com/katalash/DSLuaDecompiler), (c) 2019 katalash; this build from the [ElaDiDu fork](https://github.com/ElaDiDu/DSLuaDecompiler) | `SoulsAIStudio/Tools/DSLuaDecompiler/` (unmodified binaries, copied next to the exe) | MIT (`Tools/DSLuaDecompiler/LICENSE`) | Run as a separate process to decompile bytecode AI scripts. Its `Resources/VariableNamePatterns.json` gives readable argument names. |
| System.CommandLine (used by DSLuaDecompiler) | same folder | MIT, (c) .NET Foundation and Contributors | |
| [ImGuiColorTextEditNet](https://github.com/csinkers/ImGuiColorTextEditNet) | `src/SoulsAiStudio.Editor/` | MIT | See `src/SoulsAiStudio.Editor/THIRD_PARTY_ImGuiColorTextEditNet.md`. |
| [Smithbox](https://github.com/vawser/Smithbox) 3.0.0, (c) 2025-2026 Vawser and Smithbox contributors | `src/SoulsAiStudio.Core/Tae/TaeVanillaCompare.cs` | GPLv3 | TAE event matching against the game's version (LCS anchors + same-type pairing), ported from `Editors/Time Act Editor/Data/TimeActCompare.cs`; the "Changes vs Game" window follows its vanilla comparison. |
| [SDT-HKB-Duplicator](https://github.com/Ionian-SR/SDT-HKB-Duplicator), (c) 2026 Dylan C. (Ionian) | `src/SoulsAiStudio.Core/Anim/Behavior/` (`HkbDuplicator`, `HkbBatch`, `HkbXmlGraph`, `HkbTextFiles`, `BehaviorEdit`), its tests ported in `tests/SoulsAiStudio.Core.Tests/Anim/BehaviorDuplicatorTests.cs` | MIT | Ported from Python (commit 60e4742): add a variation / branch / new state to a Havok behavior, the NPC attack batch, attack speed binding, the eventnameid/statenameid and c0000_cmsg.hks edits, and the formatting-preserving XML save. Souls AI Studio adds a second backend for the binary hk2016 .hkx (no XML conversion) and the Animation Slots hook. The test templates are not in the repo (game data). |

Not distributed: Oodle (`oo2core_6_win64.dll`) is proprietary and is always loaded from the user's own Sekiro install.
