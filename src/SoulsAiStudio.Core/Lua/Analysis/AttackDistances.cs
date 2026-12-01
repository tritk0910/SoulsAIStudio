using System.Globalization;
using SoulsAiStudio.Core.Lua.Syntax;

namespace SoulsAiStudio.Core.Lua.Analysis;

/// <summary>
/// One <c>:AddSubGoal(GOAL_X, life, animId, target, successDist, ...)</c> with a literal anim id and the distance argument.
/// Sekiro's common attack goals take the success distance as the 5th argument: the attack is started once the target is
/// within it (9999 = no check, e.g. ComboRepeat / ComboFinal). Read for the distance / reach view (CLAUDE.md P1 #10).
/// </summary>
/// <param name="Line">0-based line of the anim id.</param>
/// <param name="Distance">The value when it is a number literal or a local assigned a number in the file; else null.</param>
/// <param name="DistanceText">The argument as written (e.g. <c>4.5</c>, <c>f_dist</c>, <c>a + 1</c>); empty when absent.</param>
public sealed record AttackDistance(int Line, int AnimId, string GoalType, string Target, double? Distance, string DistanceText)
{
    /// <summary>9999 or more: the goal does not wait for a distance.</summary>
    public bool NoCheck => Distance is >= 9999;
}

/// <summary>Finds the success distance passed with each literal anim id to <c>AddSubGoal</c> (see <see cref="AttackDistance"/>).</summary>
public static class AttackDistances
{
    public static IReadOnlyList<AttackDistance> Build(string src) => Build(src, LuaLexer.Tokenize(src));

    public static IReadOnlyList<AttackDistance> Build(string src, IReadOnlyList<LuaToken> all)
    {
        var t = all.Where(x => x.Kind != LuaTokenKind.Comment).ToList();
        var result = new List<AttackDistance>();
        var numbers = new Dictionary<string, double>(StringComparer.Ordinal); // local f_dist = 4.5 (last assignment before use)
        for (int j = 0; j + 7 < t.Count; j++)
        {
            if (t[j].Kind == LuaTokenKind.Identifier && t[j + 1].Is(src, "=")
                && !(j > 0 && (t[j - 1].Is(src, ".") || t[j - 1].Is(src, ":") || t[j - 1].Is(src, ",")))
                && ReadNumber(src, t, j + 2, out double v, out int after)
                && (after >= t.Count || t[after].Text(src) is not ("+" or "-" or "*" or "/" or "%" or "^" or ".." or "," or ".")))
                numbers[t[j].Text(src).ToString()] = v;

            // : AddSubGoal ( GOAL , life , animId , target , dist
            if (!t[j].Is(src, ":") || !t[j + 1].Is(src, "AddSubGoal") || !t[j + 2].Is(src, "(")) continue;
            if (t[j + 3].Kind != LuaTokenKind.Identifier || !t[j + 4].Is(src, ",")) continue;
            int k = j + 5;
            if (t[k].Is(src, "-")) k++;
            if (!t[k + 1].Is(src, ",")) continue;
            int animTok = k + 2;
            int? anim = null;
            if (t[animTok].Kind == LuaTokenKind.Number && int.TryParse(t[animTok].Text(src), out int a)) anim = a;
            else if (t[animTok].Kind == LuaTokenKind.Identifier && numbers.TryGetValue(t[animTok].Text(src).ToString(), out double av)
                     && av == Math.Floor(av) && !IsAccess(src, t, animTok + 1)) anim = (int)av;
            if (anim == null || animTok + 1 >= t.Count || !t[animTok + 1].Is(src, ",")) continue;

            var (target, afterTarget) = Argument(src, t, animTok + 2);
            string distText = "";
            double? dist = null;
            if (afterTarget < t.Count && t[afterTarget].Is(src, ","))
            {
                var (text, end) = Argument(src, t, afterTarget + 1);
                distText = text;
                if (ReadNumber(src, t, afterTarget + 1, out double d, out int n) && n == end) dist = d;
                else if (end == afterTarget + 2 && t[afterTarget + 1].Kind == LuaTokenKind.Identifier
                         && numbers.TryGetValue(text, out double viaLocal)) dist = viaLocal;
            }
            result.Add(new AttackDistance(t[animTok].Line, anim.Value, t[j + 3].Text(src).ToString(), target, dist, distText));
        }
        return result;
    }

    private static bool IsAccess(string src, List<LuaToken> t, int i) =>
        i < t.Count && (t[i].Is(src, ".") || t[i].Is(src, ":") || t[i].Is(src, "(") || t[i].Is(src, "["));

    /// <summary>A number literal, optionally negative, at <paramref name="i"/>; <paramref name="after"/> = next token.</summary>
    private static bool ReadNumber(string src, List<LuaToken> t, int i, out double value, out int after)
    {
        value = 0;
        after = i;
        bool neg = i < t.Count && t[i].Is(src, "-");
        int n = neg ? i + 1 : i;
        if (n >= t.Count || t[n].Kind != LuaTokenKind.Number) return false;
        if (!double.TryParse(t[n].Text(src), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
        if (neg) value = -value;
        after = n + 1;
        return true;
    }

    /// <summary>One call argument starting at <paramref name="i"/> (up to the next top-level "," or ")"): its source text and end token.</summary>
    private static (string Text, int End) Argument(string src, List<LuaToken> t, int i)
    {
        int depth = 0, k = i;
        for (; k < t.Count; k++)
        {
            var s = t[k].Text(src);
            if (s is "(" or "{" or "[") depth++;
            else if (s is ")" or "}" or "]") { if (depth == 0) break; depth--; }
            else if (s is "," && depth == 0) break;
        }
        if (k == i) return ("", k);
        int from = t[i].Start, to = t[k - 1].Start + t[k - 1].Length;
        return (src[from..to].Trim(), k);
    }
}
