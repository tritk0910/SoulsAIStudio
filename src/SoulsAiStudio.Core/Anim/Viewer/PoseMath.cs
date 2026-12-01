// Transition jump measurement follows Smithbox 3.0.0, src/Smithbox.Program/Editors/Animation Editor/Tools/AnimationTransitionTool.cs
// (https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3).
using System.Numerics;

namespace SoulsAiStudio.Core.Anim.Viewer;

/// <summary>A bone's local transform (relative to its parent), as Havok stores it.</summary>
public readonly record struct LocalPose(Vector3 Translation, Quaternion Rotation, Vector3 Scale)
{
    public static readonly LocalPose Identity = new(Vector3.Zero, Quaternion.Identity, Vector3.One);

    /// <summary>Scale, then rotation, then translation (row-vector convention, as DS Anim Studio's skeleton walk).</summary>
    public Matrix4x4 ToMatrix() =>
        Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Rotation)) * Matrix4x4.CreateTranslation(Translation);
}

/// <summary>How far one bone jumps between two poses, in model space.</summary>
/// <param name="Distance">Metres the bone's origin moves.</param>
/// <param name="Angle">Degrees the bone turns.</param>
public sealed record BoneJump(int Bone, string Name, float Distance, float Angle);

/// <summary>Skeleton poses: model-space transforms from local ones, and the jump between two poses.</summary>
public static class PoseMath
{
    /// <summary>
    /// Model-space matrix of every bone: its local matrix times its parent's (roots: the local matrix). Parents may come
    /// after children in the list; a parent index out of range or a cycle is treated as a root.
    /// </summary>
    public static Matrix4x4[] ModelSpace(IReadOnlyList<short> parents, IReadOnlyList<LocalPose> locals)
    {
        int n = Math.Min(parents.Count, locals.Count);
        var result = new Matrix4x4[n];
        var state = new byte[n]; // 0 = todo, 1 = in progress, 2 = done
        for (int i = 0; i < n; i++) Resolve(i);
        return result;

        Matrix4x4 Resolve(int i)
        {
            if (state[i] == 2) return result[i];
            state[i] = 1;
            var m = locals[i].ToMatrix();
            int p = parents[i];
            if (p >= 0 && p < n && p != i && state[p] != 1) m *= Resolve(p);
            result[i] = m;
            state[i] = 2;
            return m;
        }
    }

    /// <summary>
    /// The jump of every bone from pose <paramref name="from"/> (the lead-in's last frame) to <paramref name="to"/> (the
    /// clip's first frame), biggest first: the distance its origin moves and the angle it turns, both in model space so a
    /// root that turns counts for every bone below it.
    /// </summary>
    public static List<BoneJump> Jump(IReadOnlyList<short> parents, IReadOnlyList<string> names,
        IReadOnlyList<LocalPose> from, IReadOnlyList<LocalPose> to)
    {
        var a = ModelSpace(parents, from);
        var b = ModelSpace(parents, to);
        var jumps = new List<BoneJump>(Math.Min(a.Length, b.Length));
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            float distance = Vector3.Distance(a[i].Translation, b[i].Translation);
            float angle = AngleBetween(Rotation(a[i]), Rotation(b[i]));
            jumps.Add(new BoneJump(i, i < names.Count ? names[i] : $"bone {i}", distance, angle));
        }
        return jumps.OrderByDescending(j => j.Distance).ThenByDescending(j => j.Angle).ToList();
    }

    /// <summary>The rotation part of a matrix (scale removed); identity when it can't be decomposed.</summary>
    public static Quaternion Rotation(Matrix4x4 m) =>
        Matrix4x4.Decompose(m, out _, out var r, out _) ? Quaternion.Normalize(r) : Quaternion.Identity;

    /// <summary>Angle in degrees between two orientations (0..180).</summary>
    public static float AngleBetween(Quaternion a, Quaternion b)
    {
        float dot = Math.Clamp(Math.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0f, 1f);
        return 2f * MathF.Acos(dot) * 180f / MathF.PI;
    }
}
