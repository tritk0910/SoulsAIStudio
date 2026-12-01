namespace SoulsAiStudio.Core.Anim.Editing;

/// <summary>The pieces of Smithbox's StudioCore.Utilities.Utils the ported Havok code uses (Smithbox 3.0.0, GPLv3).</summary>
internal static partial class Utils
{
    public static float Lerp(float a, float b, float d) => (a * (1.0f - d)) + (b * d);
}

/// <summary>Smithbox's AnimationPackage.OpenBinder (Renderer/Animation/AnimationPackage.cs), for ModelRig.ReadModel.</summary>
internal static class AnimationPackage
{
    public static bool UsesLegacyBinders(ProjectType game) => game is ProjectType.DES or ProjectType.DS1 or ProjectType.DS1R;

    public static SoulsFormats.BinderReader OpenBinder(ProjectType game, Memory<byte> data) =>
        UsesLegacyBinders(game) ? new SoulsFormats.BND3Reader(data.ToArray()) : new SoulsFormats.BND4Reader(data.ToArray());
}

/// <summary>Smithbox's FlverResource.GetRigidVertexNode (Renderer/Resource Types/FlverResource.cs), for ModelRig.</summary>
internal static class FlverResource
{
    internal static int GetRigidVertexNode(SoulsFormats.FLVER0.Mesh mesh, SoulsFormats.FLVER.Vertex vert, bool hasBoneIndices, int usedBones)
    {
        if (!hasBoneIndices)
            return mesh.NodeIndex;
        var local = vert.BoneIndices[0];
        return local >= 0 && local < usedBones ? mesh.BoneIndices[local] : -1;
    }
}

internal static partial class Utils
{
    /// <summary>Smithbox Utils.GetBoneWorldMatrix: a FLVER node's world matrix from its parents.</summary>
    public static System.Numerics.Matrix4x4 GetBoneWorldMatrix(SoulsFormats.FLVER.Node bone, List<SoulsFormats.FLVER.Node> bones)
    {
        var matrix = bone.ComputeLocalTransform();
        while (bone.ParentIndex != -1)
        {
            bone = bones[bone.ParentIndex];
            matrix *= bone.ComputeLocalTransform();
        }
        return matrix;
    }
}
