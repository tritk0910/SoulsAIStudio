using SoulsFormats;

namespace SoulsAiStudio.Core.Anim.Behavior;

/// <summary>
/// A character's <c>cXXXX.behbnd.dcx</c> and its behavior graph entry: <c>Behaviors\c9997.hkx</c> for enemies (each
/// enemy carries its own copy of the generic NPC behavior), <c>Behaviors\c0000.hkx</c> for the player. Mods may hold
/// it as hktagfile XML instead (<c>Behaviors\c9997.xml</c>), which the game also loads. Written back with the
/// binder's own DCX compression; every other entry is kept as is.
/// </summary>
public sealed class BehaviorBinder
{
    private readonly BND4 _bnd;
    private readonly BinderFile _entry;

    public string EntryName => _entry.Name;
    /// <summary>File name of the entry (<c>c9997.xml</c>).</summary>
    public string EntryFileName => Path.GetFileName(_entry.Name.Replace('\\', '/'));
    public byte[] EntryBytes => _entry.Bytes;
    public bool IsXml => LooksLikeXml(_entry.Bytes);
    /// <summary>The player's behavior (c0000), whose new states also need <c>c0000_cmsg.hks</c>.</summary>
    public bool IsPlayer => EntryFileName.StartsWith("c0000", StringComparison.OrdinalIgnoreCase);
    public string CompressionName => _bnd.Compression?.Type.ToString() ?? "none";

    private BehaviorBinder(BND4 bnd, BinderFile entry)
    {
        _bnd = bnd;
        _entry = entry;
    }

    public static BehaviorBinder Read(byte[] behbnd)
    {
        BND4 bnd;
        try
        {
            bnd = BND4.Read(behbnd);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new BehaviorException("The behbnd can't be read: " + ex.Message);
        }
        var behaviors = bnd.Files.Where(f => f.Name.Replace('/', '\\').Contains("\\Behaviors\\", StringComparison.OrdinalIgnoreCase)
                                             || f.Name.StartsWith("Behaviors\\", StringComparison.OrdinalIgnoreCase)).ToList();
        // c9997 (NPC) or c0000 (player) is the graph with the states; the character's own one is a small helper.
        var entry = behaviors.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is "c9997" or "c0000")
                    ?? behaviors.OrderByDescending(f => f.Bytes.Length).FirstOrDefault()
                    ?? throw new BehaviorException("This behbnd has no Behaviors\\ file.");
        return new BehaviorBinder(bnd, entry);
    }

    public HkbGraph LoadGraph() => IsXml ? new HkbXmlGraph(_entry.Bytes) : new HkbObjectGraph(_entry.Bytes);

    /// <summary>The behbnd with the behavior entry replaced, compressed like the original.</summary>
    public byte[] WithBehavior(byte[] behavior)
    {
        byte[] old = _entry.Bytes;
        _entry.Bytes = behavior;
        try
        {
            return _bnd.Write();
        }
        finally
        {
            _entry.Bytes = old;
        }
    }

    public static bool LooksLikeXml(ReadOnlySpan<byte> data)
    {
        int i = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
        return i < data.Length && data[i] == (byte)'<';
    }
}

/// <summary>
/// Where a character's behavior files are read from and written to: the mod folder's copy when it has one, else the
/// game's; writes always go to the mod folder (<c>chr\cXXXX.behbnd.dcx</c>, <c>action\eventnameid.txt</c>,
/// <c>action\statenameid.txt</c>, <c>action\script\c0000_cmsg.hks</c>).
/// </summary>
public sealed record BehaviorLocations(string Behbnd, string BehbndTarget, string? EventIds, string EventIdsTarget,
    string? StateIds, string StateIdsTarget, string? Hks, string HksTarget, string? UnpackedEntry)
{
    /// <param name="chrDir">Folder of the loaded anibnd (its behbnd sits next to it).</param>
    public static BehaviorLocations? Find(string chrName, string? chrDir, string? modDir, string? gameDir)
    {
        string file = chrName + ".behbnd.dcx";
        string? Existing(params string?[] paths) => paths.FirstOrDefault(p => p != null && File.Exists(p));
        string? In(string? root, params string[] parts) => string.IsNullOrWhiteSpace(root) ? null : Path.Combine([root, .. parts]);

        string? behbnd = Existing(In(chrDir, file), In(modDir, "chr", file), In(gameDir, "chr", file));
        if (behbnd == null) return null;
        // Written into the mod folder; without one, next to the loaded anibnd (the app's write policy decides if that's allowed).
        string behbndTarget = In(modDir, "chr", file) ?? In(chrDir, file) ?? behbnd;
        string? root = modDir ?? (chrDir != null ? Path.GetDirectoryName(chrDir) : null);
        string Target(params string[] parts) => In(root, parts) ?? Path.Combine(parts);

        string? unpacked = Path.Combine(Path.GetDirectoryName(behbndTarget) ?? "", chrName + "-behbnd-dcx");
        return new BehaviorLocations(
            behbnd, behbndTarget,
            Existing(In(modDir, "action", "eventnameid.txt"), In(gameDir, "action", "eventnameid.txt")), Target("action", "eventnameid.txt"),
            Existing(In(modDir, "action", "statenameid.txt"), In(gameDir, "action", "statenameid.txt")), Target("action", "statenameid.txt"),
            Existing(In(modDir, "action", "script", "c0000_cmsg.hks"), In(gameDir, "action", "script", "c0000_cmsg.hks")), Target("action", "script", "c0000_cmsg.hks"),
            Directory.Exists(unpacked) ? unpacked : null);
    }
}
