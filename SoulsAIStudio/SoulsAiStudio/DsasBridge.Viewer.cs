#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DSAnimStudio;
using SoulsAiStudio.Core.Anim.Viewer;
using SoulsAssetPipeline.Animation;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// Read-only access to the loaded character's skeleton and clips for the viewer tools (transition preview, onion skin,
    /// bone trail, compare-with skeleton, animation checks). Clips are sampled with DSAS's own decoder
    /// (<see cref="HavokAnimationData.GetTransformOnFrameByBone"/>); nothing here changes playback.
    /// </summary>
    public sealed partial class DsasBridge
    {
        /// <summary>The character model and its animation container, or null when nothing is loaded.</summary>
        public (Model Model, NewAnimationContainer Container, DSAProj Proj)? ViewerModel()
        {
            try
            {
                var screen = zzz_DocumentManager.CurrentDocument?.EditorScreen;
                var model = screen?.Graph?.ViewportInteractor?.CurrentModel;
                var container = model?.AnimContainer;
                if (screen == null || !screen.IsFileOpen || model == null || container == null || screen.Proj == null) return null;
                return (model, container, screen.Proj);
            }
            catch (Exception) { return null; }
        }

        /// <summary>Parent index and name of every bone of the HKX skeleton (the bone order the clips are sampled in).</summary>
        public (short[] Parents, string[] Names)? SkeletonBones()
        {
            if (ViewerModel() is not { } v || v.Container.Skeleton?.Bones is not { Count: > 0 } bones) return null;
            return (bones.Select(b => b.ParentIndex).ToArray(), bones.Select(b => b.Name ?? $"bone {b.Index}").ToArray());
        }

        /// <summary>Decoded clip of an animation (full ID), following the TAE's HKX import; null when it has none.</summary>
        public HavokAnimationData? AnimData(long fullId)
        {
            try
            {
                if (ViewerModel() is not { } v) return null;
                var id = SplitAnimID.FromFullID(v.Proj, fullId);
                var taeAnim = v.Proj.SAFE_GetFirstAnimationFromFullID(id);
                var hkxId = taeAnim != null ? taeAnim.GetHkxID(v.Proj) : id;
                return v.Container.FindAnimation(hkxId, returnNewInstance: false)?.Data;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The clip playing in the base slot (what the viewport shows), with its time in seconds.</summary>
        public (HavokAnimationData Data, float Time)? CurrentAnimData()
        {
            if (ViewerModel() is not { } v || v.Container.CurrentAnimation is not { } anim || anim.Data == null) return null;
            return (anim.Data, anim.CurrentTime);
        }

        /// <summary>Local transform of every skeleton bone at a frame of a clip (frame clamped, no looping).</summary>
        public static LocalPose[] SamplePose(HavokAnimationData data, int boneCount, float frame)
        {
            var pose = new LocalPose[boneCount];
            frame = Math.Clamp(frame, 0, Math.Max(0, data.FrameCount - 1));
            int mapped = data.HkxBoneIndexToTransformTrackMap?.Length ?? 0;
            for (int i = 0; i < boneCount; i++)
            {
                if (i >= mapped) { pose[i] = LocalPose.Identity; continue; }
                var t = data.GetTransformOnFrameByBone(i, frame, enableLooping: false);
                pose[i] = new LocalPose(t.Translation, t.Rotation, t.Scale);
            }
            return pose;
        }

        /// <summary>Root motion of a clip at a time (seconds) as a matrix (XNA, row vectors), identity when it has none.</summary>
        public static Microsoft.Xna.Framework.Matrix RootMotionAt(HavokAnimationData data, float time)
        {
            if (data.RootMotion?.Frames is not { Length: > 0 }) return Microsoft.Xna.Framework.Matrix.Identity;
            return NewBlendableTransform.FromRootMotionSample(data.RootMotion.GetSampleClamped(time)).GetXnaMatrixFull();
        }

        /// <summary>Root motion position per frame and the clip's up axis, for the gravity check.</summary>
        public static (List<System.Numerics.Vector3> Positions, System.Numerics.Vector3 Up) RootPositions(HavokAnimationData data)
        {
            var rm = data.RootMotion;
            if (rm?.Frames is not { Length: > 1 } frames) return (new(), System.Numerics.Vector3.UnitY);
            var up = new System.Numerics.Vector3(rm.Up.X, rm.Up.Y, rm.Up.Z);
            // Root motion is sampled at its own rate; resample at the clip's frames so frame numbers match the TAE.
            int count = Math.Max(2, data.FrameCount);
            var list = new List<System.Numerics.Vector3>(count);
            for (int f = 0; f < count; f++)
            {
                var s = rm.GetSampleClamped(f * data.FrameDuration);
                list.Add(new System.Numerics.Vector3(s.X, s.Y, s.Z));
            }
            return (list, up.LengthSquared() > 0 ? up : System.Numerics.Vector3.UnitY);
        }

        /// <summary>
        /// World matrix to draw a pose of clip <paramref name="data"/> at <paramref name="time"/> while the model is at
        /// <paramref name="currentTime"/> of the same clip: the model's world with the root motion between the two times
        /// (so a ghost of a later frame stands where the character will be).
        /// </summary>
        public static Microsoft.Xna.Framework.Matrix GhostWorld(Model model, HavokAnimationData data, float time, float currentTime, bool followRootMotion)
        {
            var world = model.CurrentTransform.WorldMatrix;
            if (!followRootMotion) return world;
            var origin = model.OriginOffsetMatrix;
            var delta = RootMotionAt(data, time) * Microsoft.Xna.Framework.Matrix.Invert(RootMotionAt(data, currentTime));
            return origin * delta * Microsoft.Xna.Framework.Matrix.Invert(origin) * world;
        }
    }
}
