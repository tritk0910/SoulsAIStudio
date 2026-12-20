using System.Buffers.Binary;

namespace SoulsAiStudio.Core.Formats.Params;

/// <summary>
/// One Sekiro ThrowParam row: a throw between two characters (grab, deathblow, mikiri, ...). Character 0 is the player
/// (c0000). Each side plays its own animation; the full ID is <c>offset × 1,000,000 + animId</c> (the offset is the
/// behavior's "ThrowCategory": a242_510000 = the player's deathblow on Isshin, c0000_c5400.anibnd). The two characters are
/// held together by a dummy poly: <see cref="AtkSorbDmyId"/> on the thrower (the receiver is put there) or
/// <see cref="DefSorbDmyId"/> on the receiver (the thrower is put there); 0 = not used.
/// </summary>
public sealed record ThrowRow(
    int Id,
    int AtkChrId,
    int DefChrId,
    float Dist,
    int ThrowTypeId,
    int AtkAnimId,
    int DefAnimId,
    int AtkAnimOffset,
    int DefAnimOffset,
    int AtkSorbDmyId,
    int DefSorbDmyId,
    int DmyHasChrDirType,
    long ThrowKind,
    int AtkSpEffect,
    int DefSpEffect)
{
    /// <summary>Full animation ID of the thrower (category × 1,000,000 + sub ID), 0 when it has none.</summary>
    public long AtkFullAnim => AtkAnimId <= 0 ? 0 : AtkAnimOffset * 1_000_000L + AtkAnimId;

    /// <summary>Full animation ID of the receiver, 0 when it has none (e.g. a deathblow the enemy plays no anim for).</summary>
    public long DefFullAnim => DefAnimId <= 0 ? 0 : DefAnimOffset * 1_000_000L + DefAnimId;

    /// <summary>Decodes a row from its bytes (at least <see cref="SekiroParamOffsets.ThrowRowSize"/>).</summary>
    public static ThrowRow Read(int id, ReadOnlySpan<byte> row)
    {
        if (row.Length < SekiroParamOffsets.ThrowRowSize)
            throw new ArgumentException($"A ThrowParam row is {SekiroParamOffsets.ThrowRowSize} bytes, got {row.Length}.", nameof(row));
        static int I32(ReadOnlySpan<byte> r, int o) => BinaryPrimitives.ReadInt32LittleEndian(r[o..]);
        static int U16(ReadOnlySpan<byte> r, int o) => BinaryPrimitives.ReadUInt16LittleEndian(r[o..]);
        static int S16(ReadOnlySpan<byte> r, int o) => BinaryPrimitives.ReadInt16LittleEndian(r[o..]);
        return new ThrowRow(id,
            I32(row, SekiroParamOffsets.ThrowAtkChrId),
            I32(row, SekiroParamOffsets.ThrowDefChrId),
            BinaryPrimitives.ReadSingleLittleEndian(row[SekiroParamOffsets.ThrowDist..]),
            I32(row, SekiroParamOffsets.ThrowTypeId),
            I32(row, SekiroParamOffsets.ThrowAtkAnimId),
            I32(row, SekiroParamOffsets.ThrowDefAnimId),
            U16(row, SekiroParamOffsets.ThrowAtkAnimOffset),
            U16(row, SekiroParamOffsets.ThrowDefAnimOffset),
            S16(row, SekiroParamOffsets.ThrowAtkSorbDmyId),
            S16(row, SekiroParamOffsets.ThrowDefSorbDmyId),
            row[SekiroParamOffsets.ThrowDmyHasChrDirType],
            BinaryPrimitives.ReadUInt32LittleEndian(row[SekiroParamOffsets.ThrowKind..]),
            I32(row, SekiroParamOffsets.ThrowAtkSpEffect),
            I32(row, SekiroParamOffsets.ThrowDefSpEffect));
    }

    /// <summary>Character number of a chr name ("c5400" → 5400, "c0000" → 0); null when it is not one.</summary>
    public static int? ChrNumber(string? chrName) =>
        chrName is { Length: >= 5 } && (chrName[0] == 'c' || chrName[0] == 'C') && int.TryParse(chrName.AsSpan(1, 4), out int n) ? n : null;

    /// <summary>"c0000" for 0, "c5400" for 5400.</summary>
    public static string ChrName(int chr) => $"c{chr:D4}";

    /// <summary>Identifies a row together with the animation categories its two sides play (see <see cref="Variants"/>).</summary>
    public string Key => $"{Id}/{AtkAnimOffset}/{DefAnimOffset}";

    /// <summary>
    /// The row as <paramref name="chr"/> can play it. An enemy's side with category 0 has no category of its own: the game
    /// adds the one the character is in (a100 in a boss's second phase), so a000_004100 and a100_004100 can both be that
    /// side. One row per category of <paramref name="animsWithSubId"/> (the full IDs in <paramref name="chr"/>'s TAE with
    /// the side's sub ID), with that side's offset set. When <paramref name="chr"/> is the thrower and
    /// <paramref name="startCategories"/> knows in which categories its attacks start this row's throw (AtkParam
    /// <c>throwFlag</c> "start throw" with the row's <see cref="ThrowTypeId"/>: the grab hit, which then plays the row's
    /// animation in the category the character is in), only those categories are kept (if any match). The player's rows,
    /// and rows whose side names its category, are returned as they are.
    /// </summary>
    public static List<ThrowRow> Variants(ThrowRow row, int chr, Func<int, IReadOnlyList<long>> animsWithSubId,
        Func<int, IReadOnlySet<int>?>? startCategories = null)
    {
        bool atk = row.AtkChrId == chr;
        int sub = atk ? row.AtkAnimId : row.DefAnimId;
        int offset = atk ? row.AtkAnimOffset : row.DefAnimOffset;
        if (chr == 0 || offset != 0 || sub <= 0 || sub >= 1_000_000) return [row];
        var anims = animsWithSubId(sub).Where(a => a % 1_000_000 == sub).Distinct().OrderBy(a => a).ToList();
        if (anims.Count == 0) return [row];
        if (atk && startCategories?.Invoke(row.ThrowTypeId) is { Count: > 0 } cats && anims.Count > 1)
        {
            var matching = anims.Where(a => cats.Contains((int)(a / 1_000_000))).ToList();
            if (matching.Count > 0) anims = matching;
        }
        return anims.Select(a => atk ? row with { AtkAnimOffset = (int)(a / 1_000_000) } : row with { DefAnimOffset = (int)(a / 1_000_000) }).ToList();
    }

    /// <summary>Rows where <paramref name="chr"/> is the thrower or the receiver (both sides of a row against itself count once).</summary>
    public static List<ThrowRow> Involving(IEnumerable<ThrowRow> rows, int chr) =>
        rows.Where(r => r.Id > 0 && (r.AtkChrId == chr || r.DefChrId == chr) && (r.AtkAnimId > 0 || r.DefAnimId > 0)).ToList();

    /// <summary>
    /// Anibnds that may hold <paramref name="fullAnim"/> of character <paramref name="chr"/> (file names in chr/, most
    /// likely first). Sekiro splits the player's clips: throws against an enemy live in c0000_cXXXX (named after that
    /// enemy), the rest in c0000_aXXx / c0000_a000_hi / ...; an enemy keeps its clips in its own anibnd.
    /// </summary>
    public static List<string> AnibndCandidates(int chr, long fullAnim, int? opponent)
    {
        string c = ChrName(chr);
        int category = (int)(fullAnim / 1_000_000);
        var list = new List<string>();
        if (opponent is int o)
        {
            list.Add($"{c}_{ChrName(o)}.anibnd.dcx");
            // a variant shares the base character's file: c0000's a227_600170 vs c7110 is in c0000_c7100
            if (o % 10 != 0) list.Add($"{c}_{ChrName(o / 10 * 10)}.anibnd.dcx");
            if (o % 100 != 0) list.Add($"{c}_{ChrName(o / 100 * 100)}.anibnd.dcx");
        }
        list.Add($"{c}_a{category / 100}xx.anibnd.dcx");
        list.Add($"{c}_a{category / 10:D2}x.anibnd.dcx");
        list.Add($"{c}.anibnd.dcx");
        list.Add($"{c}_a000_hi.anibnd.dcx");
        list.Add($"{c}_a000_md.anibnd.dcx");
        list.Add($"{c}_a000_lo.anibnd.dcx");
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
