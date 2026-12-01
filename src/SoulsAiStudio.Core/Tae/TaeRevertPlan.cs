// Revert-to-game planning, after Smithbox 3.0's Time Act Editor (Framework/TimeActRevert.cs, TimeActRevertActions.cs;
// https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3; see THIRD_PARTY.md).
// Smithbox reverts its own TAE objects; here the plans are plain indices so the app applies them to DS Anim Studio's
// actions (keeping the action objects, and their rows, wherever the game has the event).
namespace SoulsAiStudio.Core.Tae;

/// <summary>One step of reverting an animation: keep (and reset) a current event, or add a copy of a game event.</summary>
/// <param name="CurrentIndex">Index of the current event that becomes the game's event <paramref name="VanillaIndex"/>, or null to add a new one.</param>
public readonly record struct TaeRevertStep(int? CurrentIndex, int VanillaIndex);

/// <summary>Plans for putting events back as the game has them, from a <see cref="TaeEventMatch"/>.</summary>
public static class TaeRevertPlan
{
    /// <summary>The current events the game has in another form (index of each, with its game event's index).</summary>
    public static List<(int Current, int Vanilla)> RevertibleEvents(TaeEventMatch match)
    {
        var list = new List<(int, int)>();
        for (int i = 0; i < match.VanillaIndex.Count; i++)
            if (match.StatusOf(i) == TaeVanillaStatus.Modified) list.Add((i, match.VanillaIndex[i]));
        return list;
    }

    /// <summary>
    /// Where a removed game event goes back into the current list: right after the current event matched to the nearest
    /// game event before it, else right before the current event matched to the nearest game event after it, else at the
    /// end. So restoring every removed event in game order gives back the game's order around the kept events.
    /// </summary>
    public static int RestoreIndex(TaeEventMatch match, int vanillaIndex)
    {
        var currentOf = new Dictionary<int, int>();
        for (int i = 0; i < match.VanillaIndex.Count; i++)
            if (match.VanillaIndex[i] >= 0) currentOf[match.VanillaIndex[i]] = i;
        for (int j = vanillaIndex - 1; j >= 0; j--)
            if (currentOf.TryGetValue(j, out int i)) return i + 1;
        int best = -1;
        foreach (var (v, i) in currentOf)
            if (v > vanillaIndex && (best < 0 || i < best)) best = i;
        return best >= 0 ? best : match.VanillaIndex.Count;
    }

    /// <summary>
    /// The whole animation as the game has it, in the game's order: each game event either reuses the current event
    /// matched to it (its values are then reset to the game's) or is added. Current events with no game event are dropped.
    /// </summary>
    public static List<TaeRevertStep> RevertAnimation(TaeEventMatch match, int vanillaCount)
    {
        var currentOf = new Dictionary<int, int>();
        for (int i = 0; i < match.VanillaIndex.Count; i++)
            if (match.VanillaIndex[i] >= 0) currentOf[match.VanillaIndex[i]] = i;
        var steps = new List<TaeRevertStep>(vanillaCount);
        for (int j = 0; j < vanillaCount; j++)
            steps.Add(new TaeRevertStep(currentOf.TryGetValue(j, out int i) ? i : null, j));
        return steps;
    }
}
