using System.Globalization;
using System.Text.RegularExpressions;

namespace SoulsAiStudio.Core.Anim.Behavior;

/// <summary>
/// What the behavior needs so a new animation slot (Animation Slots → Add) can be played: the default
/// <see cref="HkbRequest"/>, or why nothing is needed / possible.
/// <list type="bullet">
/// <item>A clip already plays aXXX_YYYYYY: nothing to do.</item>
/// <item>A state already plays YYYYYY under another offset (Attack3050 has a100_003050, the new slot is a000_003050):
/// a <see cref="HkbEditMode.Variation"/> in that CMSG.</item>
/// <item>Otherwise a <see cref="HkbEditMode.NewState"/> copied from the template anim's state (the Override HKX source or
/// the selected anim), named after it with the number swapped (Attack3005 → Attack3120); with no usable template,
/// from Attack3000 for an NPC attack id.</item>
/// </list>
/// </summary>
public sealed record NewAnimBehaviorPlan(string AnimationName, HkbRequest? Request, string Summary, IReadOnlyList<string> States)
{
    private static readonly Regex ClipNameRe = new(@"^(a\d+)_(\d+)(.*)$", RegexOptions.CultureInvariant);

    public bool NeedsChange => Request != null;

    public static string AnimationNameOf(int fullAnimId) =>
        $"a{(fullAnimId / 1_000_000).ToString("D3", CultureInfo.InvariantCulture)}_{(fullAnimId % 1_000_000).ToString("D6", CultureInfo.InvariantCulture)}";

    /// <param name="newAnimId">Full anim id of the new slot (category × 1,000,000 + sub id).</param>
    /// <param name="templateAnimId">Anim whose state is copied when a new state is needed (Override HKX source / selected anim), or null.</param>
    public static NewAnimBehaviorPlan For(HkbGraph graph, int newAnimId, int? templateAnimId)
    {
        var d = new HkbDuplicator(graph);
        string anim = AnimationNameOf(newAnimId);
        string offset = anim[..4];
        int sub = newAnimId % 1_000_000;

        var playing = d.ClipsPlaying(anim);
        if (playing.Count > 0)
        {
            var states = StatesOf(d, playing);
            return new NewAnimBehaviorPlan(anim, null, $"Already in the behavior ({string.Join(", ", states.DefaultIfEmpty(graph.NameOf(playing[0])))}): nothing to change.", states);
        }

        // Same number, other offset: a variation in that state's CMSG.
        foreach (object clip in graph.ObjectsOfType(HkbGraph.ClipType))
        {
            if (HkbDuplicator.AnimNumber(graph.Get(clip, "animationName") as string) != sub) continue;
            List<HkbChain> chains;
            try { chains = d.FindChains(graph.NameOf(clip)); }
            catch (BehaviorException) { continue; }
            int index = chains.FindIndex(c => c.Cmsg != null);
            if (index < 0) continue;
            var chain = chains[index];
            string clipName = UniqueClipName(graph, RenameClip(graph.NameOf(clip), offset, sub));
            var req = new HkbRequest(HkbEditMode.Variation, graph.NameOf(clip), clipName, anim, ChainIndex: index);
            return new NewAnimBehaviorPlan(anim, req,
                $"Add {clipName} to {graph.NameOf(chain.Cmsg!)} (state {graph.NameOf(chain.StateInfo)} already plays {graph.Get(clip, "animationName")}).",
                [graph.NameOf(chain.StateInfo)]);
        }

        // A new state, copied from the template's state.
        if (templateAnimId is int t && t != newAnimId && FromTemplate(d, AnimationNameOf(t), anim, offset, sub) is { } fromTemplate)
            return fromTemplate;
        if (sub is >= 3000 and <= 3999 && FromState(d, "Attack3000", anim, offset, sub, $"Attack{sub}") is { } attack)
            return attack;

        string why = templateAnimId is int t2
            ? $"{AnimationNameOf(t2)} isn't played by any state of this behavior, so there's no state to copy."
            : "Pick an animation to copy the state from (Override HKX source or the selected animation).";
        return new NewAnimBehaviorPlan(anim, null, "Can't add it automatically: " + why, []);
    }

