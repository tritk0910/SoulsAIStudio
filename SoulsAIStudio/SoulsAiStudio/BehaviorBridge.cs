#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsAiStudio.Core.Anim.Behavior;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// The loaded character's behavior files (behbnd, eventnameid / statenameid, c0000_cmsg.hks): where they are, their
    /// contents for an edit, and writing an edit's result into the mod folder (blocked outside it, backed up first,
    /// atomic). The last write can be undone (the previous bytes are kept in memory). Thread-safe: edits run off the
    /// UI thread.
    /// </summary>
    public sealed class BehaviorBridge
    {
        private readonly SasApp _app;
        private readonly object _lock = new();
        private (string Key, BehaviorInputs Inputs)? _cache;
        private List<(string Path, byte[]? Old)>? _undo;
        private string? _undoText;

        public BehaviorBridge(SasApp app) => _app = app;

        /// <summary>Character id of the loaded anibnd (c5400), or null.</summary>
        public string? ChrName => _app.Bridge.LoadedAnibnd is { } p ? Path.GetFileName(p).Split('.')[0] : null;

        public BehaviorLocations? Locate()
        {
            string? anibnd = _app.Bridge.LoadedAnibnd;
            if (anibnd == null || ChrName is not { } chr) return null;
            string? mod = _app.Project is { IsReadOnly: false } p && !string.IsNullOrWhiteSpace(p.ModDir) ? p.ModDir : null;
            string? game = _app.Project?.GameDir ?? _app.Settings.LastGameDir ?? SasSettings.GuessGameDir();
            return BehaviorLocations.Find(chr, Path.GetDirectoryName(anibnd), mod, game);
        }

        private static string Stamp(string? path) => path != null && File.Exists(path) ? $"{path}@{File.GetLastWriteTimeUtc(path).Ticks}" : "-";

        /// <summary>The current contents of the files (cached until one changes on disk).</summary>
        public BehaviorInputs Read(BehaviorLocations loc)
        {
            string key = string.Join("|", Stamp(loc.Behbnd), Stamp(loc.EventIds), Stamp(loc.StateIds), Stamp(loc.Hks));
            lock (_lock)
            {
                if (_cache is { } c && c.Key == key) return c.Inputs;
                static byte[]? Opt(string? p) => p != null && File.Exists(p) ? File.ReadAllBytes(p) : null;
                var inputs = new BehaviorInputs(File.ReadAllBytes(loc.Behbnd), Opt(loc.EventIds), Opt(loc.StateIds), Opt(loc.Hks));
                _cache = (key, inputs);
                return inputs;
            }
        }

        /// <summary>The files a result would write (target path, new bytes).</summary>
        public static List<(string Path, byte[] Bytes)> Outputs(BehaviorLocations loc, BehaviorEditResult r, BehaviorInputs inputs, List<string> notes)
        {
            var list = new List<(string, byte[])>();
            if (r.Behbnd != null) list.Add((loc.BehbndTarget, r.Behbnd));
            if (r.EventIds != null) list.Add((loc.EventIdsTarget, r.EventIds));
            if (r.StateIds != null) list.Add((loc.StateIdsTarget, r.StateIds));
            if (r.Hks != null) list.Add((loc.HksTarget, r.Hks));
            // A WitchyBND folder next to the behbnd: keep its copy of the behavior in step when it matched the old one,
            // else repacking it later would undo this edit.
            if (r.Behavior != null && loc.UnpackedEntry != null)
            {
                var binder = BehaviorBinder.Read(inputs.Behbnd);
                string? unpacked = Directory.EnumerateFiles(loc.UnpackedEntry, binder.EntryFileName, SearchOption.AllDirectories).FirstOrDefault();
                if (unpacked != null && File.ReadAllBytes(unpacked).AsSpan().SequenceEqual(binder.EntryBytes)) list.Add((unpacked, r.Behavior));
                else notes.Add($"WARNING: {Path.GetFileName(loc.UnpackedEntry)} (WitchyBND folder) doesn't match the behbnd, so it wasn't updated: repacking it would undo this change.");
            }
            return list;
        }

        /// <summary>Writes a result (all files, or none if one is blocked). Returns the lines to show.</summary>
        public List<string> Write(BehaviorLocations loc, BehaviorInputs inputs, BehaviorEditResult r, string description)
        {
            var notes = new List<string>();
            var outputs = Outputs(loc, r, inputs, notes);
            if (outputs.Count == 0) return ["Nothing to change; no files written."];
            foreach (var (path, _) in outputs)
                if (_app.WhyWriteIsBlocked(path) is { } why) throw new IOException($"{Path.GetFileName(path)}: {why}");

            var undo = new List<(string, byte[]?)>();
            lock (_lock)
            {
                foreach (var (path, bytes) in outputs)
                {
                    undo.Add((path, File.Exists(path) ? File.ReadAllBytes(path) : null));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    _app.BackupBeforeExternalWrite(path);
                    using var own = SoulsAiStudio.Core.IO.OwnWriteTrackerExtensions.Track(_app.FileWatch, path);
                    SoulsAiStudio.Core.IO.AtomicFile.WriteAllBytes(path, bytes);
                    notes.Add("Wrote " + path);
                }
                _undo = undo;
                _undoText = description;
                _cache = null;
            }
            return notes;
        }

        public string? UndoDescription { get { lock (_lock) return _undo != null ? _undoText : null; } }

        /// <summary>Puts back the files of the last write (deleting the ones it created).</summary>
        public string UndoLast()
        {
            lock (_lock)
            {
                if (_undo == null) return "Nothing to undo.";
                foreach (var (path, old) in _undo)
                {
                    if (_app.WhyWriteIsBlocked(path) is { } why) throw new IOException($"{Path.GetFileName(path)}: {why}");
                    using var own = SoulsAiStudio.Core.IO.OwnWriteTrackerExtensions.Track(_app.FileWatch, path);
                    if (old == null) File.Delete(path);
                    else SoulsAiStudio.Core.IO.AtomicFile.WriteAllBytes(path, old);
                }
                string text = $"Undid the behavior change: {_undoText}.";
                _undo = null;
                _cache = null;
                return text;
            }
        }
    }
}
