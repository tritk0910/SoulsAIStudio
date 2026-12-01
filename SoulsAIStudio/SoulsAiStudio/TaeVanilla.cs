#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DSAnimStudio;
using SoulsAiStudio.Core.Tae;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// The loaded character's TAE compared with the game's own anibnd (idea and matching from Smithbox 3.0's Time Act Editor,
    /// see <see cref="TaeVanillaCompare"/>). Read only: nothing here changes the TAE. The game's events are read once per
    /// character on a worker; the selected animation is matched again whenever its events change (a cheap fingerprint is
    /// taken each frame), and the summary of every animation is built on a worker when first asked for.
    /// </summary>
    public sealed class TaeVanilla
    {
        public enum LoadState { NoCharacter, Loading, Ready, IsGameFile, NoGameFile, Failed }

        /// <summary>One animation of the character (or of the game only) and how it compares.</summary>
        public sealed class AnimRow
        {
            public required long Id { get; init; }
            public required string Name { get; init; }
            public DSAProj.Animation? Anim { get; init; } // null: the game has it, the mod doesn't
            public TaeVanillaStatus? Status { get; set; }  // null: removed (game only)
            public int Added { get; set; }
            public int Modified { get; set; }
            public int Removed { get; set; }
        }

        /// <summary>The selected animation matched with the game's.</summary>
        public sealed record CurrentAnim(DSAProj.Animation Anim, long Id, string Name, IReadOnlyList<DSAProj.Action> Actions,
            IReadOnlyList<TaeEvent> Events, IReadOnlyList<TaeEvent>? Vanilla, TaeEventMatch? Match);

        private readonly SasApp _app;
        private string? _forAnibnd;
        private DSAProj? _forProj;
        private Task<Dictionary<long, IReadOnlyList<TaeEvent>>>? _loading;
        private Dictionary<long, IReadOnlyList<TaeEvent>>? _vanilla;
        private int _vanillaVersion;

        private DSAProj.Animation? _anim;
        private int _fingerprint, _matchedVersion = -1;
        private readonly Dictionary<DSAProj.Action, TaeVanillaStatus> _statusByAction = new(ReferenceEqualityComparer.Instance);

        private Task<List<AnimRow>>? _summaryTask;
        private int _summaryVersion = -1;

        public TaeVanilla(SasApp app) => _app = app;

        public LoadState State { get; private set; } = LoadState.NoCharacter;
        public string? GamePath { get; private set; }
        public string? LoadedPath => _forAnibnd;
        public string? Error { get; private set; }
        public CurrentAnim? Current { get; private set; }
        public List<AnimRow>? Summary { get; private set; }
        public bool SummaryBuilding => _summaryTask != null;

        /// <summary>Graph marker for a block of the selected animation: Added / Modified, or null (same, unknown, or marking off).</summary>
        public TaeVanillaStatus? StatusOf(DSAProj.Action act) =>
            _app.Settings.GraphMarkVanillaChanges && _statusByAction.TryGetValue(act, out var s) && s != TaeVanillaStatus.Same ? s : null;

        /// <summary>Re-reads the game's anibnd and rebuilds everything (menu / Reload button).</summary>
        public void Reload() => _forAnibnd = null;

        /// <summary>Builds the all-animations list on the next frames (panel open, Refresh).</summary>
        public void RequestSummary() => _summaryVersion = -1;

        /// <summary>UI thread, every frame. <paramref name="needed"/>: the panel is open or graph marking is on.</summary>
        public void Update(bool needed, bool wantSummary)
        {
            var screen = zzz_DocumentManager.CurrentDocument?.EditorScreen;
            var proj = screen?.Proj;
            string? anibnd = screen != null && screen.IsFileOpen ? _app.Bridge.LoadedAnibnd : null;
            if (!needed || screen == null || proj == null || anibnd == null)
            {
                if (anibnd == null) Reset(LoadState.NoCharacter, null);
                return;
            }

            // A reload of the same file makes a new DSAProj: the old animation objects are gone.
            if (!string.Equals(anibnd, _forAnibnd, StringComparison.OrdinalIgnoreCase) || !ReferenceEquals(proj, _forProj))
            {
                StartLoad(anibnd);
                _forProj = proj;
            }
            PollLoad();
            if (State != LoadState.Ready || _vanilla == null) { ClearCurrent(); return; }

            UpdateCurrent(screen, proj);
            if (wantSummary) UpdateSummary(proj);
        }

        // ---------- game file ----------

        private void Reset(LoadState state, string? anibnd)
        {
            State = state;
            _forAnibnd = anibnd;
            _loading = null;
            _vanilla = null;
            _vanillaVersion++;
            GamePath = null;
            Error = null;
            Summary = null;
            _summaryTask = null;
            _summaryVersion = -1;
            ClearCurrent();
        }

        private void ClearCurrent()
        {
            Current = null;
            _anim = null;
            _statusByAction.Clear();
        }

        private void StartLoad(string anibnd)
        {
            Reset(LoadState.Loading, anibnd);
            string full = Path.GetFullPath(anibnd);
            string name = Path.GetFileName(full);
            if (_app.Project is { } p && IsUnder(full, p.GameViewDir)) { State = LoadState.IsGameFile; return; } // read-only view of the game's file

            string? game = GameDirs().Select(d => Path.Combine(d, "chr", name)).FirstOrDefault(File.Exists);
            if (game == null) { State = LoadState.NoGameFile; return; }
            GamePath = game;
            if (string.Equals(Path.GetFullPath(game), full, StringComparison.OrdinalIgnoreCase)) { State = LoadState.IsGameFile; return; }
            _loading = Task.Run(() => TaeAnibndReader.ReadEvents(game));
        }

        private IEnumerable<string> GameDirs()
        {
            foreach (string? d in new[] { _app.Project?.GameDir, _app.Settings.LastGameDir, SasSettings.GuessGameDir() })
                if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d)) yield return d;
        }

        private void PollLoad()
        {
            if (_loading is not { IsCompleted: true } t) return;
            _loading = null;
            if (t.IsCompletedSuccessfully) { _vanilla = t.Result; _vanillaVersion++; State = LoadState.Ready; }
            else { State = LoadState.Failed; Error = t.Exception?.GetBaseException().Message ?? "cancelled"; }
        }

        private static bool IsUnder(string path, string dir)
        {
            try { return Path.GetFullPath(path).StartsWith(Path.GetFullPath(dir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        // ---------- selected animation ----------

        private void UpdateCurrent(DSAnimStudio.TaeEditor.TaeEditorScreen screen, DSAProj proj)
        {
            var anim = screen.SelectedAnim;
            if (anim == null || anim.IS_DUMMY_ANIM) { ClearCurrent(); return; }
            var actions = anim.SAFE_GetActions();
            int fp = Fingerprint(actions);
            if (ReferenceEquals(anim, _anim) && fp == _fingerprint && _matchedVersion == _vanillaVersion) return;
            _anim = anim;
            _fingerprint = fp;
            _matchedVersion = _vanillaVersion;

            long id = anim.SplitID.GetFullID(proj);
            var events = actions.Select(ToEvent).ToList();
            _vanilla!.TryGetValue(id, out var vanilla);
            var match = vanilla != null ? TaeVanillaCompare.MatchEvents(events, vanilla) : null;
            Current = new CurrentAnim(anim, id, anim.SplitID.GetFormattedIDString(proj), actions.ToList(), events, vanilla, match);

            _statusByAction.Clear();
            for (int i = 0; i < actions.Count; i++)
                _statusByAction[actions[i]] = match?.StatusOf(i) ?? TaeVanillaStatus.Added;

            // Keep the all-animations list in step with edits of the selected one.
            if (Summary?.FirstOrDefault(r => ReferenceEquals(r.Anim, anim)) is { } row) Fill(row, events, vanilla, match);
        }

        public static TaeEvent ToEvent(DSAProj.Action a) => new(a.Type, a.Unk04, a.StartTime, a.EndTime, a.ParameterBytes ?? Array.Empty<byte>());

        /// <summary>Hash of what the comparison looks at (no allocation): changes when an event is added, removed, moved or edited.</summary>
        private static int Fingerprint(List<DSAProj.Action> actions)
        {
            var h = new HashCode();
            h.Add(actions.Count);
            foreach (var a in actions)
            {
                h.Add(a.Type); h.Add(a.Unk04); h.Add(a.StartTime); h.Add(a.EndTime);
                if (a.ParameterBytes != null) h.AddBytes(a.ParameterBytes);
            }
            return h.ToHashCode();
        }

        // ---------- every animation ----------

        private void UpdateSummary(DSAProj proj)
        {
            if (_summaryTask is { IsCompleted: true } t)
            {
                _summaryTask = null;
                if (t.IsCompletedSuccessfully) Summary = t.Result;
            }
            if (_summaryTask != null || _summaryVersion == _vanillaVersion) return;
            _summaryVersion = _vanillaVersion;

            // Snapshot on the UI thread (DSAS edits these lists), compare on a worker.
            var anims = new List<(DSAProj.Animation Anim, long Id, string Name, List<TaeEvent> Events)>();
            foreach (var category in proj.SAFE_GetAllAnimCategories())
            {
                var list = new List<DSAProj.Animation>();
                category.SafeAccessAnimations(l => list.AddRange(l));
                foreach (var anim in list)
                    if (!anim.IS_DUMMY_ANIM)
                        anims.Add((anim, anim.SplitID.GetFullID(proj), anim.SplitID.GetFormattedIDString(proj), anim.SAFE_GetActions().Select(ToEvent).ToList()));
            }
            var vanilla = _vanilla!;
            _summaryTask = Task.Run(() =>
            {
                var rows = new List<AnimRow>();
                var seen = new HashSet<long>();
                foreach (var (anim, id, name, events) in anims)
                {
                    seen.Add(id);
                    vanilla.TryGetValue(id, out var v);
                    var row = new AnimRow { Id = id, Name = name, Anim = anim };
                    Fill(row, events, v, v != null ? TaeVanillaCompare.MatchEvents(events, v) : null);
                    rows.Add(row);
                }
                foreach (var (id, v) in vanilla)
                    if (!seen.Contains(id))
                        rows.Add(new AnimRow { Id = id, Name = FormatId(id), Status = null, Removed = v.Count });
                return rows.OrderBy(r => r.Id).ToList();
            });
        }

        private static void Fill(AnimRow row, IReadOnlyList<TaeEvent> events, IReadOnlyList<TaeEvent>? vanilla, TaeEventMatch? match)
        {
            if (vanilla == null) { row.Status = TaeVanillaStatus.Added; row.Added = events.Count; row.Modified = row.Removed = 0; return; }
            row.Status = match!.AnyChange ? TaeVanillaStatus.Modified : TaeVanillaStatus.Same;
            row.Added = match.AddedCount;
            row.Modified = match.ModifiedCount;
            row.Removed = match.Removed.Count;
        }

        public static string FormatId(long id) =>
            string.Create(CultureInfo.InvariantCulture, $"a{id / TaeAnibndReader.CategoryMultiplier:D3}_{id % TaeAnibndReader.CategoryMultiplier:D6}");
    }
}
