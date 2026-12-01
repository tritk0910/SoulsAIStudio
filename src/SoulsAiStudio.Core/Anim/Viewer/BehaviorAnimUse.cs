// Idea from Smithbox 3.0.0, src/Smithbox.Program/Editors/Animation Editor/Data/AnimationBehaviorUse.cs
// (https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3).
using SoulsFormats;

namespace SoulsAiStudio.Core.Anim.Viewer;

/// <summary>
/// The animations a character's Havok behavior files name, for the animation list's "Used only" filter. A clip generator
/// stores its animation as a name string (aXXX_YYYYYY), and the graph's string data lists them too, so the files are
/// searched for such names rather than read as behavior graphs. A name a file holds for another reason counts as used
/// too; that errs on the side of showing a clip.
/// </summary>
public static class BehaviorAnimUse
{
    /// <summary>Full animation IDs (category × 1,000,000 + sub ID) named in a behbnd (every file in it, DCX handled by SoulsFormats).</summary>
    public static HashSet<long> ReadBehbnd(string behbndPath)
    {
        var ids = new HashSet<long>();
        var bnd = BND4.Read(behbndPath);
        foreach (var f in bnd.Files)
            Scan(f.Bytes, ids);
        return ids;
    }

    /// <summary>Adds every "aXXX_YYYYYY" (ASCII, also aXX_YYYYYY) in <paramref name="data"/> not glued to other letters or digits.</summary>
    public static void Scan(ReadOnlySpan<byte> data, ISet<long> into)
    {
        for (int i = 0; i + 10 <= data.Length; i++)
        {
            if (data[i] != (byte)'a' && data[i] != (byte)'A') continue;
            if (i > 0 && IsWordByte(data[i - 1])) continue;
            int j = i + 1;
            long category = 0;
            int catDigits = 0;
            while (j < data.Length && IsDigit(data[j]) && catDigits < 3) { category = category * 10 + (data[j] - '0'); j++; catDigits++; }
            if (catDigits < 2 || j >= data.Length || data[j] != (byte)'_') continue;
            j++;
            long sub = 0;
            int subDigits = 0;
            while (j < data.Length && IsDigit(data[j]) && subDigits < 7) { sub = sub * 10 + (data[j] - '0'); j++; subDigits++; }
            if (subDigits != 6 || (j < data.Length && IsDigit(data[j]))) continue;
            into.Add(category * 1_000_000 + sub);
            i = j - 1;
        }
    }

    private static bool IsDigit(byte b) => b >= (byte)'0' && b <= (byte)'9';
    private static bool IsWordByte(byte b) => IsDigit(b) || (b | 0x20) is >= (byte)'a' and <= (byte)'z';
}
