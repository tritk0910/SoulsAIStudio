using System.Numerics;
using SoulsFormats;

namespace SoulsAiStudio.Core.Formats.Chr;

/// <summary>
/// Where a dummy poly sits, as the FLVER stores it: <see cref="Position"/> and the two direction vectors in the space of
/// the dummy's parent bone (at the bone's reference pose). Without <see cref="UseUpwardVector"/> the game takes world up.
/// </summary>
public readonly record struct DummyPlacement(Vector3 Position, Vector3 Forward, Vector3 Upward, bool UseUpwardVector)
{
    public static DummyPlacement Of(FLVER.Dummy d) => new(d.Position, d.Forward, d.Upward, d.UseUpwardVector);

    public void ApplyTo(FLVER.Dummy d)
    {
        d.Position = Position;
        d.Forward = Forward;
        d.Upward = Upward;
        d.UseUpwardVector = UseUpwardVector;
    }
}

/// <summary>
/// A change to the dummy polys of a character's model: move the first dummy with <see cref="ReferenceId"/>, or, with
/// <see cref="CloneFrom"/>, add a new dummy with that ID copied from the first dummy of <see cref="CloneFrom"/> (same
/// bones, flags, color) and placed at <see cref="Placement"/>.
/// </summary>
public sealed record DummyChange(short ReferenceId, short? CloneFrom, DummyPlacement Placement);

/// <summary>
/// The model of a <c>cXXXX.chrbnd.dcx</c> (its <c>.flver</c> entry) for reading and changing its dummy polys. Written
/// back with the binder's own DCX compression; every other entry is kept byte for byte.
/// </summary>
public sealed class ChrbndDummies
{
    private readonly BND4 _bnd;
    private readonly BinderFile _entry;

    public FLVER2 Flver { get; }
    public string EntryName => _entry.Name;
    public string CompressionName => _bnd.Compression?.Type.ToString() ?? "none";

    private ChrbndDummies(BND4 bnd, BinderFile entry, FLVER2 flver)
    {
        _bnd = bnd;
        _entry = entry;
        Flver = flver;
    }

    /// <summary>Reads a chrbnd; throws <see cref="InvalidDataException"/> when it is not one or has no FLVER.</summary>
    public static ChrbndDummies Read(byte[] chrbnd)
    {
        BND4 bnd;
        try { bnd = BND4.Read(chrbnd); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new InvalidDataException("The chrbnd can't be read: " + ex.Message, ex); }
        var entry = bnd.Files.Where(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.ID).FirstOrDefault()
                    ?? throw new InvalidDataException("This chrbnd has no .flver model.");
        FLVER2 flver;
        try { flver = FLVER2.Read(entry.Bytes); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new InvalidDataException($"{entry.Name}: {ex.Message}", ex); }
        return new ChrbndDummies(bnd, entry, flver);
    }

    public FLVER.Dummy? First(short id) => Flver.Dummies.FirstOrDefault(d => d.ReferenceID == id);

    public bool Has(short id) => Flver.Dummies.Any(d => d.ReferenceID == id);

    /// <summary>The smallest dummy ID ≥ <paramref name="from"/> that the model does not use yet (null when none is left).</summary>
    public short? FreeId(int from) => FreeId(Flver.Dummies.Select(d => (int)d.ReferenceID), from);

    public static short? FreeId(IEnumerable<int> used, int from)
    {
        var set = used.ToHashSet();
        for (int id = Math.Max(0, from); id <= short.MaxValue; id++)
            if (!set.Contains(id)) return (short)id;
        return null;
    }

    /// <summary>Applies <paramref name="changes"/> in order to <see cref="Flver"/>; throws when one cannot be applied (nothing is undone).</summary>
    public void Apply(IEnumerable<DummyChange> changes)
    {
        foreach (var c in changes)
        {
            if (c.CloneFrom is short src)
            {
                if (Has(c.ReferenceId)) throw new InvalidOperationException($"Dummy poly {c.ReferenceId} already exists.");
                var from = First(src) ?? throw new InvalidOperationException($"Dummy poly {src} (to copy) does not exist.");
                var d = new FLVER.Dummy(from) { ReferenceID = c.ReferenceId };
                c.Placement.ApplyTo(d);
                Flver.Dummies.Add(d);
            }
            else
            {
                var d = First(c.ReferenceId) ?? throw new InvalidOperationException($"Dummy poly {c.ReferenceId} does not exist.");
                c.Placement.ApplyTo(d);
            }
        }
    }

    /// <summary>The chrbnd with the model as it is now, compressed like the original.</summary>
    public byte[] Write()
    {
        byte[] old = _entry.Bytes;
        _entry.Bytes = Flver.Write();
        try { return _bnd.Write(); }
        finally { _entry.Bytes = old; }
    }
}
