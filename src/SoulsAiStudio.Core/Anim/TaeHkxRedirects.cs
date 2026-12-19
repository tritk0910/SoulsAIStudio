using SoulsFormats;

namespace SoulsAiStudio.Core.Anim;

/// <summary>
/// Which HKX clip an animation actually plays, from the TAE files of an anibnd: an animation can take another's clip
/// (<c>ImportsHKX</c> + source ID) or be a full copy of another animation (<c>ImportOtherAnim</c>). Sekiro's player does
/// this a lot: the deathblow a242_510000 (Isshin) plays a228_510000's clip. TAE file N (binder ID 5000000 + N) holds the
/// animations of category N; IDs inside are sub IDs.
/// </summary>
public sealed class TaeHkxRedirects
{
    public const int TaeBinderIdBase = 5_000_000;
    private readonly Dictionary<long, long> _to = new();

    /// <summary>Animations found in the TAE files (full IDs), redirected or not.</summary>
    public int AnimationCount { get; private set; }

    public static TaeHkxRedirects FromBinder(IBinder anibnd)
    {
        var r = new TaeHkxRedirects();
        foreach (var f in anibnd.Files)
        {
            if (f.ID < TaeBinderIdBase || f.ID >= TaeBinderIdBase + 1_000_000 || !f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)) continue;
            TAE tae;
            try { tae = TAE.Read(f.Bytes); }
            catch (Exception) { continue; } // a TAE this reader does not know: its animations play their own clips
            long category = f.ID - TaeBinderIdBase;
            foreach (var a in tae.Animations)
            {
                long full = a.ID >= 1_000_000 ? a.ID : category * 1_000_000 + a.ID;
                r.AnimationCount++;
                long source = a.MiniHeader switch
                {
                    TAE.Animation.AnimMiniHeader.Standard { ImportsHKX: true, ImportHKXSourceAnimID: > 0 } s => s.ImportHKXSourceAnimID,
                    TAE.Animation.AnimMiniHeader.ImportOtherAnim { ImportFromAnimID: > 0 } i => i.ImportFromAnimID,
                    _ => -1,
                };
                if (source > 0 && source != full) r._to[full] = source;
            }
        }
        return r;
    }

    /// <summary>Full ID of the clip <paramref name="fullAnim"/> plays (itself when it is not redirected; chains followed, loops stop).</summary>
    public long ClipOf(long fullAnim)
    {
        long id = fullAnim;
        for (int i = 0; i < 16 && _to.TryGetValue(id, out long next); i++) id = next;
        return id;
    }
}
