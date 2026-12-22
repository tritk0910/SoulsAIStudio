// The File menu items for animation files, config and exit call the same DS Anim Studio code as its own File menu
// (ImguiOSD/MenuBar.000.File.cs, GPLv3, Meowmaritus); only the layout is new.
#nullable enable
using System;
using System.IO;
using DSAnimStudio;
using DSAnimStudio.ImguiOSD;
using ImGuiNET;

namespace SoulsAiStudio.App
{
    public sealed partial class SasApp
    {
        /// <summary>
        /// The File menu, in place of DS Anim Studio's: project, save, animation files, in-game reload, then the rarely
        /// used options in a submenu. True when it was built (DSAS's own File menu is then skipped).
        /// </summary>
        public bool BuildFileMenu(ref bool anyItemFocused, ref bool isAnyMenuExpanded)
        {
            if (!ImGui.BeginMenu("File")) return true;
            isAnyMenuExpanded = true;
            var tae = zzz_DocumentManager.CurrentDocument?.EditorScreen;
            bool fileOpen = tae?.IsFileOpen == true;
            try
            {
                // Project
                if (ImGui.MenuItem("New Project...")) ShowNewProjectWizard();
                if (ImGui.MenuItem("Open Project...")) BrowseAndOpenProject();
                if (ImGui.BeginMenu("Recent Projects", Recent.Paths.Count > 0))
                {
                    foreach (string p in Recent.Paths)
                        if (ImGui.MenuItem(Path.GetFileNameWithoutExtension(p), "", false, File.Exists(p))) OpenProject(p);
                    ImGui.Separator();
                    if (ImGui.MenuItem("Clear Recent Projects")) Recent.Clear();
                    ImGui.EndMenu();
                }
                if (ImGui.MenuItem("Start Screen")) ShowStartScreen();
                if (ImGui.MenuItem("Add AI Scripts...", "", false, Session != null)) _addScripts.Open();
                if (ImGui.MenuItem("Close Project", "", false, Session != null)) CloseProject();

                // Save
                ImGui.Separator();
                string anibndName = Bridge.LoadedAnibnd is { } a ? Path.GetFileName(a) : "anibnd";
                if (ImGui.MenuItem($"Save Animations ({anibndName})", "Ctrl+S", false, fileOpen && tae!.IsModified))
                    Main.MainThreadLazyDispatch(() => tae!.SaveCurrentFile());
                Tip("Writes the loaded character's anibnd (TAE and HKX) into the mod folder, after a backup.\nCtrl+S saves this when the Graph or the viewport has focus.");
                if (ImGui.MenuItem("Save Script", "Ctrl+S", false, _editor.ActiveIsDirty)) _editor.SaveActive();
                Tip("Ctrl+S saves the script when the Lua Editor has focus.");
                if (ImGui.MenuItem($"Save All Scripts ({_editor.DirtyCount})", "", false, _editor.DirtyCount > 0)) _editor.SaveAll();

                // Animation files (DSAS)
                ImGui.Separator();
                if (ImGui.MenuItem("Open Animation File...")) Main.MainThreadLazyDispatch(() => zzz_DocumentManager.RequestFileOpenBrowse = true);
                Tip("Open a character's anibnd (or another TAE container) without a project.");
                if (ImGui.MenuItem("Open From Packed Game Data Archives..."))
                    Main.MainThreadLazyDispatch(() => zzz_DocumentManager.RequestOpenFromPackedGameDataArchives = true);
                RecentAnimationFiles();
                if (ImGui.MenuItem("Reload GameParam and FMGs", "", false, fileOpen))
                    zzz_DocumentManager.CurrentDocument.LoadingTaskMan.DoLoadingTask("FileReloadGameParam", "Reloading GameParam and FMGs...", _ =>
                    {
                        zzz_DocumentManager.CurrentDocument.GameRoot.ReloadParams();
                        zzz_DocumentManager.CurrentDocument.GameRoot.ReloadFmgs();
                        tae!.Graph?.ViewportInteractor?.CurrentModel?.RescanNpcParams();
                        tae.Graph?.ViewportInteractor?.NewScrub();
                        DSAnimStudio.ImguiOSD.Window.Equipment.RequestIndexRefresh = true;
                    }, disableProgressBarByDefault: true);

                // In game
                ImGui.Separator();
                bool canReload = fileOpen && DSAnimStudio.LiveRefresh.RequestFileReload.CanReloadEntity(tae!.Graph?.ViewportInteractor?.CurrentModel?.Name);
                if (ImGui.MenuItem("Force In-game Entity Reload Now", "F5", false, canReload)) tae!.LiveRefresh();
                Tip("Reloads the loaded character in the running game (Sekiro: the chr is reloaded in place).");
                if (tae != null)
                {
                    bool onSave = tae.Config.LiveRefreshOnSave;
                    if (ImGui.MenuItem("Force In-game Entity Reload On Save", "", onSave)) tae.Config.LiveRefreshOnSave = !onSave;
                    Tip("After each anibnd save, reload the character in the running game (when the item above is available).");
                }

                // Options
                ImGui.Separator();
                if (ImGui.BeginMenu("Options"))
                {
                    if (tae != null)
                    {
                        bool backups = tae.Config.ExtensiveBackupsEnabled;
                        if (ImGui.MenuItem("Save New Backup On Every Save", "", backups)) tae.Config.ExtensiveBackupsEnabled = !backups;
                    }
                    bool autoParams = zzz_ParamManagerIns.AutoParamReloadEnabled;
                    if (ImGui.MenuItem("Auto Reload Params When File Is Written To", "", autoParams)) zzz_ParamManagerIns.AutoParamReloadEnabled = !autoParams;
                    bool caching = zzz_GameDataIns.EnableFileCaching;
                    if (ImGui.MenuItem("Enable Game File Caching", "", caching))
                        zzz_GameDataIns.EnableFileCaching = SasHooks.SaveConfigIfChanged(caching, !caching);
                    ImGui.Separator();
                    ImGui.TextDisabled("Config file");
                    bool autosave = !Main.DisableConfigFileAutoSave;
                    if (ImGui.MenuItem("Autosave Config File", "", autosave))
                        Main.DisableConfigFileAutoSave = !SasHooks.SaveConfigIfChanged(autosave, !autosave);
                    if (ImGui.MenuItem("Save Config File")) Main.SaveConfig(isManual: true);
                    if (ImGui.MenuItem("Reload Config File")) Main.LoadConfig(isManual: true);
                    if (ImGui.MenuItem("Reset Config File To Defaults..."))
                        DialogManager.AskYesNo("Reset Config", "Reset entire configuration file to defaults, losing all custom settings?", choice =>
                        {
                            if (choice) Main.MainThreadLazyDispatch(() => Main.ResetConfigToDefault(preserveRecentFilesList: true));
                        }, inputFlags: Dialog.InputFlag.EscapeKeyToCancel | Dialog.InputFlag.TitleBarXToCancel);
                    ImGui.Separator();
                    bool handler = Main.IsProtocolHandlerInstalled();
                    if (ImGui.MenuItem(handler ? "Unregister Protocol Handler" : "Register Protocol Handler"))
                    {
                        if (handler) Main.UnregisterProtocolHandler();
                        else Main.RegisterProtocolHandler();
                    }
                    ImGui.EndMenu();
                }

                ImGui.Separator();
                if (ImGui.MenuItem("Exit"))
                {
                    Main.REQUEST_EXIT_NEXT_IS_AUTOMATIC = false;
                    Main.REQUEST_EXIT = true;
                }
            }
            catch (Exception ex) { ReportError("Menu error", ex); }
            finally { ImGui.EndMenu(); }
            return true;

            static void Tip(string text)
            {
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(text);
            }
        }

