#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SoulsAiStudio.Core.IO;
using SoulsAiStudio.Core.Lua.Decompile;

namespace SoulsAiStudio.App
{
    /// <summary>Per-user app settings (<c>%AppData%\SoulsAiStudio\settings.json</c>).</summary>
    public sealed class SasSettings
    {
        public string DecompilerPath { get; set; } = ""; // empty = the bundled Tools/DSLuaDecompiler (see LuaDecompiler.ResolveExePath)
        public string LastGameDir { get; set; } = "";
        public string LastModDir { get; set; } = "";
        public string LastProjectFolder { get; set; } = "";
        /// <summary>New Project wizard: the "Save in" folder of the last project created there (its default next time).</summary>
        public string LastNewProjectLocation { get; set; } = "";
        public bool ShowStartScreenOnLaunch { get; set; } = true;
        /// <summary>Version of the default dock layout already applied (see <see cref="SasLayout"/>).</summary>
        public int LayoutVersion { get; set; }
        /// <summary>
        /// Lua Editor placement chosen in Souls AI > Layout: true = beside the Graph (its node split 50/50, Graph left),
        /// false = a tab in the Graph's node. Applied when chosen, on Reset Panel Layout and on start (see SasLayout).
        /// </summary>
        public bool EditorBesideGraph { get; set; }
        /// <summary>DSAS's panels (Viewport, Animations, Parameters…) can't be dragged/undocked (DSAS's own behaviour). Default off: every panel moves.</summary>
        public bool LockPanelLayout { get; set; }
        /// <summary>Keep the Windows IME active in the Lua editor (default off: its composition text isn't drawn).</summary>
        public bool AllowImeInEditor { get; set; }
        /// <summary>Watch project files for changes made by other programs (Souls AI > Watch Files for External Changes).</summary>
        public bool WatchFiles { get; set; } = true;
        /// <summary>Format the Lua script (indent, spacing, blank lines) when it is saved (Souls AI > Format Lua on Save).</summary>
        public bool FormatOnSave { get; set; } = true;
        /// <summary>DSAS Log window's "Hide Popup Notifications" (DSAS keeps it only in memory). See SasHooks.HideNotificationPopupsChanged.</summary>
        public bool HideNotificationPopups { get; set; }
        /// <summary>Ask GitHub for a newer release on launch (Souls AI > Updates). See UpdateService.</summary>
        public bool CheckForUpdatesOnStartup { get; set; } = true;
        /// <summary>Offer pre-releases too (every release so far is one).</summary>
        public bool IncludePrereleaseUpdates { get; set; } = true;
        /// <summary>Release tag the user chose to skip: not offered on launch (a manual check still shows it).</summary>
        public string? SkippedUpdateTag { get; set; }

        /// <summary>DSAS sound volume in percent (0–200), restored on launch and for every loaded character.</summary>
        public float SoundVolume { get; set; } = 100;
        /// <summary>Last text of the Combo window's Manual tab (null = show the example).</summary>
        public string? ComboScript { get; set; }
        public bool ComboScriptLoop { get; set; }
        /// <summary>Blend root motion between anims during a TAE Blend (DSAS 4.9.9 behavior). See SasHooks.RootMotionBlending.</summary>
        public bool BlendRootMotion { get; set; } = true;
        /// <summary>Viewport lighting like DSAS 4.9.9 (side light, ambient x1, no SSS wrap). See SasHooks.ApplyLightingPreset.</summary>
        public bool Lighting499 { get; set; } = true;
        /// <summary>Version of the skybox/cubemap preset already applied once (DSAS keeps the user's later choice in its config).</summary>
        public int SkyboxPresetVersion { get; set; }
        /// <summary>
        /// 1 = DSAS's "Use Old Action Select Behavior" was switched on once (DSAS 4.9.9: one click on any block selects it
        /// and starts the drag/resize). DSAS keeps the user's later choice (Action Graph menu) in its own config.
        /// </summary>
        public int GraphSelectPresetVersion { get; set; }
        /// <summary>Toolbox [Lighting] values DSAS does not save itself (see ViewportLightingStore). Null = never changed.</summary>
        public Dictionary<string, float>? ViewportLighting { get; set; }

