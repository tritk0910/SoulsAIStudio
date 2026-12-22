#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using DSAnimStudio;
using DSAnimStudio.TaeEditor;
using SoulsAiStudio.Core.Combo;
using SoulsAiStudio.Core.IO;
using SoulsAiStudio.Core.Project;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// The only place our UI calls into DSAS internals (zzz_*, Main.*) for viewing characters
    /// (CLAUDE.md §6 convention 2). Uses the same entry point as DSAS's URI loader / recent-files menu.
    /// </summary>
    public sealed partial class DsasBridge
    {
        /// <summary>Main anibnd currently open in DSAS, or null.</summary>
        public string? LoadedAnibnd => Safe(() => zzz_DocumentManager.CurrentDocument?.EditorScreen?.NewFileContainerName);

        public bool IsLoaded(CharacterFiles files) =>
            LoadedAnibnd is { } p && string.Equals(Path.GetFullPath(p), Path.GetFullPath(files.AnibndPath), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Opens the character's anibnd + chrbnd in DSAS (model, skeleton, animation list, TAE).
        /// For files in the mod folder we pre-write DSAS's <c>_DSAS_WORKSPACE.json</c> next to the anibnd (game dir +
        /// mod dir) so DSAS doesn't ask for the game folder. We never write that file into the game folder.
        /// </summary>
        public void LoadCharacter(CharacterFiles files, string gameDir, string modDir, Action<string>? onLoaded = null)
        {
            // DSAS writes _DSAS_WORKSPACE.json / .dsaproj next to the anibnd it opens (and asks for a workspace), so an
            // anibnd from the game folder would get files written into the game folder. Only mod files and read-only view
            // copies (project cache) are opened.
            if (!files.AnibndFromMod && !files.IsReadOnlyView)
                throw new InvalidOperationException($"{files.ChrId} only exists in the game folder, which is never written to. " +
                                                    "Use \"Copy to mod\" (Project panel) to edit a copy in your mod.");
            // Already open in another DSAS document tab: switch to it instead of opening a duplicate.
            if (TrySwitchToOpenDocument(files.AnibndPath)) { onLoaded?.Invoke(files.ChrId); return; }
            var doc = zzz_DocumentManager.CurrentDocument ?? throw new InvalidOperationException("DSAS has no document to load into.");
            _pendingAnibnd = Path.GetFullPath(files.AnibndPath);
            // DSAS needs Oodle next to its exe for KRAK files; with the game known (Sekiro) its own helper copies the
            // user's local oo2core from the game folder without the "More Info Needed" prompt. Local only, never shipped.
            if (!Main.AnyOodleExists()) Main.TryCopyOodleFromInterroot(gameDir, files.AnibndPath, SoulsAssetPipeline.SoulsGames.SDT);
            string anibndDir = Path.GetDirectoryName(Path.GetFullPath(files.AnibndPath))!;
            string workspaceJson = Path.Combine(anibndDir, "_DSAS_WORKSPACE.json");
            bool canWriteWorkspace = WritePolicy.WhyBlocked(workspaceJson, new[] { gameDir }, modDir) == null;
            if (canWriteWorkspace && !File.Exists(workspaceJson))
                doc.GameRoot.SetInterrootPickerPathsManually(anibndDir, gameDir, modDir, loadLooseParams: false);
            if (canWriteWorkspace || File.Exists(workspaceJson))
                doc.GameRoot.SuppressNextInterrootBrowsePrompt = true;
            if (doc.EditorScreen != null) doc.EditorScreen.SuppressNextModelOverridePrompt = true;

            // DSAS always opens a file in a NEW document tab. Reloading the anibnd that is already open here would leave the old
            // tab behind (two "[SDT]c5400" tabs), so close the old document once the new one is open. With unsaved TAE
            // changes it goes through DSAS's normal close (which asks), unless the user already chose to discard them.
            var old = doc.EditorScreen?.IsFileOpen == true && doc.EditorScreen.NewFileContainerName is { } openName
                      && string.Equals(Path.GetFullPath(openName), Path.GetFullPath(files.AnibndPath), StringComparison.OrdinalIgnoreCase)
                ? doc : null;
            bool discard = DiscardChangesOnNextReload;
            DiscardChangesOnNextReload = false;
            // A reload reads the TAE from the anibnd itself: DSAS would otherwise take it from the .dsaproj it keeps next to
            // the anibnd (its own copy), so changes made to the anibnd by other tools (DSAS 4.9...) never showed up.
            ReadTaeFromAnibndFor = old != null ? Path.GetFullPath(files.AnibndPath) : null;

            var container = new DSAProj.TaeContainerInfo.ContainerAnibnd(files.AnibndPath, files.ChrbndPath ?? "");
            zzz_DocumentManager.RequestFileOpenRecent = true;
            zzz_DocumentManager.RequestFileOpenRecent_SelectedFile = container;
            zzz_DocumentManager.RequestFileOpenRecent_AfterOpenAction += newDoc =>
            {
                if (old != null && newDoc != old && !old.IsDisposed)
                {
                    if (!discard && old.EditorScreen?.IsModified == true) old.RequestClose = true;
                    else old.RequestClose_ForceDelete = true;
                }
                onLoaded?.Invoke(files.ChrId);
            };
        }

        /// <summary>Set before a reload the user confirmed: the old document's unsaved TAE changes are dropped without asking again.</summary>
        public bool DiscardChangesOnNextReload { get; set; }

        /// <summary>Full path of the anibnd whose next open (a reload) reads the TAE from the anibnd, not from its .dsaproj.</summary>
        public string? ReadTaeFromAnibndFor { get; set; }

        /// <summary>DSAS is opening <paramref name="dsaprojPath"/>'s anibnd: true = build the TAE from the anibnd (see <see cref="ReadTaeFromAnibndFor"/>).</summary>
        public bool ShouldReadTaeFromAnibnd(string dsaprojPath) =>
            ReadTaeFromAnibndFor != null
            && string.Equals(Path.GetFullPath(dsaprojPath), ReadTaeFromAnibndFor + DSAProj.EXT, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// After DSAS built the TAE from the anibnd on a reload: copies the animation names (e.g. "slash up") from the old
        /// .dsaproj, since the anibnd has no names. Clears the reload request.
        /// </summary>
        public void AfterTaeFromAnibnd(DSAProj proj, string dsaprojPath, SoulsAssetPipeline.Animation.TAE.Template template, zzz_DocumentIns doc)
        {
            if (!ShouldReadTaeFromAnibnd(dsaprojPath)) return;
            ReadTaeFromAnibndFor = null;
            if (!File.Exists(dsaprojPath)) return;
            var old = new DSAProj(doc);
            old.SAFE_DeserializeFromFile(dsaprojPath, template);
            int named = 0;
            foreach (var category in proj.SAFE_GetAllAnimCategories())
                category.SafeAccessAnimations(list =>
                {
                    foreach (var anim in list)
                    {
                        var prev = old.SAFE_GetFirstAnimationFromFullID(anim.SplitID);
                        string? name = prev?.Info?.DisplayName;
                        if (!string.IsNullOrEmpty(name) && name != anim.Info.DisplayName) { anim.Info.DisplayName = name; named++; }
                    }
                });
            zzz_NotificationManagerIns.PushNotification($"Reloaded the TAE from {Path.GetFileName(ReadTaeFromAnibndForName(dsaprojPath))} (animation names kept: {named}).");
        }

        private static string ReadTaeFromAnibndForName(string dsaprojPath) => dsaprojPath[..^DSAProj.EXT.Length];

        private static readonly System.Reflection.FieldInfo? DocumentsField =
            typeof(zzz_DocumentManager).GetField("Documents", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        private static readonly System.Reflection.FieldInfo? SwitchToField =
            typeof(zzz_DocumentManager).GetField("RequestedDocumentToSwitchTo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

        /// <summary>
        /// If another (not current) DSAS document already has <paramref name="anibndPath"/> open, asks DSAS to switch to it
        /// (same request its own tab click makes). DSAS has no public API for this, hence reflection on two private fields.
        /// </summary>
        private bool TrySwitchToOpenDocument(string anibndPath)
        {
            try
            {
                if (DocumentsField?.GetValue(null) is not List<zzz_DocumentIns> docs || SwitchToField == null) return false;
                string want = Path.GetFullPath(anibndPath);
                var current = zzz_DocumentManager.CurrentDocument;
                zzz_DocumentIns? match = docs.ToList().FirstOrDefault(d => d != null && !d.IsDisposed && d != current
                    && d.EditorScreen?.NewFileContainerName is { } n && string.Equals(Path.GetFullPath(n), want, StringComparison.OrdinalIgnoreCase));
                if (match == null) return false;
                SwitchToField.SetValue(null, match);
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>True if any DSAS document (current or a background tab) has this anibnd open.</summary>
        public bool IsOpenAnywhere(string anibndPath)
        {
            try
            {
                if (DocumentsField?.GetValue(null) is not List<zzz_DocumentIns> docs) return false;
                string want = Path.GetFullPath(anibndPath);
                return docs.ToList().Any(d => d != null && !d.IsDisposed && d.EditorScreen?.NewFileContainerName is { } n
                                              && string.Equals(Path.GetFullPath(n), want, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception) { return false; }
        }

        private string? _pendingAnibnd;

        /// <summary>
        /// DSAS creates a fresh document for each open, so the "skip workspace/model prompts" flags must be set on
        /// that new document. Only applies to loads we requested (workspace json already prepared by us).
        /// </summary>
        public void BeforeOpenRecent(zzz_DocumentIns doc, DSAProj.TaeContainerInfo container)
        {
            if (_pendingAnibnd == null) return;
            string? main = container?.GetMainBinderName();
            if (main == null || !string.Equals(Path.GetFullPath(main), _pendingAnibnd, StringComparison.OrdinalIgnoreCase)) return;
            _pendingAnibnd = null;
            if (File.Exists(Path.Combine(Path.GetDirectoryName(main)!, "_DSAS_WORKSPACE.json")))
                doc.GameRoot.SuppressNextInterrootBrowsePrompt = true;
            if (doc.EditorScreen != null) doc.EditorScreen.SuppressNextModelOverridePrompt = true;
        }

        /// <summary>TAE anim categories of the loaded character with their anim counts (a000 = 0, a100 = 100…), sorted.</summary>
        public IReadOnlyList<(int Category, int Count)> GetAnimCategories()
        {
            try
            {
                var proj = zzz_DocumentManager.CurrentDocument?.EditorScreen?.Proj;
                if (proj == null || zzz_DocumentManager.CurrentDocument?.EditorScreen?.IsFileOpen != true) return Array.Empty<(int, int)>();
                var counts = new SortedDictionary<int, int>();
                foreach (var c in proj.SAFE_GetAllAnimCategories())
                {
                    int n = 0;
                    c.SafeAccessAnimations(list => n = list.Count(a => !a.IS_DUMMY_ANIM));
                    counts[c.CategoryID] = (counts.TryGetValue(c.CategoryID, out int prev) ? prev : 0) + n;
                }
                return counts.Where(kv => kv.Value > 0).Select(kv => (kv.Key, kv.Value)).ToList();
            }
            catch (Exception) { return Array.Empty<(int, int)>(); }
        }

        /// <summary>Selects animation <paramref name="animId"/> (e.g. 3002 → a000_003002) in DSAS's timeline/viewport.</summary>
        /// <summary>Full ID of the animation picked in the TAE editor of the tab in front; null when none.</summary>
        public long? SelectedAnimFullId
        {
            get
            {
                var doc = zzz_DocumentManager.CurrentDocument;
                var ed = doc?.EditorScreen;
                if (ed == null || !ed.IsFileOpen || ed.SelectedAnim is not { IS_DUMMY_ANIM: false } a || ed.Proj is not { } proj) return null;
                return a.SplitID.GetFullID(proj);
            }
        }

        public bool GotoAnim(long animId)
        {
            var doc = zzz_DocumentManager.CurrentDocument;
            if (doc?.EditorScreen == null || !doc.EditorScreen.IsFileOpen) return false;
            if (!doc.EditorScreen.GotoAnimID(SplitAnimID.FromFullID(doc.GameRoot, animId), true, false, out var found) || found == null)
                return false;
            doc.EditorScreen.Graph?.ViewportInteractor?.CancelCombo();
            var cursor = doc.EditorScreen.PlaybackCursor;
            if (cursor != null) { cursor.CurrentTime = 0; cursor.IsPlaying = true; } // play right away (user request)
            return true;
        }

        /// <summary>One combo step as planned: frames StartFrame–EndFrame of TotalFrames (TAE frames), and why it ends there.</summary>
        /// <param name="Warn">The requested cut was not found in the TAE, so the anim plays to its end.</param>
        /// <param name="BlendIn">Frames this anim crossfades in from the previous step (its Blend event; 0 for the first step).</param>
        /// <param name="EarlyCut">The cut is where an ActivateJumpTableEarly (event 300) opens the window, before the window itself.</param>
        public sealed record ComboPlan(int AnimId, float EndFrame, float TotalFrames, string CutReason, bool Missing, float StartFrame = 0, bool Warn = false,
            float BlendIn = 0, bool EarlyCut = false);

        /// <summary>
        /// Cut at an ActivateJumpTableEarly (TAE event 300) that opens the cancel window sooner, as Smithbox's Combo Viewer
        /// does (on by default). Set by SasApp from <see cref="SasSettings.ComboApplyEarlyCancels"/>.
        /// </summary>
        public bool ApplyEarlyCancels { get; set; } = true;

        /// <summary>The steps' plans as one continuous timeline (TAE frames); missing steps are left out.</summary>
        public static SoulsAiStudio.Core.Combo.ComboBake Bake(IReadOnlyList<ComboPlan> plans) =>
            SoulsAiStudio.Core.Combo.ComboTiming.Bake(plans.Where(p => !p.Missing)
                .Select(p => new SoulsAiStudio.Core.Combo.ComboBakeStep(p.AnimId, p.StartFrame, p.EndFrame, p.BlendIn, p.CutReason)).ToList());

        /// <summary>While a combo plays: the step index and the clip frame it shows (TAE frames); null otherwise.</summary>
        public (int Index, float ClipFrame)? ComboPosition
        {
            get
            {
                try
                {
                    var c = zzz_DocumentManager.CurrentDocument?.EditorScreen?.Graph?.ViewportInteractor?.Combo;
                    float snap = TaeExtensionMethods.GetCurrentSnapInterval();
                    if (c == null || snap <= 0 || c.PlaybackState is not (NewCombo.PlaybackStates.Playing or NewCombo.PlaybackStates.Finished)) return null;
                    return (c.CurrentIndex, c.CurrentEntryPlaybackPosition / snap);
                }
                catch (Exception) { return null; }
            }
        }

        /// <summary>
        /// One anim to play and how it ends. ForcedCut/EndFrame (TAE frames) win over Cut. ThenFlag (with ForcedCut): the anim
        /// goes on from ForcedCut to the first window of that JumpTable flag (a SpEffect interrupt whose arm starts with
        /// ComboRepeat = 23 / EndureAttack = 122).
        /// </summary>
        public sealed record ComboRequest(int AnimId, ComboCut Cut, float? ForcedCut = null, string? ForcedReason = null,
            float? StartFrame = null, float? EndFrame = null, int? ThenFlag = null);

        /// <summary>FlagType of the Sekiro JumpTable event (TAE type 0) "End If AI ComboAttack Queued".</summary>
        public const int JumpTableEventType = 0, ComboAttackQueuedFlag = 23;

        /// <summary>TAE event types that apply a SpEffect (param s32 at 0x0 = SpEffect id) — CLAUDE.md §4.3.</summary>
        private static readonly int[] SpEffectEventTypes = { 67, 66, 302, 401, 331, 797 };

        /// <summary>
        /// A SpEffect that is active during part of an anim. <paramref name="ViaSpEffectId"/> is set when it is not in the TAE
        /// itself but is the cycle SpEffect (SpEffectParam cycleOccurrenceSpEffectId) of TAE SpEffect ViaSpEffectId, which
        /// applies it every <paramref name="Interval"/> seconds while active: its window then starts one interval later.
        /// </summary>
        public sealed record SpEffectEvent(int SpEffectId, float Frame, float EndFrame, int? ViaSpEffectId = null, float Interval = 0);

        /// <summary>Max cycle depth followed (205032 → 5032 → …); also stops loops.</summary>
        private const int MaxCycleDepth = 3;

        /// <summary>SpEffect id → display text (id + user label / param name) for combo cut reasons; set by SasApp.</summary>
        public Func<int, string>? FormatSpEffect { get; set; }

        private string Sp(int id) => FormatSpEffect?.Invoke(id) ?? id.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>SpEffectParam row name of a SpEffect, or null (no params loaded / no row / unnamed).</summary>
        public string? SpEffectName(int id)
        {
            try
            {
                var spParams = zzz_DocumentManager.CurrentDocument?.ParamManager?.SpEffectParam;
                return spParams != null && spParams.TryGetValue(id, out var p) && !string.IsNullOrWhiteSpace(p.Name) ? p.Name : null;
            }
            catch { return null; }
        }

        /// <summary>SpEffect events in an anim's TAE plus their cycle SpEffects, sorted by start frame. Empty if not loaded.</summary>
        public IReadOnlyList<SpEffectEvent> GetSpEffectEventsDetailed(int animId)
        {
            var tae = Events(animId, a => Array.IndexOf(SpEffectEventTypes, a.Type) >= 0);
            if (tae.Count == 0) return Array.Empty<SpEffectEvent>();
            var result = new List<SpEffectEvent>(tae.Count);
            try
            {
                var spParams = zzz_DocumentManager.CurrentDocument?.ParamManager?.SpEffectParam;
                float snap = TaeExtensionMethods.GetCurrentSnapInterval();
                foreach (var (id, frame, end) in tae)
                {
                    result.Add(new SpEffectEvent(id, frame, end));
                    if (spParams == null) continue;
                    var seen = new HashSet<int> { id };
                    int cur = id;
                    float start = frame;
                    for (int depth = 0; depth < MaxCycleDepth; depth++)
                    {
                        if (!spParams.TryGetValue(cur, out var p) || p.SasCycleSpEffectId <= 0 || !seen.Add(p.SasCycleSpEffectId)) break;
                        float interval = p.SasMotionInterval > 0 ? p.SasMotionInterval : 0;
                        start = Math.Min(end, start + (snap > 0 ? interval / snap : 0));
                        result.Add(new SpEffectEvent(p.SasCycleSpEffectId, start, end, id, interval));
                        cur = p.SasCycleSpEffectId;
                    }
                }
            }
            catch (Exception) { }
            return result.OrderBy(e => e.Frame).ToList();
        }

        /// <summary>SpEffect events (TAE + cycle SpEffects): (SpEffect id, start frame, end frame), sorted by time. Empty if not loaded.</summary>
        public IReadOnlyList<(int SpEffectId, float Frame, float EndFrame)> GetSpEffectEvents(int animId) =>
            GetSpEffectEventsDetailed(animId).Select(e => (e.SpEffectId, e.Frame, e.EndFrame)).ToList();

        /// <summary>JumpTable flags in an anim's TAE: (flag, start frame), sorted by time. Empty if not loaded.</summary>
        public IReadOnlyList<(int Flag, float Frame)> GetJumpTableEvents(int animId) =>
            Events(animId, a => a.Type == JumpTableEventType).Select(e => (e.Value, e.Frame)).ToList();

        /// <summary>
        /// Where a queued next anim takes over: the start of the anim's "End If AI ComboAttack Queued" window, or earlier where
        /// an ActivateJumpTableEarly event opens it (when <see cref="ApplyEarlyCancels"/>). Null when there is neither.
        /// </summary>
        public float? GetComboQueuedFrame(int animId) =>
            SoulsAiStudio.Core.Combo.ComboTiming.FindCancel(ComboEvents(animId), ComboAttackQueuedFlag).Get(ApplyEarlyCancels);

        /// <summary>Where a queued GOAL_COMMON_EndureAttack takes over: the anim's JumpTable 122 window after its first hit. Null when none.</summary>
        public float? GetEndureQueuedFrame(int animId) =>
            SoulsAiStudio.Core.Combo.ComboTiming.FindCancelAfterAttack(ComboEvents(animId), SoulsAiStudio.Core.Combo.ComboScript.EndureAttackFlag).Get(ApplyEarlyCancels);

        /// <summary>Every TAE event of an anim in TAE frames (for combo timing). Empty if not loaded.</summary>
        public IReadOnlyList<TaeEventData> ComboEvents(int animId)
        {
            try
            {
                var doc = zzz_DocumentManager.CurrentDocument;
                var proj = doc?.EditorScreen?.Proj;
                if (doc == null || proj == null || !doc.EditorScreen.IsFileOpen) return Array.Empty<TaeEventData>();
                var taeAnim = proj.SAFE_GetFirstAnimationFromFullID(SplitAnimID.FromFullID(doc.GameRoot, animId));
                return taeAnim == null ? Array.Empty<TaeEventData>() : ComboEvents(taeAnim, TaeExtensionMethods.GetCurrentSnapInterval());
            }
            catch (Exception) { return Array.Empty<TaeEventData>(); }
        }

        private static List<TaeEventData> ComboEvents(DSAProj.Animation taeAnim, float snap) =>
            taeAnim.SAFE_GetActions().Select(a => new TaeEventData(a.Type, a.StartTime / snap, a.EndTime / snap, a.ParameterBytes ?? Array.Empty<byte>())).ToList();

        /// <summary>(s32 at 0x0, start frame, end frame) of the matching events of an anim, sorted by time.</summary>
        private static IReadOnlyList<(int Value, float Frame, float EndFrame)> Events(int animId, Func<DSAProj.Action, bool> match)
        {
            try
            {
                var doc = zzz_DocumentManager.CurrentDocument;
                var proj = doc?.EditorScreen?.Proj;
                if (doc == null || proj == null || !doc.EditorScreen.IsFileOpen) return Array.Empty<(int, float, float)>();
                var taeAnim = proj.SAFE_GetFirstAnimationFromFullID(SplitAnimID.FromFullID(doc.GameRoot, animId));
                if (taeAnim == null) return Array.Empty<(int, float, float)>();
                float snap = TaeExtensionMethods.GetCurrentSnapInterval();
                return taeAnim.SAFE_GetActions()
                    .Where(a => match(a) && a.ParameterBytes != null && a.ParameterBytes.Length >= 4)
                    .Select(a => (BitConverter.ToInt32(a.ParameterBytes, 0), a.StartTime / snap, a.EndTime / snap))
                    .OrderBy(x => x.Item2).ToList();
            }
            catch (Exception) { return Array.Empty<(int, float, float)>(); }
        }

        /// <summary>
        /// Lua combo path: every anim except the last is cut at "End If AI ComboAttack Queued" (or its end), or at its
        /// JumpTable 122 when the next one is a GOAL_COMMON_EndureAttack, unless <c>CutFrame</c> forces a SpEffect interrupt cut.
        /// </summary>
        /// <param name="steps">ThenFlag: with CutFrame (a SpEffect interrupt), go on to the first window of that flag from there
        /// (23 / 122 when the arm starts with ComboRepeat / EndureAttack; null = cut right there, AttackImmediateAction).</param>
        public List<ComboPlan>? PlayCombo(IReadOnlyList<(int AnimId, float? CutFrame, bool EndureNext, int? ThenFlag)> steps) =>
            PlayCombo(steps.Select((s, i) => new ComboRequest(s.AnimId,
                i >= steps.Count - 1 ? ComboCut.NoCancel
                : s.EndureNext ? new ComboCut(SoulsAiStudio.Core.Combo.ComboScript.EndureAttackFlag) : ComboCut.ComboAttackQueued,
                s.CutFrame, s.CutFrame != null ? "SpEffect interrupt" : null, ThenFlag: s.CutFrame != null ? s.ThenFlag : null)).ToList());

        /// <summary>Resolves (and with <paramref name="play"/> plays) a combo. Null when no character is loaded.</summary>
        public List<ComboPlan>? PlayCombo(IReadOnlyList<ComboRequest> steps, bool play = true)
        {
            var doc = zzz_DocumentManager.CurrentDocument;
            var screen = doc?.EditorScreen;
            var interactor = screen?.Graph?.ViewportInteractor;
            var container = interactor?.CurrentModel?.AnimContainer;
            if (screen == null || !screen.IsFileOpen || interactor == null || container == null || screen.Proj == null) return null;

            float snap = TaeExtensionMethods.GetCurrentSnapInterval();
            var plans = new List<ComboPlan>();
            var entries = new List<NewCombo.Entry>();
            foreach (var req in steps)
            {
                var id = SplitAnimID.FromFullID(doc!.GameRoot, req.AnimId);
                var taeAnim = screen.Proj.SAFE_GetFirstAnimationFromFullID(id);
                var hkx = taeAnim == null ? null : container.FindAnimation(taeAnim.GetHkxID(screen.Proj), returnNewInstance: false);
                if (taeAnim == null || hkx == null)
                {
                    plans.Add(new ComboPlan(req.AnimId, 0, 0, "not in this anibnd", Missing: true));
                    continue;
                }

                // In TAE frames (snap = 1/30 s for Sekiro). Not hkx.FrameCount: some HKX are 60 fps (e.g. Owl 3048 = 213 frames,
                // 3.53 s), which made the combo hold/loop the last anim for twice its length.
                float total = Math.Max(1, (float)Math.Round(hkx.Duration / snap));
                float start = Math.Clamp(req.StartFrame ?? 0, 0, total);
                float end = total;
                string reason = "anim end";
                bool warn = false, earlyCut = false;
                if (req.EndFrame is float ef) { end = ef; reason = "end frame (script)"; }
                else if (req.ForcedCut is float fc) { end = fc; reason = req.ForcedReason ?? "forced cut"; }
                else if (req.Cut.SpEffectId is int sp)
                {
                    var w = FirstWindow(taeAnim, snap, a => Array.IndexOf(SpEffectEventTypes, a.Type) >= 0, sp)
                            ?? CycleWindow(req.AnimId, sp); // [cycle] SpEffect applied by a TAE SpEffect's SpEffectParam
                    string via = "";
                    if (w == null && BehaviorWindow(req.AnimId, sp) is { } bw) // on hit / behavior: AtkParam / Bullet SpEffect
                    {
                        w = (bw.Start, bw.End);
                        via = bw.Kind == SoulsAiStudio.Core.Lua.Analysis.SpEffectSourceKind.OnHit ? " on hit" : " (behavior)";
                    }
                    if (w is not { } win) { reason = $"SpEffect {Sp(sp)} not in TAE or its attacks → anim end"; warn = true; }
                    else if (req.Cut.AtFrame is float at)
                    {
                        end = Math.Clamp(at, win.Start, win.End);
                        reason = $"SpEffect {Sp(sp)}{via} @ f{end:0} (active f{win.Start:0}–{win.End:0})";
                        if (at < win.Start || at > win.End) { reason += $": f{at:0} is outside, clamped"; warn = true; }
                    }
                    else { end = win.Start; reason = $"SpEffect {Sp(sp)}{via}"; }
                }
                // SpEffect interrupt whose arm starts with ComboRepeat / EndureAttack: the anim goes on to its first block 23 / 122
                // from the SpEffect on (AttackImmediateAction cuts right at the SpEffect).
                int? then = req.EndFrame != null ? null
                    : req.ForcedCut != null ? req.ThenFlag
                    : req.Cut.SpEffectId != null && req.Cut.JumpTableFlag >= 0 && !warn ? req.Cut.JumpTableFlag : null;
                if (then is int tf)
                {
                    var after = SoulsAiStudio.Core.Combo.ComboTiming.FindCancel(ComboEvents(taeAnim, snap), tf, end);
                    string tn = tf == ComboAttackQueuedFlag ? "ComboAttack Queued" : tf == SoulsAiStudio.Core.Combo.ComboScript.EndureAttackFlag ? "JumpTable 122" : $"JumpTable {tf}";
                    if (after.Get(ApplyEarlyCancels) is float af)
                    {
                        reason += $", then {tn} @ f{af:0}";
                        end = af;
                        earlyCut = after.IsEarly(ApplyEarlyCancels);
                    }
                    else { reason += $", no {tn} after it → anim end"; end = total; warn = true; }
                }
                else if (req.Cut.JumpTableFlag >= 0 && req.EndFrame == null && req.ForcedCut == null && req.Cut.SpEffectId == null)
                {
                    // Smithbox's rule: the window open from the step's start on, or sooner where event 300 opens it early.
                    // EndureAttack (122): skip the short window at the start of the anim, before its hit.
                    bool endure = req.Cut.JumpTableFlag == SoulsAiStudio.Core.Combo.ComboScript.EndureAttackFlag;
                    var cancel = endure
                        ? SoulsAiStudio.Core.Combo.ComboTiming.FindCancelAfterAttack(ComboEvents(taeAnim, snap), req.Cut.JumpTableFlag, start)
                        : SoulsAiStudio.Core.Combo.ComboTiming.FindCancel(ComboEvents(taeAnim, snap), req.Cut.JumpTableFlag, start);
                    string name = req.Cut.JumpTableFlag == ComboAttackQueuedFlag ? "ComboAttack Queued"
                        : endure ? "EndureAttack (JumpTable 122)" : $"JumpTable {req.Cut.JumpTableFlag}";
                    if (cancel.Get(ApplyEarlyCancels) is float jf)
                    {
                        end = jf;
                        earlyCut = cancel.IsEarly(ApplyEarlyCancels);
                        reason = earlyCut ? $"{name} opened early (ActivateJumpTableEarly f{jf:0}" + (cancel.Normal is float n ? $", window f{n:0})" : ")") : name;
                    }
                    else { reason = $"no {name} → anim end"; warn = true; }
                }
                end = Math.Clamp(end, start, total);
                bool firstStep = plans.Count(p => !p.Missing) == 0;
                float blendIn = firstStep ? 0 : SoulsAiStudio.Core.Combo.ComboTiming.BlendIn(ComboEvents(taeAnim, snap));
                plans.Add(new ComboPlan(req.AnimId, end, total, reason, Missing: false, start, warn, blendIn, earlyCut));
                // Later steps: the crossfade the timeline bar shows, in frames. DSAS's own -1 only reads a Blend event that is
                // the anim's FIRST action, so an anim whose Blend sits further down would play with a hard cut.
                // First step: -1 = DSAS's usual blend from whatever was playing before the combo.
                entries.Add(new NewCombo.Entry { AnimationID = id, StartFrame = start, EndFrame = end, BlendDuration = firstStep ? -1 : blendIn, IsLoop = false });
            }

            if (!play || entries.Count == 0) return plans;
            if (screen.PlaybackCursor != null) screen.PlaybackCursor.IsPlaying = false;
            interactor.RequestCombo(entries);
            return plans;
        }

        /// <summary>Start/end frame of the earliest matching event.</summary>
        private static (float Start, float End)? FirstWindow(DSAProj.Animation taeAnim, float snap, Func<DSAProj.Action, bool> match, int value)
        {
            (float Start, float End)? best = null;
            foreach (var act in taeAnim.SAFE_GetActions())
                if (match(act) && act.ParameterBytes is { Length: >= 4 } pb && BitConverter.ToInt32(pb, 0) == value
                    && (best == null || act.StartTime / snap < best.Value.Start))
                    best = (act.StartTime / snap, act.EndTime / snap);
            return best;
        }

        /// <summary>Window of a cycle SpEffect (not in the TAE itself), see <see cref="GetSpEffectEventsDetailed"/>.</summary>
        private (float Start, float End)? CycleWindow(int animId, int spEffectId)
        {
            foreach (var e in GetSpEffectEventsDetailed(animId))
                if (e.SpEffectId == spEffectId && e.ViaSpEffectId != null) return (e.Frame, e.EndFrame);
            return null;
        }

        /// <summary>Hitbox window of the earliest attack/bullet/behavior event of the anim that applies this SpEffect.</summary>
        private (float Start, float End, SoulsAiStudio.Core.Lua.Analysis.SpEffectSourceKind Kind)? BehaviorWindow(int animId, int spEffectId)
        {
            var list = GetBehaviorSpEffects(animId);
            if (list == null) return null;
            foreach (var b in list.OrderBy(b => b.Frame))
                if (b.SpEffectId == spEffectId) return (b.Frame, Math.Max(b.Frame, b.EndFrame), b.Kind);
            return null;
        }

        private static float? FirstFrame(DSAProj.Animation taeAnim, float snap, Func<DSAProj.Action, bool> match, int value)
        {
            float? best = null;
            foreach (var act in taeAnim.SAFE_GetActions())
                if (match(act) && act.ParameterBytes is { Length: >= 4 } pb && BitConverter.ToInt32(pb, 0) == value
                    && (best == null || act.StartTime / snap < best))
                    best = act.StartTime / snap;
            return best;
        }

        /// <summary>True once a combo has played to its last entry's end (not when stopped or never started).</summary>
        public bool ComboFinished
        {
            get
            {
                try { return zzz_DocumentManager.CurrentDocument?.EditorScreen?.Graph?.ViewportInteractor?.Combo?.PlaybackState == NewCombo.PlaybackStates.Finished; }
                catch (Exception) { return false; }
            }
        }

        /// <summary>Pauses/resumes the combo that is playing. Returns false when no combo is active.</summary>
        public bool ToggleComboPause()
        {
            try
            {
                var c = zzz_DocumentManager.CurrentDocument?.EditorScreen?.Graph?.ViewportInteractor?.Combo;
                if (c == null || c.PlaybackState != NewCombo.PlaybackStates.Playing) return false;
                c.Paused = !c.Paused;
                return true;
            }
            catch (Exception) { return false; }
        }

        public void SetRootMotionBlending(bool on) => Safe(() =>
        {
            var c = zzz_DocumentManager.CurrentDocument?.EditorScreen?.Graph?.ViewportInteractor?.CurrentModel?.AnimContainer;
            if (c != null) c.EnableRootMotionBlending = on;
            return "";
        });

        /// <summary>Play/pause of normal (non-combo) playback, same as DSAS's transport button.</summary>
        public void TogglePlayback() => Safe(() => { zzz_DocumentManager.CurrentDocument?.EditorScreen?.PlaybackCursor?.Transport_PlayPause(); return ""; });

        public bool ComboPaused
        {
            get
            {
                try { return zzz_DocumentManager.CurrentDocument?.EditorScreen?.Graph?.ViewportInteractor?.Combo?.Paused == true; }
                catch (Exception) { return false; }
            }
        }

        public void StopCombo() => Safe(() => { zzz_DocumentManager.CurrentDocument?.EditorScreen?.Graph?.ViewportInteractor?.CancelCombo(); return ""; });

        /// <summary>Index of the combo entry playing now, or -1.</summary>
        public int ComboIndex
        {
            get
            {
                try
                {
                    var c = zzz_DocumentManager.CurrentDocument?.EditorScreen?.Graph?.ViewportInteractor?.Combo;
                    return c != null && c.PlaybackState == NewCombo.PlaybackStates.Playing ? c.CurrentIndex : -1;
                }
                catch (Exception) { return -1; }
            }
        }

        private static T? Safe<T>(Func<T?> f) where T : class
        {
            try { return f(); } catch (Exception) { return null; }
        }
    }
}
