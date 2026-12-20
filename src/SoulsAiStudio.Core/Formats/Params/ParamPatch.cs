using System.Buffers.Binary;
using SoulsFormats;

namespace SoulsAiStudio.Core.Formats.Params;

/// <summary>
/// Changes a few bytes of one row of one param inside a <c>gameparam.parambnd.dcx</c>, in place: the row table, the
/// other rows, the names and every other param stay byte for byte (no paramdef needed, nothing is re-laid out). The
/// binder is written back with its own DCX compression. Little-endian params only (PC).
/// </summary>
public static class ParamPatch
{
    /// <summary>Offset of row <paramref name="id"/>'s data in a PARAM file; null when the param has no such row.</summary>
    public static long? RowDataOffset(ReadOnlySpan<byte> param, int id)
    {
        foreach (var (rowId, data) in Rows(param))
            if (rowId == id) return data;
        return null;
    }

    /// <summary>Every row of a PARAM file: ID and data offset, in file order.</summary>
    public static List<(int Id, long DataOffset)> Rows(ReadOnlySpan<byte> param)
    {
        if (param.Length < 0x30) throw new InvalidDataException("Too short for a param.");
        if (param[0x2C] == 0xFF) throw new InvalidDataException("Big-endian params are not supported.");
        byte format = param[0x2D];
        bool flag01 = (format & 0x01) != 0, intData = (format & 0x02) != 0, longData = (format & 0x04) != 0;
        int rowCount = BinaryPrimitives.ReadUInt16LittleEndian(param[0x0A..]);
        int table = 0x30 + ((flag01 && intData) || longData ? 0x10 : 0);
        int size = longData ? 0x18 : 0x0C;
        if (table + (long)rowCount * size > param.Length) throw new InvalidDataException("The row table goes past the end of the param.");
        var rows = new List<(int, long)>(rowCount);
        for (int i = 0; i < rowCount; i++)
        {
            var row = param.Slice(table + i * size, size);
            rows.Add((BinaryPrimitives.ReadInt32LittleEndian(row),
                longData ? BinaryPrimitives.ReadInt64LittleEndian(row[8..]) : BinaryPrimitives.ReadUInt32LittleEndian(row[4..])));
        }
        return rows;
    }

    /// <summary>
    /// The parambnd with <paramref name="bytes"/> written at <paramref name="fieldOffset"/> of row <paramref name="rowId"/>
    /// of the param whose entry name ends with <paramref name="paramFileName"/> (<c>ThrowParam.param</c>). Throws when
    /// the param or the row is missing or the field is past the row's data.
    /// </summary>
    public static byte[] WithRowBytes(byte[] parambnd, string paramFileName, int rowId, int fieldOffset, ReadOnlySpan<byte> bytes, int rowSize)
    {
        BND4 bnd;
        try { bnd = BND4.Read(parambnd); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new InvalidDataException("The parambnd can't be read: " + ex.Message, ex); }
        var entry = bnd.Files.FirstOrDefault(f => f.Name.Replace('/', '\\').EndsWith("\\" + paramFileName, StringComparison.OrdinalIgnoreCase)
                                                  || f.Name.Equals(paramFileName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"{paramFileName} is not in the parambnd.");
        byte[] param = entry.Bytes.ToArray();
        long data = RowDataOffset(param, rowId) ?? throw new InvalidDataException($"{paramFileName} has no row {rowId}.");
        if (fieldOffset < 0 || fieldOffset + bytes.Length > rowSize || data + rowSize > param.Length)
            throw new InvalidDataException($"{paramFileName} row {rowId}: field 0x{fieldOffset:X} is outside the row.");
        bytes.CopyTo(param.AsSpan((int)data + fieldOffset));
        entry.Bytes = param;
        return bnd.Write();
    }

    /// <summary>
    /// The parambnd with ThrowParam row <paramref name="rowId"/>'s <c>atkSorbDmyId</c> (<paramref name="thrower"/>) or
    /// <c>defSorbDmyId</c> set to <paramref name="dummyId"/>: the dummy poly that holds the two characters together.
    /// </summary>
    public static byte[] WithThrowSorbDummy(byte[] parambnd, int rowId, bool thrower, short dummyId)
    {
        Span<byte> v = stackalloc byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(v, dummyId);
        return WithRowBytes(parambnd, "ThrowParam.param", rowId,
            thrower ? SekiroParamOffsets.ThrowAtkSorbDmyId : SekiroParamOffsets.ThrowDefSorbDmyId, v, SekiroParamOffsets.ThrowRowSize);
    }

    /// <summary>Row <paramref name="rowId"/> of ThrowParam in a parambnd (null when it has none), e.g. to check a write.</summary>
    public static ThrowRow? ReadThrowRow(byte[] parambnd, int rowId)
    {
        var bnd = BND4.Read(parambnd);
        var entry = bnd.Files.FirstOrDefault(f => f.Name.EndsWith("ThrowParam.param", StringComparison.OrdinalIgnoreCase));
        if (entry == null) return null;
        var param = entry.Bytes;
        return RowDataOffset(param, rowId) is long o ? ThrowRow.Read(rowId, param.AsSpan((int)o, SekiroParamOffsets.ThrowRowSize)) : null;
    }
}