        /// <summary>TAE graph: while scrubbing the time cursor, scroll so the playhead stays centered (see <see cref="ScrubFollow"/>).</summary>
        /// <summary>TAE graph: block text runs past short blocks up to the next block on the row (DSAS 4.9.9). Action Graph menu.</summary>
        public bool GraphTextOverflow { get; set; } = true;
        /// <summary>TAE graph row height in pixels (DSAS: 16). Ctrl+Shift+wheel over the graph; block and row texts scale with it.</summary>
        public float GraphRowHeight { get; set; } = 16f;
        /// <summary>While actions are selected in the TAE graph, the other blocks and the background are darkened.</summary>
        public bool GraphDimUnselected { get; set; } = true;
        /// <summary>TAE graph background (RGB 0..1) behind the rows; null = DSAS 5's (whatever is behind the graph). Action Graph → Background.</summary>
        public float[]? GraphBackground { get; set; }
        /// <summary>TAE graph: opacity of the black stripe on every other row (DSAS: 0.3).</summary>
        public float GraphRowStripe { get; set; } = 0.3f;
        /// <summary>TAE graph: colored strip on blocks that differ from the game's anibnd (modified / added). See <see cref="TaeVanilla"/>.</summary>
        public bool GraphMarkVanillaChanges { get; set; } = true;
        /// <summary>TAE graph "Clean Look": rounded corners, event name bright and values dimmer (<see cref="GraphStyle"/>). Colors: <see cref="GraphBlockColorsByKind"/>.</summary>
        public bool GraphCleanLook { get; set; } = true;
        /// <summary>TAE graph block colors: true = by event kind (<see cref="GraphStyle"/>), false = DSAS's default (one blue for every block).</summary>
        public bool GraphBlockColorsByKind { get; set; }
        /// <summary>Throws window: partsbnd files (parts/) that make up the player c0000, whose chrbnd only has the skeleton.</summary>
        public string ThrowPlayerParts { get; set; } = "fc_m_0100 hd_m_9110 bd_m_9000 am_m_9000 lg_m_9000";
        /// <summary>Throws window: weapon partsbnds the player c0000 holds, right hand then left (WP_A_0300 = the katana).</summary>
        public string ThrowPlayerWeapons { get; set; } = "WP_A_0300 WP_A_0730";
        /// <summary>Throws window: turn the other character 180° (when the pair faces the wrong way).</summary>
        public bool ThrowTurnPartner { get; set; }
        /// <summary>Combo Player: cut a step where an ActivateJumpTableEarly (TAE 300) opens its cancel window early (Smithbox rule).</summary>
        public bool ComboApplyEarlyCancels { get; set; } = true;
        /// <summary>Root Motion window: draw the selected anim's root path (and its markers) in the viewport.</summary>
        public bool ShowRootPath { get; set; } = true;
        /// <summary>Root Motion window: draw the Lua distance rings of the selected anim in the viewport.</summary>
        public bool ShowDistanceRings { get; set; } = true;
        public bool CenterPlayheadWhileScrubbing { get; set; } = false; // renamed from FollowPlayheadWhileScrubbing so the new default (off, DSAS 4.9.9 drag) applies
        /// <summary>
        /// TAE graph: use DSAS 5.0's "Relative Timeline Scrub" (mouse is warped onto the playhead, the graph re-centers on it
        /// every frame). Off by default: DSAS 5.0 ships it on, and it overrides both the 4.9.9 drag and our centering mode.
        /// DSAS's own <c>NewRelativeTimelineScrubEnabled</c> config value is ignored (existing configs all say true).
        /// </summary>
        public bool UseDsasRelativeScrub { get; set; } = false;

        /// <summary>
        /// Per-user data folder. <c>SOULSAISTUDIO_USERDATA</c> overrides it (used by UI tests so they never touch the
        /// real profile; note <see cref="Environment.GetFolderPath"/> ignores the APPDATA variable).
        /// </summary>
        public static string UserDataDir =>
            Environment.GetEnvironmentVariable("SOULSAISTUDIO_USERDATA") is { Length: > 0 } dir ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SoulsAiStudio");

        public static string StorePath => Path.Combine(UserDataDir, "settings.json");

        public static SasSettings Load()
        {
            try
            {
                if (File.Exists(StorePath))
                    return JsonSerializer.Deserialize<SasSettings>(File.ReadAllText(StorePath)) ?? new SasSettings();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            return new SasSettings();
        }

        public void Save()
        {
            try { AtomicFile.WriteAllText(StorePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        /// <summary>Best guess for the Sekiro install folder (default Steam library).</summary>
        public static string GuessGameDir()
        {
            string steam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Steam", "steamapps", "common", "Sekiro");
            return Directory.Exists(steam) ? steam : "";
        }
    }
}
