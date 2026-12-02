#nullable enable
using System;
using DSAnimStudio;
using SoulsAiStudio.Core.Anim;
using SoulsAiStudio.Core.Anim.Editing;
using TAE = SoulsAssetPipeline.Animation.TAE;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// App side of animation editing (docs/review/anim-editing-foundation.md): reads the clip the selected animation plays
    /// from DSAS's loaded anibnd as an <see cref="EditableClip"/> and puts an edited clip back. Writing goes through
    /// <see cref="AnimSlotsBridge.ApplyReplace"/>: one DSAS global undo step, the binder file and DSAS's anim container
    /// are updated (the viewport replays the new clip), and Ctrl+S saves the anibnd through the safe path
    /// (<see cref="SasHooks.WriteBinder"/>: mod folder only, atomic, backup first). UI thread only.
    /// </summary>
    public static class AnimEditBridge
    {
        private static object? _sourceFor;
        private static SekiroAnimSource? _source;

        /// <summary>Why the loaded file can't be edited, or null (same rules as Swap / Replace HKX).</summary>
        public static string? WhyUnavailable(SasApp app) => AnimSlotsBridge.WhyUnavailable(app);

        /// <summary>Skeleton + compendium of the loaded anibnd, read once per loaded binder. Null without a Sekiro anibnd.</summary>
        public static SekiroAnimSource? Source()
        {
            var binder = AnimSlotsBridge.BinderIdentity;
            if (binder == null) { _sourceFor = null; _source = null; return null; }
            if (ReferenceEquals(binder, _sourceFor)) return _source;
            _sourceFor = binder;
            _source = null;
            byte[]? skeleton = AnimSlotsBridge.BinderFileBytes(SekiroAnimSource.SkeletonBinderId);
            if (skeleton == null) return null;
            _source = SekiroAnimSource.FromFiles(skeleton, AnimSlotsBridge.BinderFileBytes(SekiroAnimSource.CompendiumBinderId));
            return _source;
        }

        /// <summary>
        /// Full animation ID of the HKX the selected entry plays: its own file, or its Override HKX source (Standard header
        /// with ImportsHKX), or the entry it imports (ImportOtherAnim). -1 when nothing is selected.
        /// </summary>
        public static int PlayedHkxId()
        {
            var tae = AnimSlotsBridge.Tae;
            if (tae?.Proj is not { } proj || tae.SelectedAnim is not { IS_DUMMY_ANIM: false } anim) return -1;
            int id = anim.SplitID.GetFullID(proj);
            if (AnimSlotsBridge.CurrentHkx(id) != null) return id;
            return anim.SAFE_GetHeaderClone() switch
            {
                TAE.Animation.AnimFileHeader.Standard s when s.ImportsHKX && s.ImportHKXSourceAnimID >= 0 => s.ImportHKXSourceAnimID,
                TAE.Animation.AnimFileHeader.ImportOtherAnim o => o.ImportFromAnimID,
                _ => id,
            };
        }

        /// <summary>The clip of HKX <paramref name="hkxAnimId"/> in the loaded anibnd, or null (no such file / not decodable).</summary>
        public static EditableClip? ReadClip(int hkxAnimId)
        {
            byte[]? hkx = AnimSlotsBridge.CurrentHkx(hkxAnimId);
            return hkx != null ? Source()?.ReadClip(hkx) : null;
        }

        /// <summary>
        /// Writes <paramref name="clip"/> (offset layers baked) over HKX <paramref name="hkxAnimId"/> of the loaded anibnd as
        /// one undoable step. Not saved to disk until Ctrl+S. Throws when the file can't be edited.
        /// </summary>
        public static HavokClipWriteResult ApplyClip(SasApp app, int hkxAnimId, EditableClip clip,
            HavokClipFormat format = HavokClipFormat.Auto, SplineEncodeSettings? settings = null,
            string? description = null, Action<DSAProj>? taeEdit = null, int? selectAfter = null)
            => ApplyClip(app, hkxAnimId, clip, out _, format, settings, description, taeEdit, selectAfter);

        /// <summary>As above; <paramref name="undo"/> undoes exactly this edit (<see cref="AnimSlotsBridge.WhyCantUndo"/>).</summary>
        public static HavokClipWriteResult ApplyClip(SasApp app, int hkxAnimId, EditableClip clip, out AnimSlotsBridge.SwapHandle undo,
            HavokClipFormat format = HavokClipFormat.Auto, SplineEncodeSettings? settings = null,
            string? description = null, Action<DSAProj>? taeEdit = null, int? selectAfter = null)
        {
            if (WhyUnavailable(app) is { } why) throw new InvalidOperationException(why);
            var src = Source() ?? throw new InvalidOperationException("The loaded anibnd has no skeleton.hkx.");
            byte[] baseHkx = AnimSlotsBridge.CurrentHkx(hkxAnimId)
                             ?? throw new InvalidOperationException($"{AnimSlots.IdName(hkxAnimId)} has no HKX file of its own in this anibnd.");
            byte[] written = src.WriteClip(clip, baseHkx, out var result, format, settings);
            undo = AnimSlotsBridge.ApplyReplace(hkxAnimId, written, description, taeEdit, selectAfter);
            return result;
        }
    }
}
