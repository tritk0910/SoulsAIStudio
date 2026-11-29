#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using ImGuiNET;
using SoulsAiStudio.Core.Project;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Add AI Scripts" (Project panel): the New Project wizard's script list for the open project. Lists every Lua script in
    /// the mod's and the game's luabnds (mod first) and adds the ticked ones to the project; already added ones are shown
    /// ticked and greyed out.
    /// </summary>
    public sealed class AddScriptsWindow
    {
        public const string WindowName = "Add AI Scripts##sas_add_scripts";

        private readonly SasApp _app;
        private bool _open;
        private Task<(List<ScriptCandidate> Scripts, List<string> Errors)>? _scan;
        private CancellationTokenSource? _cts;
        private List<ScriptCandidate> _candidates = new();
        private List<string> _errors = new();
        private readonly HashSet<ScriptCandidate> _selected = new();
        private string _filter = "";
        private bool _battleOnly = true;
        private bool _editedOnly;
        private bool _focusFilter;
        /// <summary>Other mod folder the list comes from (its scripts are added view only); null = this project's mod.</summary>
        private string? _sourceMod;
        private List<string>? _otherMods;

        public AddScriptsWindow(SasApp app) => _app = app;

        public bool IsOpen => _open;

        public void Open(string? filter = null)
        {
            _open = true;
            _focusFilter = true;
            _otherMods = null; // re-list the mods folder on each open
            if (filter != null) _filter = filter;
            if (_scan == null) StartScan(); // rescan each time: the mod may have new luabnds
        }

        private void StartScan()
        {
            var session = _app.Session;
            if (session == null) return;
            _cts?.Cancel();
            var cts = _cts = new CancellationTokenSource();
            string? other = _sourceMod;
            var catalog = other == null ? session.Catalog : session.CatalogForMod(other);
            _candidates = new List<ScriptCandidate>();
            _scan = Task.Run(() =>
            {
                var r = catalog.Scan(cts.Token);
                // Another mod: only what that mod has itself (the game's scripts are added from this project's list).
                if (other != null) r.Scripts.RemoveAll(c => c.Source == LuabndSource.Game);
                return r;
            });
        }

        private void PollScan()
        {
            if (_scan is not { IsCompleted: true } t) return;
            _scan = null;
            if (t.IsCompletedSuccessfully)
            {
                _candidates = t.Result.Scripts.OrderBy(c => c.IsBytecode).ThenBy(c => c.Luabnd).ThenBy(c => c.FileName).ToList();
                _errors = t.Result.Errors;
                _selected.RemoveWhere(s => !_candidates.Contains(s));
            }
            else if (!t.IsCanceled) _errors = new List<string> { t.Exception?.GetBaseException().Message ?? "Scan failed" };
        }

        /// <returns>True when the window has focus.</returns>
        public bool Build()
        {
            var project = _app.Project;
            if (project == null) { _open = false; _cts?.Cancel(); return false; }
            PollScan();
            if (!_open) return false;
            var vp = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(vp.WorkPos + vp.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
            ImGui.SetNextWindowSize(new Vector2(760, 520), ImGuiCond.FirstUseEver);
            bool visible = Theme.BeginOpaque(WindowName, ref _open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking);
            bool focused = false;
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                var inProject = project.Scripts.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

                BuildSourcePicker(project);
                if (_sourceMod == null)
                    ImGui.TextDisabled("Scripts of the mod's and the game's luabnds (the mod's copy wins). Tick the ones to add to this project.");
                else
                    ImGui.TextColored(Theme.Warn, $"Scripts of \"{Path.GetFileName(_sourceMod)}\" are added VIEW ONLY: you can read, search and copy from them, never save them.");
                ImGui.SetNextItemWidth(260);
                if (_focusFilter) { ImGui.SetKeyboardFocusHere(); _focusFilter = false; }
                ImGui.InputTextWithHint("##sas_add_filter", "Filter (e.g. 540, m11_02)", ref _filter, 64);
                ImGui.SameLine(); ImGui.Checkbox("Battle scripts only", ref _battleOnly);
                ImGui.SameLine(); ImGui.Checkbox("Edited (plain text) only", ref _editedOnly);
                ImGui.SameLine();
                ImGui.BeginDisabled(_scan != null);
                if (ImGui.Button(_scan != null ? "Scanning..." : "Rescan")) StartScan();
                ImGui.EndDisabled();
                foreach (string e in _errors.Take(3)) ImGui.TextColored(Theme.Warn, e.Replace("%", "%%"));

                float tableH = ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() - 4;
                BuildTable(inProject, Math.Max(120, tableH));

                int n = _selected.Count(c => !inProject.Contains(Key(c)));
                ImGui.BeginDisabled(n == 0);
                if (ImGui.Button(n == 0 ? "Add" : $"Add {n} script{(n == 1 ? "" : "s")}")) Add(project, inProject);
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (ImGui.Button("Close")) _open = false;
                if (_scan != null) { ImGui.SameLine(); ImGui.TextDisabled("Reading luabnds..."); }
            }
            finally { ImGui.End(); }
            if (!_open) _selected.Clear();
            return focused;
        }

        private string Key(ScriptCandidate c) => c.ToProjectScript(sourceMod: _sourceMod).Key;

        private const string ThisMod = "This project's mod (and the game)";

        /// <summary>Where the list comes from: this project's mod, or another mod folder (view only).</summary>
        private void BuildSourcePicker(SasProject project)
        {
            _otherMods ??= OtherModFolders(project);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Source");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(320);
            string current = _sourceMod == null ? ThisMod : Path.GetFileName(_sourceMod) + " (other mod, view only)";
            if (ImGui.BeginCombo("##sas_add_source", current))
            {
                if (ImGui.Selectable(ThisMod, _sourceMod == null)) SetSource(null);
                foreach (string m in _otherMods)
                    if (ImGui.Selectable($"{Path.GetFileName(m)}##{m}", string.Equals(m, _sourceMod, StringComparison.OrdinalIgnoreCase))) SetSource(m);
                ImGui.Separator();
                if (ImGui.Selectable("Other mod folder...")) BrowseMod();
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Pick another Mod Engine mod (a folder with a script\\ folder) to read its AI scripts.\n" +
                                 "They open read-only: nothing is ever written to that mod or saved from it.");
            if (_sourceMod != null) { ImGui.SameLine(); ImGui.TextDisabled(_sourceMod.Replace("%", "%%")); }
        }

        private void SetSource(string? mod)
        {
            if (string.Equals(mod, _sourceMod, StringComparison.OrdinalIgnoreCase)) return;
            _sourceMod = mod;
            _selected.Clear();
            _errors = new List<string>();
            StartScan();
        }

        private void BrowseMod()
        {
            DSAnimStudio.Main.MainThreadLazyDispatch(() =>
            {
                using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Mod folder to read AI scripts from (view only)", UseDescriptionForTitle = true };
                if (_app.Project is { } p && Directory.GetParent(Full(p.ModDir.Length > 0 ? p.ModDir : p.GameDir)) is { } parent) dlg.InitialDirectory = parent.FullName;
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                string dir = Full(dlg.SelectedPath);
                if (Path.GetFileName(dir).Equals("script", StringComparison.OrdinalIgnoreCase)) dir = Path.GetDirectoryName(dir)!; // picked mod\script
                if (_app.Project is { } proj && IsProjectFolder(proj, dir)) { SetSource(null); return; }
                if (!Directory.Exists(Path.Combine(dir, "script")))
                {
                    _app.Notify($"{Path.GetFileName(dir)} has no script folder: pick the mod folder (the one with script\\, chr\\, ...).");
                    return;
                }
                if (_otherMods != null && !_otherMods.Contains(dir, StringComparer.OrdinalIgnoreCase)) _otherMods.Add(dir);
                SetSource(dir);
            });
        }

        private static string Full(string dir) => Path.GetFullPath(dir).TrimEnd('\\', '/');

        private static bool IsProjectFolder(SasProject p, string dir) =>
            (p.ModDir.Length > 0 && string.Equals(Full(p.ModDir), dir, StringComparison.OrdinalIgnoreCase))
            || (p.GameDir.Length > 0 && string.Equals(Full(p.GameDir), dir, StringComparison.OrdinalIgnoreCase));

        /// <summary>Mod folders next to this project's mod and in the game's <c>mods\</c> folder that have a <c>script\</c> folder.</summary>
        private static List<string> OtherModFolders(SasProject p)
        {
            var roots = new List<string>();
            if (p.ModDir.Length > 0 && Directory.GetParent(Full(p.ModDir)) is { } parent) roots.Add(parent.FullName);
            if (p.GameDir.Length > 0) roots.Add(Path.Combine(p.GameDir, "mods"));
            var result = new List<string>();
            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string d in Directory.EnumerateDirectories(root))
                    {
                        string full = Full(d);
                        if (IsProjectFolder(p, full) || !Directory.Exists(Path.Combine(full, "script"))) continue;
                        if (!result.Contains(full, StringComparer.OrdinalIgnoreCase)) result.Add(full);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        private void BuildTable(HashSet<string> inProject, float height)
        {
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable;
            if (!ImGui.BeginTable("##sas_add_candidates", 5, flags, new Vector2(0, height))) return;
            try
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 24);
                ImGui.TableSetupColumn("Script", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Luabnd", ImGuiTableColumnFlags.WidthFixed, 130);
                ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthFixed, 120);
                ImGui.TableSetupColumn("Format", ImGuiTableColumnFlags.WidthFixed, 90);
                ImGui.TableHeadersRow();
                foreach (var c in Visible())
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    bool already = inProject.Contains(Key(c));
                    bool sel = already || _selected.Contains(c);
                    ImGui.BeginDisabled(already);
                    if (ImGui.Checkbox($"##{c.Luabnd}{c.EntryPath}", ref sel))
                    {
                        if (sel) _selected.Add(c); else _selected.Remove(c);
                    }
                    ImGui.EndDisabled();
                    ImGui.TableNextColumn();
                    if (already) { ImGui.TextDisabled(c.FileName); ImGui.SameLine(); ImGui.TextDisabled("(in project)"); }
                    else ImGui.TextUnformatted(c.FileName);
                    ImGui.TableNextColumn(); ImGui.TextDisabled(c.Luabnd);
                    ImGui.TableNextColumn(); ImGui.TextDisabled(c.Source switch
                    {
                        LuabndSource.ModUnpacked => "mod (unpacked)",
                        LuabndSource.ModPacked => "mod",
                        _ => "game",
                    });
                    ImGui.TableNextColumn();
                    if (c.IsBytecode) ImGui.TextDisabled("bytecode"); else ImGui.TextColored(Theme.Ok, "plain text");
                }
            }
            finally { ImGui.EndTable(); }
        }

        private IEnumerable<ScriptCandidate> Visible()
        {
            string f = _filter.Trim();
            return _candidates.Where(c =>
                (!_battleOnly || c.Kind == "battle") &&
                (!_editedOnly || !c.IsBytecode) &&
                (f.Length == 0 || c.FileName.Contains(f, StringComparison.OrdinalIgnoreCase)
                               || c.Luabnd.Contains(f, StringComparison.OrdinalIgnoreCase)));
        }

        private void Add(SasProject project, HashSet<string> inProject)
        {
            var added = _selected.Where(c => !inProject.Contains(Key(c)))
                .OrderBy(c => c.Luabnd).ThenBy(c => c.FileName).Select(c => c.ToProjectScript(sourceMod: _sourceMod)).ToList();
            if (added.Count == 0) return;
            project.Scripts.AddRange(added);
            _selected.Clear();
            _app.SaveProjectUiState();
            _app.OpenScript(added[0]);
            _app.Layout.FocusEditorTabFrames = 10; // show it (the editor tab may be behind Graph)
            _app.Notify(added.Count == 1 ? $"Added {added[0].FileName} to the project" : $"Added {added.Count} scripts to the project");
            _open = false;
        }
    }
}
