#nullable enable
using SoulsAssetPipeline.Animation;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// DS Anim Studio's spline decoder with its last-frame bug worked around. Used instead of
    /// <see cref="HavokAnimationData_SplineCompressed"/> wherever the app makes one (viewport, Export, root motion…).
    /// <para>
    /// The bug (SoulsAssetPipeline <c>HavokAnimationData_SplineCompressed.GetBlock</c>): blocks hold up to
    /// <c>NumFramesPerBlock</c> frames and share their last frame with the next one, so block <c>b</c> starts at frame
    /// <c>b × (NumFramesPerBlock − 1)</c>. DSAS picks the block from <c>frame % (FrameCount − 1)</c>, which is 0 on the
    /// very last frame: on a clip of more than one block that frame is read from block 0 at a frame near the start of the
    /// clip (vanilla Sekiro c5400 a100_003023, 321 frames: the last frame jumped 10.5 m). A clip of exactly
    /// NumFramesPerBlock frames lost its last frame the same way (255 % 255 = 0). Every exported clip of such an
    /// animation carried that wrong last frame.
    /// </para>
    /// <para>
    /// Not looping, the last frame is sampled <see cref="LastFrameEpsilon"/> frames before the end, where DSAS's own block
    /// and frame-in-block maths are right; the splines are continuous, so the pose differs from the exact last frame by
    /// far less than a millimetre (checked against the Smithbox-derived reader on every long vanilla clip). DSAS's maths
    /// can't reach the exact end of a block (frame-in-block is <c>x % (NumFramesPerBlock − 1)</c>), so an exact fix needs
    /// the SoulsAssetPipeline submodule itself. Looping keeps DSAS's wrap to frame 0 (the last frame of a loop is its first).
    /// </para>
    /// </summary>
    public sealed class SasSplineAnimationData : HavokAnimationData_SplineCompressed
    {
        /// <summary>How far before the end the last frame is sampled, in frames.</summary>
        public const float LastFrameEpsilon = 0.001f;

        public SasSplineAnimationData(long id, string name, HKX.HKASplineCompressedAnimation anim)
            : base(id, name, anim) { }

        public SasSplineAnimationData(long id, string name, HKX.HKASkeleton skeleton, HKX.HKADefaultAnimatedReferenceFrame refFrame,
            HKX.HKAAnimationBinding binding, HKX.HKASplineCompressedAnimation anim)
            : base(id, name, skeleton, refFrame, binding, anim) { }

        public override NewBlendableTransform GetTransformOnFrame(int transformTrackIndex, float frame, bool enableLooping) =>
            base.GetTransformOnFrame(transformTrackIndex, enableLooping ? frame : ClampToLastFrame(frame, FrameCount), enableLooping);

        /// <summary>Frames at (or past) the last frame move just before it; negative frames are left to DSAS (it wraps them).</summary>
        public static float ClampToLastFrame(float frame, int frameCount)
        {
            float last = frameCount - 1;
            return frameCount > 1 && frame > last - LastFrameEpsilon ? last - LastFrameEpsilon : frame;
        }
    }
}