        /// <summary>DS Anim Studio's recent anibnd list (Main.Config.RecentFilesList).</summary>
        private static void RecentAnimationFiles()
        {
            if (!ImGui.BeginMenu("Recent Animation Files")) return;
            try
            {
                DSAProj.TaeContainerInfo? picked = null;
                lock (Main.Config._lock_ThreadSensitiveStuff)
                {
                    foreach (var f in Main.Config.RecentFilesList)
                        if (picked == null && ImGui.MenuItem(((DSAProj.TaeContainerInfo)f).GetRecentFileListDispString()))
                            picked = f;
                }
                if (picked != null)
                    Main.MainThreadLazyDispatch(() =>
                    {
                        zzz_DocumentManager.RequestFileOpenRecent = true;
                        zzz_DocumentManager.RequestFileOpenRecent_SelectedFile = picked;
                    });
                ImGui.Separator();
                if (ImGui.MenuItem("Clear Recent Animation Files..."))
                    DialogManager.AskYesNo("Clear Recent Files", "Clear all recent files?", choice =>
                    {
                        if (!choice) return;
                        lock (Main.Config._lock_ThreadSensitiveStuff) Main.Config.RecentFilesList.Clear();
                        Main.SaveConfig();
                    });
            }
            catch (Exception) { } // as DSAS: a bad entry must not break the menu
            finally { ImGui.EndMenu(); }
        }
    }
}
