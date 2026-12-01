using SoulsFormats;

namespace SoulsAiStudio.Core.Tae;

/// <summary>
/// Reads the TAE events of every animation in an anibnd, keyed by full animation ID as DS Anim Studio numbers them
/// (Sekiro: category × 1,000,000 + sub ID). Only the TAE files are read, no HKX, so a whole character takes a few ms.
/// Mirrors DSAS <c>DSAProj.INNER_GenerateFromAnibnd</c>: TAE binder IDs 3000000–3099999 (5000000–5099999 when the binder
/// has file 9999999); enemy TAEs store full IDs, the player's (c0000) store sub IDs per category = binder ID offset.
/// The first TAE holding an ID wins, as in DSAS.
/// </summary>
public static class TaeAnibndReader
{
    /// <summary>Sekiro animation IDs: aXXX_YYYYYY.</summary>
    public const long CategoryMultiplier = 1_000_000;

    public static Dictionary<long, IReadOnlyList<TaeEvent>> ReadEvents(string anibndPath)
    {
        // DCX_KRAK needs Oodle loaded (the app loads it from the game folder at startup).
        var bnd = BND4.Read(anibndPath);
        bool isPlayer = Path.GetFileName(anibndPath).StartsWith("c0000", StringComparison.OrdinalIgnoreCase);
        bool ver0001 = bnd.Files.Any(f => f.ID == 9999999);
        int root = ver0001 ? 5000000 : 3000000, max = root + 99999;

        var result = new Dictionary<long, IReadOnlyList<TaeEvent>>();
        foreach (var file in bnd.Files)
        {
            if (file.ID < root || file.ID > max || file.Bytes.Length < 4) continue;
            var tae = TAE.Read(file.Bytes);
            int bindIndex = file.ID - root;
            foreach (var anim in tae.Animations)
            {
                long id = isPlayer ? CategoryMultiplier * bindIndex + anim.ID : anim.ID;
                result.TryAdd(id, anim.Events.Select(e => new TaeEvent(e.Type, e.Unk04, e.StartTime, e.EndTime,
                    e.GetParameterBytes(tae.BigEndian) ?? Array.Empty<byte>())).ToList());
            }
        }
        return result;
    }
}
