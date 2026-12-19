#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ImGuiNET;
using SoulsAiStudio.Core.Anim.Behavior;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Behavior (HKB)" window: SDT-HKB-Duplicator by Ionian (MIT) inside the app, on the loaded character's behbnd
    /// (binary .hkx or hktagfile XML, no conversion needed). Add a variation / a branch / a new state from a clip, the
    /// NPC attack batch, and binding attack speed to a variable. Preview first; Apply writes into the mod folder
    /// (backed up, and the last change can be undone here).
    /// </summary>
    public sealed class BehaviorWindow
    {
        public const string WindowName = "Behavior (HKB)##sas_behavior";
        private readonly SasApp _app;
        public bool IsOpen;
        private bool _focus;

        // what is loaded
        private BehaviorLocations? _loc;
        private string? _locFor;
        private Task<Loaded>? _loading;
        private Loaded? _loaded;
        private string? _loadError;

        private sealed record Loaded(string Key, BehaviorInputs Inputs, string Entry, string Format, string Compression, bool IsPlayer, List<string> Clips, HkbGraph Graph);

        // duplicate
        private string _clipFilter = "";
        private string _sourceClip = "";
        private List<HkbChain> _chains = new();
        private string? _chainsFor;
        private string? _chainsError;
        private int _chainIndex;
        private HkbEditMode _mode = HkbEditMode.Variation;
        private string _newClip = "", _animName = "", _newName = "";
        private bool _animNameEdited;
        private bool _editHks = true;

        // batch
        private string _prefix = "Attack", _offsets = "a000, a100", _variable = "AnimationPlaybackSpeed";
        private int _source = 3000, _start = 3000, _end = 3109;

        // results
        private Task<(List<string> Log, bool Wrote)>? _running;
        private List<string> _log = new();

        public BehaviorWindow(SasApp app) => _app = app;

        public void Open()
        {
            IsOpen = true;
            _focus = true;
        }

        /// <summary>Opens with a request filled in (from Animation Slots → Add).</summary>
        public void Open(HkbRequest request)
        {
            Open();
            _sourceClip = request.SourceClip;
            _clipFilter = request.SourceClip;
            _chainsFor = null;
            _chainIndex = request.ChainIndex;
            _mode = request.Mode;
            _newClip = request.NewClip;
            _animName = request.AnimationName;
            _animNameEdited = true;
            _newName = request.NewName ?? "";
            _editHks = request.EditHks;
        }

        public bool Build()
        {
            if (!IsOpen) return false;
            ImGui.SetNextWindowSize(new Vector2(700, 640), ImGuiCond.FirstUseEver);
            if (_focus) { ImGui.SetNextWindowFocus(); _focus = false; }
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                if (!EnsureLoaded()) return focused;
                var l = _loaded!;
                ImGui.PushTextWrapPos(0);
                ImGui.TextDisabled($"{Path.GetFileName(_loc!.Behbnd)} → {l.Entry} ({l.Format}, {l.Compression}). Writes to {_loc.BehbndTarget}.");
                if (!string.Equals(Path.GetFullPath(_loc.Behbnd), Path.GetFullPath(_loc.BehbndTarget), StringComparison.OrdinalIgnoreCase))
                    ImGui.TextDisabled("Read from the game folder; applying creates the mod's copy.");
                ImGui.PopTextWrapPos();
                if (ImGui.BeginTabBar("##sas_beh_tabs"))
                {
                    if (ImGui.BeginTabItem("Duplicate")) { DrawDuplicate(l); ImGui.EndTabItem(); }
                    if (ImGui.BeginTabItem("Batch: NPC Attacks")) { DrawBatch(); ImGui.EndTabItem(); }
                    ImGui.EndTabBar();
                }
                DrawFooter();
            }
            finally { ImGui.End(); }
            return focused;
        }

        private static void Tip(string s) { if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.Replace("%", "%%")); }

        // ------------------------------------------------------------------ loading

        /// <summary>Locates and (in the background) reads the loaded character's behavior. False while not ready.</summary>
        private bool EnsureLoaded()
        {
            string? anibnd = _app.Bridge.LoadedAnibnd;
            if (anibnd == null) { ImGui.TextDisabled("Load a character first."); return false; }
            if (_locFor != anibnd || _loc == null && DateTime.UtcNow.Second % 5 == 0)
            {
                _locFor = anibnd;
                _loc = _app.Behavior.Locate();
                _loaded = null;
                _loading = null;
                _loadError = null;
            }
            if (_loc == null)
            {
                ImGui.TextColored(Theme.Warn, $"No {_app.Behavior.ChrName}.behbnd.dcx in the mod or game chr folder.");
                return false;
            }
            if (_loading == null && (_loaded == null || !IsCurrent(_loaded)))
            {
                var loc = _loc;
                _loading = Task.Run(() =>
                {
                    var inputs = _app.Behavior.Read(loc);
                    var binder = BehaviorBinder.Read(inputs.Behbnd);
                    var graph = binder.LoadGraph();
                    return new Loaded(Key(loc), inputs, binder.EntryName.Replace('/', '\\').Split('\\')[^1], graph.FormatName, binder.CompressionName, binder.IsPlayer, graph.ClipNames().ToList(), graph);
                });
            }
            if (_loading != null && _loading.IsCompleted)
            {
                if (_loading.IsFaulted) _loadError = _loading.Exception!.GetBaseException().Message;
                else { _loaded = _loading.Result; _loadError = null; _chainsFor = null; }
                _loading = null;
            }
            if (_loadError != null) { ImGui.TextColored(Theme.Error, _loadError.Replace("%", "%%")); return false; }
            if (_loaded == null) { ImGui.TextDisabled("Reading the behavior..."); return false; }
            return true;
        }

        private static string Key(BehaviorLocations loc) => $"{loc.Behbnd}@{(File.Exists(loc.Behbnd) ? File.GetLastWriteTimeUtc(loc.Behbnd).Ticks : 0)}";

        private bool IsCurrent(Loaded l) => _loc != null && l.Key == Key(_loc);

        // ------------------------------------------------------------------ duplicate

        private static readonly Regex AnimFromClip = new(@"^(a\d+_\d+)", RegexOptions.CultureInvariant);

        private void DrawDuplicate(Loaded l)
        {
            ImGui.TextDisabled("1. Clip to copy (ClipGenerator name, usually the animation id: a000_003000_hkx_AutoSet_00, a050_300040)");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##beh_filter", "type to search", ref _clipFilter, 128);
            var matches = l.Clips.Where(c => c.Contains(_clipFilter.Trim(), StringComparison.OrdinalIgnoreCase)).Take(300).ToList();
            if (ImGui.BeginListBox("##beh_clips", new Vector2(-1, 110)))
            {
                foreach (string c in matches)
                    if (ImGui.Selectable(c, c == _sourceClip))
                    {
                        _sourceClip = c;
                        _chainsFor = null;
                        _chainIndex = 0;
                    }
                ImGui.EndListBox();
            }
            if (_sourceClip.Length == 0) { ImGui.TextDisabled("Pick a clip."); return; }

            if (_chainsFor != _sourceClip)
            {
                _chainsFor = _sourceClip;
                try { _chains = new HkbDuplicator(l.Graph).FindChains(_sourceClip); _chainsError = null; }
                catch (BehaviorException ex) { _chains = new(); _chainsError = ex.Message; }
                _chainIndex = Math.Clamp(_chainIndex, 0, Math.Max(0, _chains.Count - 1));
                if (!_animNameEdited || _newClip.Length == 0) SuggestNames(l);
            }
            if (_chainsError != null) { ImGui.TextColored(Theme.Warn, _chainsError.Replace("%", "%%")); return; }
            ImGui.PushTextWrapPos(0);
            if (_chains.Count > 1)
            {
                ImGui.TextDisabled("Used in:");
                for (int i = 0; i < _chains.Count; i++)
                    if (ImGui.RadioButton(_chains[i].Describe() + $"##chain{i}", _chainIndex == i)) _chainIndex = i;
            }
            else
            {
                ImGui.TextDisabled(_chains[0].Describe().Replace("%", "%%"));
            }
            ImGui.PopTextWrapPos();
            var chain = _chains[_chainIndex];

            ImGui.Spacing();
            ImGui.TextDisabled("2. What to add");
            ModeRadio("Add a variation", HkbEditMode.Variation, chain.Cmsg != null, "A new clip in the same CMSG (another aXXX offset of the same animation: a105_316020 → a106_316020).");
            ModeRadio("Add a branch to the selector", HkbEditMode.Branch, chain.BranchSelector != null, "A new CMSG + clip next to the existing ones in the selector (HangMoveB next to HangMoveL / HangMoveR). Your HKS picks it by index.");
            ModeRadio("Create a new state", HkbEditMode.NewState, true, "A copy of the whole state with its own event W_<name>, wildcard transition and .txt entries (AltHangMove from HangMove, Attack3120 from Attack3005).");

            ImGui.Spacing();
            ImGui.TextDisabled("3. Names");
            ImGui.SetNextItemWidth(320);
            if (ImGui.InputText("New ClipGen name##beh", ref _newClip, 128) && !_animNameEdited && AnimFromClip.Match(_newClip) is { Success: true } m) _animName = m.Groups[1].Value;
            ImGui.SetNextItemWidth(320);
            if (ImGui.InputText("New animationName##beh", ref _animName, 64)) _animNameEdited = true;
            Tip("The .hkx the clip plays (a000_013810). Filled in from the ClipGen name.");
            if (_mode == HkbEditMode.Branch)
            {
                ImGui.SetNextItemWidth(320);
                ImGui.InputText("New branch name##beh", ref _newName, 64);
                Tip("The new CMSG is named <branch name>_CMSG.");
            }
            else if (_mode == HkbEditMode.NewState)
            {
                ImGui.SetNextItemWidth(320);
                ImGui.InputText("New state name##beh", ref _newName, 64);
                Tip("Names the event (W_<name>), the state, its CMSG and (player) the HKS functions.");
                if (l.IsPlayer) ImGui.Checkbox("Also update c0000_cmsg.hks", ref _editHks);
            }

            var req = new HkbRequest(_mode, _sourceClip, _newClip.Trim(), _animName.Trim(), _newName.Trim(), _editHks, _chainIndex);
            var problems = BehaviorEdit.Validate(req);
            foreach (string p in problems) ImGui.TextColored(Theme.Warn, p.Replace("%", "%%"));
            ImGui.Spacing();
            ImGui.BeginDisabled(problems.Count > 0 || _running != null);
            if (ImGui.Button("Preview")) Start(i => BehaviorEdit.Run(i, req), write: false, Describe(req));
            ImGui.SameLine();
            if (ImGui.Button("Apply")) Start(i => BehaviorEdit.Run(i, req), write: true, Describe(req));
            ImGui.EndDisabled();
        }

        private static string Describe(HkbRequest r) => r.Mode switch
        {
            HkbEditMode.Variation => $"variation {r.NewClip}",
            HkbEditMode.Branch => $"branch {r.NewName}",
            _ => $"state {r.NewName}",
        };

        private void ModeRadio(string label, HkbEditMode mode, bool enabled, string tip)
        {
            if (!enabled && _mode == mode) _mode = HkbEditMode.NewState;
            ImGui.BeginDisabled(!enabled);
            if (ImGui.RadioButton(label, _mode == mode)) _mode = mode;
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(enabled ? tip : tip + "\n\nNot available for this clip.");
        }

        /// <summary>Default names: the next offset for a variation, the same id + 10 for a new state.</summary>
        private void SuggestNames(Loaded l)
        {
            var m = Regex.Match(_sourceClip, @"^a(\d+)_(\d+)(.*)$");
            _animNameEdited = false;
            if (!m.Success) { _newClip = _sourceClip + "_2"; _animName = ""; return; }
            int number = int.Parse(m.Groups[2].Value);
            string width = new('0', m.Groups[2].Value.Length);
            _newClip = $"a{m.Groups[1].Value}_{(number + 10).ToString(width)}{m.Groups[3].Value}";
            _animName = AnimFromClip.Match(_newClip).Groups[1].Value;
            if (_chains.Count > 0) _newName = NewAnimBehaviorPlan.StateName(l.Graph.NameOf(_chains[0].StateInfo), number, number + 10);
        }

        // ------------------------------------------------------------------ batch

        private void DrawBatch()
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextDisabled("Fills in the generic NPC attack states: every missing <prefix>N is copied from the source state (CMSG, one clip per offset, wildcard transition), " +
                               "existing states get the offsets they're missing. Running it again changes nothing. You still need the animations in the anibnd.");
            ImGui.PopTextWrapPos();
            ImGui.SetNextItemWidth(160); ImGui.InputText("State prefix##beh", ref _prefix, 32);
            ImGui.SetNextItemWidth(160); ImGui.InputInt("Copy from (source number)##beh", ref _source);
            ImGui.SetNextItemWidth(160); ImGui.InputInt("From##beh", ref _start);
            ImGui.SetNextItemWidth(160); ImGui.InputInt("To##beh", ref _end);
            ImGui.SetNextItemWidth(160); ImGui.InputText("Offsets##beh", ref _offsets, 64);
            Tip("Comma-separated: a000, a100, a101");
            var offsets = _offsets.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var spec = new HkbAttackRange(_prefix.Trim(), _source, _start, _end, offsets);
            var problems = spec.Validate();
            foreach (string p in problems) ImGui.TextColored(Theme.Warn, p.Replace("%", "%%"));
            ImGui.BeginDisabled(problems.Count > 0 || _running != null);
            if (ImGui.Button("Preview##batch")) Start(i => BehaviorEdit.Run(i, spec), write: false, spec.Describe());
            ImGui.SameLine();
            if (ImGui.Button("Run##batch")) Start(i => BehaviorEdit.Run(i, spec), write: true, spec.Describe());
            ImGui.EndDisabled();

            ImGui.Separator();
            ImGui.TextDisabled("Bind animation speed");
            ImGui.PushTextWrapPos(0);
            ImGui.TextDisabled("Binds every attack clip's playbackSpeed (states <prefix>From..To above) to one float variable, so HKS can change attack speed: SetVariable(\"AnimationPlaybackSpeed\", 1.2). " +
                               "Clips with another binding set are left alone and listed.");
            ImGui.PopTextWrapPos();
            ImGui.SetNextItemWidth(220); ImGui.InputText("Variable##beh", ref _variable, 64);
            var bind = new HkbPlaybackSpeedBinding(_prefix.Trim(), _start, _end, _variable.Trim());
            var bindProblems = bind.Validate();
            foreach (string p in bindProblems) ImGui.TextColored(Theme.Warn, p.Replace("%", "%%"));
            ImGui.BeginDisabled(bindProblems.Count > 0 || _running != null);
            if (ImGui.Button("Preview##bind")) Start(i => BehaviorEdit.Run(i, bind), write: false, bind.Describe());
            ImGui.SameLine();
            if (ImGui.Button("Run##bind")) Start(i => BehaviorEdit.Run(i, bind), write: true, bind.Describe());
            ImGui.EndDisabled();
        }

        // ------------------------------------------------------------------ run / log

        private void Start(Func<BehaviorInputs, BehaviorEditResult> edit, bool write, string description)
        {
            var loc = _loc!;
            _log = new List<string> { write ? "Applying..." : "Preview..." };
            _running = Task.Run(() =>
            {
                try
                {
                    var inputs = _app.Behavior.Read(loc);
                    var r = edit(inputs);
                    var log = new List<string>(r.Log);
                    if (!write)
                    {
                        var notes = new List<string>();
                        var outputs = BehaviorBridge.Outputs(loc, r, inputs, notes);
                        log.AddRange(notes);
                        log.Add(outputs.Count == 0 ? "Nothing to change." : "Will write: " + string.Join(", ", outputs.Select(o => o.Path)));
                        return (log, false);
                    }
                    log.AddRange(_app.Behavior.Write(loc, inputs, r, description));
                    return (log, r.Changed);
                }
                catch (Exception ex) when (ex is BehaviorException or IOException or UnauthorizedAccessException)
                {
                    return (new List<string> { "ERROR: " + ex.Message, "Nothing was written." }, false);
                }
            });
        }

        private void DrawFooter()
        {
            if (_running != null && _running.IsCompleted)
            {
                var (log, wrote) = _running.IsFaulted ? (new List<string> { "ERROR: " + _running.Exception!.GetBaseException().Message }, false) : _running.Result;
                _log = log;
                _running = null;
                if (wrote)
                {
                    _loaded = null; // re-read what was written
                    _app.Notify("Behavior updated. Reload the character in the game (or restart it) to use it.");
                }
            }
            ImGui.Separator();
            string? undo = _app.Behavior.UndoDescription;
            ImGui.BeginDisabled(undo == null || _running != null);
            if (ImGui.Button(undo != null ? $"Undo last behavior change ({undo})" : "Undo last behavior change"))
            {
                try { _log = new List<string> { _app.Behavior.UndoLast() }; _loaded = null; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log = new List<string> { "ERROR: " + ex.Message }; }
            }
            ImGui.EndDisabled();
            Tip("Puts back the files the last Apply / Run wrote. The project's backups folder also keeps a copy of every file before it was written.");
            if (_log.Count == 0) return;
            if (ImGui.BeginChild("##beh_log", new Vector2(-1, -1), true))
            {
                ImGui.PushTextWrapPos(0);
                foreach (string line in _log)
                {
                    if (line.StartsWith("ERROR", StringComparison.Ordinal)) ImGui.TextColored(Theme.Error, line.Replace("%", "%%"));
                    else if (line.Contains("WARNING", StringComparison.Ordinal)) ImGui.TextColored(Theme.Warn, line.Replace("%", "%%"));
                    else ImGui.TextUnformatted(line);
                }
                ImGui.PopTextWrapPos();
                if (ImGui.SmallButton("Copy log")) ImGui.SetClipboardText(string.Join(Environment.NewLine, _log));
            }
            ImGui.EndChild();
        }
    }
}