    private static NewAnimBehaviorPlan? FromTemplate(HkbDuplicator d, string templateAnim, string anim, string offset, int sub)
    {
        var g = d.Graph;
        foreach (object clip in d.ClipsPlaying(templateAnim))
        {
            List<HkbChain> chains;
            try { chains = d.FindChains(g.NameOf(clip)); }
            catch (BehaviorException) { continue; }
            if (chains.Count == 0) continue;
            int templateSub = HkbDuplicator.AnimNumber(templateAnim) ?? -1;
            string state = StateName(g.NameOf(chains[0].StateInfo), templateSub, sub);
            if (g.FindByName(state, HkbGraph.StateInfoType).Count > 0) state = UniqueName(g, state);
            string clipName = UniqueClipName(g, RenameClip(g.NameOf(clip), offset, sub));
            var req = new HkbRequest(HkbEditMode.NewState, g.NameOf(clip), clipName, anim, state);
            return new NewAnimBehaviorPlan(anim, req,
                $"New state {state} (event W_{state}) copied from {g.NameOf(chains[0].StateInfo)}, playing {clipName}.", [state]);
        }
        return null;
    }

    private static NewAnimBehaviorPlan? FromState(HkbDuplicator d, string sourceState, string anim, string offset, int sub, string state)
    {
        var g = d.Graph;
        if (g.FindByName(state, HkbGraph.StateInfoType).Count > 0) return null;
        var src = g.FindByName(sourceState, HkbGraph.StateInfoType).FirstOrDefault();
        if (src == null || g.Pointer(src, "generator") is not { } cmsg || g.TypeOf(cmsg) != HkbGraph.CmsgType) return null;
        var clips = g.Pointers(cmsg, "generators").Where(c => c != null && g.TypeOf(c) == HkbGraph.ClipType).Cast<object>().ToList();
        object? clip = clips.FirstOrDefault(c => (g.Get(c, "animationName") as string ?? "").StartsWith(offset + "_", StringComparison.Ordinal)) ?? clips.FirstOrDefault();
        if (clip == null) return null;
        var chains = d.FindChains(g.NameOf(clip));
        int index = Math.Max(0, chains.FindIndex(c => c.StateInfo == src));
        string clipName = UniqueClipName(g, RenameClip(g.NameOf(clip), offset, sub));
        var req = new HkbRequest(HkbEditMode.NewState, g.NameOf(clip), clipName, anim, state, ChainIndex: index);
        return new NewAnimBehaviorPlan(anim, req, $"New state {state} (event W_{state}) copied from {sourceState}, playing {clipName}.", [state]);
    }

    private static List<string> StatesOf(HkbDuplicator d, List<object> clips)
    {
        var names = new List<string>();
        foreach (object clip in clips)
        {
            try { names.AddRange(d.FindChains(d.Graph.NameOf(clip)).Select(c => d.Graph.NameOf(c.StateInfo))); }
            catch (BehaviorException) { }
        }
        return names.Distinct().ToList();
    }

    /// <summary>The template clip's name with the offset and number swapped, keeping its width and suffix (a000_003005_hkx_AutoSet_01 → a000_003120_hkx_AutoSet_01).</summary>
    public static string RenameClip(string templateClip, string offset, int sub)
    {
        var m = ClipNameRe.Match(templateClip);
        string n = sub.ToString(CultureInfo.InvariantCulture);
        return m.Success ? $"{offset}_{n.PadLeft(m.Groups[2].Value.Length, '0')}{m.Groups[3].Value}" : $"{offset}_{n.PadLeft(6, '0')}";
    }

    /// <summary>The template state's name with its number swapped (Attack3005 → Attack3120); else name + number.</summary>
    public static string StateName(string templateState, int templateSub, int sub)
    {
        string s = sub.ToString(CultureInfo.InvariantCulture);
        if (templateSub >= 0)
        {
            string t = templateSub.ToString(CultureInfo.InvariantCulture);
            int at = templateState.LastIndexOf(t, StringComparison.Ordinal);
            if (at >= 0) return templateState[..at] + s + templateState[(at + t.Length)..];
        }
        var digits = Regex.Match(templateState, @"\d+(?!.*\d)");
        if (digits.Success) return templateState[..digits.Index] + s + templateState[(digits.Index + digits.Length)..];
        return templateState + s;
    }

    private static string UniqueClipName(HkbGraph g, string name) => g.FindByName(name).Count == 0 ? name : UniqueName(g, name);

    private static string UniqueName(HkbGraph g, string name)
    {
        for (int i = 2; ; i++)
        {
            string candidate = $"{name}_{i.ToString(CultureInfo.InvariantCulture)}";
            if (g.FindByName(candidate).Count == 0) return candidate;
        }
    }
}
