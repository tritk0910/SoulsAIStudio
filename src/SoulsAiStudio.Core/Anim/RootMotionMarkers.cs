using SoulsAiStudio.Core.Combo;

namespace SoulsAiStudio.Core.Anim;

/// <summary>A moment of an attack anim where the root travel matters, in TAE frames.</summary>
/// <param name="Kind">Hitbox (AttackBehavior / CommonBehavior window start), Bullet (bullet spawn) or ComboCut (JumpTable flag 23).</param>
/// <param name="EndFrame">End of the window (hitbox / JumpTable), same as Frame for a bullet.</param>
public sealed record RootMotionMarker(RootMotionMarkerKind Kind, float Frame, float EndFrame, string Label);

public enum RootMotionMarkerKind { Hitbox, Bullet, ComboCut }

/// <summary>
/// Picks the frames a lunge is measured to: each hitbox window (Sekiro TAE AttackBehavior 1 / CommonBehavior 5), bullet
/// spawn (Bullet 2 / 4) and the "End If AI ComboAttack Queued" cut (JumpTable type 0, FlagType s32@0 = 23). Event ids come
/// from <see cref="SekiroBehaviorEvents"/> / <see cref="ComboScript"/>, not the UI.
/// </summary>
public static class RootMotionMarkers
{
    /// <summary>TAE ChrActionFlag ("JumpTable") event type; its FlagType is the s32 at offset 0.</summary>
    public const int JumpTableType = 0;

    public static IReadOnlyList<RootMotionMarker> Find(IEnumerable<TaeEventData> events)
    {
        var list = new List<RootMotionMarker>();
        foreach (var e in events)
        {
            switch (e.Type)
            {
                case SekiroBehaviorEvents.AttackBehavior or SekiroBehaviorEvents.CommonBehavior:
                    list.Add(new RootMotionMarker(RootMotionMarkerKind.Hitbox, e.Frame, e.EndFrame, $"{SekiroBehaviorEvents.Name(e.Type)} {Judge(e)}".Trim()));
                    break;
                case SekiroBehaviorEvents.Bullet or SekiroBehaviorEvents.BulletMidair:
                    list.Add(new RootMotionMarker(RootMotionMarkerKind.Bullet, e.Frame, e.Frame, $"{SekiroBehaviorEvents.Name(e.Type)} {Judge(e)}".Trim()));
                    break;
                case JumpTableType when e.Params.Length >= 4 && BitConverter.ToInt32(e.Params, 0) == ComboScript.EnemyComboAtkFlag:
                    list.Add(new RootMotionMarker(RootMotionMarkerKind.ComboCut, e.Frame, e.EndFrame, "ComboAttack Queued"));
                    break;
            }
        }
        return list.OrderBy(m => m.Frame).ThenBy(m => m.Kind).ToList();
    }

    private static string Judge(TaeEventData e)
    {
        int off = SekiroBehaviorEvents.JudgeIdOffset(e.Type);
        return off >= 0 && e.Params.Length >= off + 4 ? $"(judge {BitConverter.ToInt32(e.Params, off)})" : "";
    }
}
