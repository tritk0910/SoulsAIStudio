using SoulsAiStudio.Core.Lua.Syntax;

namespace SoulsAiStudio.Core.Lua.Analysis;

/// <summary>Which weighted goal table of a battle script: the acts of <c>Goal.Activate</c> or the kengeki of <c>Goal.Kengeki_Activate</c>.</summary>
public enum GoalTableKind { Kengeki, Act }

/// <summary>
/// <c>Approach_Act_Flex(ai, goal, stopDist, canRunDist, forceRunMinDist, runProbability, guardProbability, walkLife, runLife)</c>
/// (aicommon) before the attack: walk / run to the target until <see cref="StopDist"/>. Distances are written as
/// <c>N - ai:GetMapHitRadius(TARGET_SELF)</c>, as the game's scripts do.
/// </summary>
public sealed record ApproachParams(float StopDist = 3, float CanRunDist = 3, float ForceRunMinDist = 3, int RunProbability = 100,
    int GuardProbability = 0, float WalkLife = 2.5f, float RunLife = 3);

/// <summary><c>F[slot] = REGIST_FUNC(ai, goal, self.Name)</c> in <c>Goal.Kengeki_Activate</c> (0-based line).</summary>
public sealed record KengekiRegistration(int Slot, string Function, int Line);

/// <summary>
/// An arm <c>if/elseif … then</c> of <c>Goal.Kengeki_Activate</c> whose condition compares the kengeki SpEffect
/// (<c>sp == 200200 or sp == 200205</c>, <c>sp == 200210 and dist &lt; 3</c>, …), possibly nested in another arm, and the
/// slots it weights. <see cref="Condition"/> is the condition as written.
/// </summary>
public sealed record KengekiBranch(IReadOnlyList<int> SpEffectIds, string Condition, int Line, IReadOnlyList<int> Slots)
{
    /// <summary>True for the plain form <c>sp == N</c> (one id, nothing else in the condition).</summary>
    public bool IsSimple { get; init; }
}

/// <summary>What <c>Goal.Kengeki_Activate</c> of a battle script does (see <see cref="KengekiWriter"/>).</summary>
public sealed record KengekiTable(
    string? Error,
    string? SpVar,
    string? WeightTable,
    string? FunctionTable,
    IReadOnlyList<KengekiRegistration> Registrations,
    IReadOnlyDictionary<int, KengekiRegistration> BySlot,
    IReadOnlyList<KengekiBranch> Branches,
    IReadOnlySet<int> UsedSlots,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Smallest slot 1..50 nothing uses (no registration, no weight, no <c>Goal.KengekiNN</c>), or -1.</summary>
    public int FirstFreeSlot { get; init; } = -1;
}

/// <summary>
/// Weight of the new kengeki in an arm: the arm starting on <paramref name="ArmLine"/> (0-based, from
/// <see cref="KengekiBranch.Line"/>), or else the first arm testing <paramref name="SpEffectId"/>, or else a new arm
/// <c>elseif sp == SpEffectId then</c>. SpEffectId 0 without an arm line = every kengeki SpEffect.
/// </summary>
public readonly record struct KengekiWeight(int SpEffectId, int Weight, int ArmLine = -1);

/// <summary>A new kengeki: slot (1..50), where it can be picked and with what weight, its animations.</summary>
/// <param name="GoalType">Null: <c>GOAL_COMMON_ComboRepeat</c> for each anim but the last, <c>GOAL_COMMON_ComboFinal</c> for the last.</param>
/// <param name="CooldownSeconds">0: no <c>SetCoolTime</c> line.</param>
public sealed record KengekiRequest(int Slot, IReadOnlyList<KengekiWeight> Weights, IReadOnlyList<int> Anims,
    string? GoalType = null, int CooldownSeconds = 0, ApproachParams? Approach = null);

/// <summary>Result of <see cref="KengekiWriter.Add"/>: the new text (unchanged on error) and the line of the new function.</summary>
public sealed record KengekiEdit(string Text, string FunctionName, int FunctionLine, string? Error = null);

/// <summary>
/// Adds a kengeki (deflect-clash reaction) to a Sekiro battle script, the way the game's scripts write them.
/// <c>Common_Kengeki_Activate(ai, goal, weights, functions, after, params)</c> (aicommon common_battle_func) picks a slot
/// 1..50 at random by weight and runs <c>functions[slot]</c>; a slot with a weight but no function runs aicommon's
/// <c>defActNN</c> instead. A new kengeki is therefore three edits, all in the script:
/// <list type="number">
/// <item><c>Goal.KengekiNN = function(ai, goal, _) … AddSubGoal … end</c> after the last <c>Goal.Kengeki*</c> function;</item>
/// <item><c>functions[NN] = REGIST_FUNC(ai, goal, self.KengekiNN)</c> after the last registration;</item>
/// <item><c>weights[NN] = w</c> at the top of the arm <c>if/elseif sp == SpEffect then</c> of each chosen kengeki SpEffect
/// (sp = <c>ReturnKengekiSpecialEffect(ai)</c>); a missing arm is added at the end of the chain. Optional
/// <c>weights[NN] = SetCoolTime(ai, goal, anim, s, weights[NN], 1)</c> after the other cooldowns.</item>
/// </list>
/// Names of the variables, indentation and line endings come from the script; nothing else is changed.
/// </summary>
public static class KengekiWriter
{
    public const int MaxSlot = 50; // common_battle_func: local f0_local0 = 50 (Common_Clear_Param / Common_Kengeki_Activate loop 1..50)
    public const string ActivateName = "Kengeki_Activate";

    /// <summary>What differs between the two tables: the activate function, the aicommon call ending it, the function names.</summary>
    private sealed record KindInfo(string Activate, string Call, string Prefix, GoalGroup Group, string What);

    private static KindInfo Info(GoalTableKind k) => k == GoalTableKind.Act
        ? new("Activate", "Common_Battle_Activate", "Act", GoalGroup.Act, "act")
        : new(ActivateName, "Common_Kengeki_Activate", "Kengeki", GoalGroup.Kengeki, "kengeki");

    private sealed record Insert(int BeforeLine, string[] Lines);

    /// <summary>if/elseif at <paramref name="KeyIdx"/>, its <c>then</c>, the token ending the arm; the SpEffects its condition tests.</summary>
    private sealed record Arm(List<int> Ids, string Condition, bool Simple, int KeyIdx, int ThenIdx, int EndIdx);

    private sealed class Parsed
    {
        public required string Src;
        public required List<LuaToken> T;
        public required List<string> Lines;
        public required string Nl;
        public required IReadOnlyList<GoalFunction> Outline;
        public required KindInfo Kind;
        public GoalFunction? Activate;
        public string Self = "self", Ai = "ai", Goal = "goal";
        public int From, To;
        public string? SpVar, W, F;
        public int CallLine = -1;
        public readonly List<KengekiRegistration> Regs = new();
        public readonly List<(int Slot, int Line, bool Cool, int Weight)> WeightLines = new();
        public readonly List<Arm> Arms = new();
        public int ChainStopIdx = -1;
    }

    public static KengekiTable Analyze(string src, GoalTableKind kind = GoalTableKind.Kengeki)
    {
        var p = Parse(src, kind);
        return Table(p);
    }

    public static KengekiEdit Add(string src, KengekiRequest req, GoalTableKind kind = GoalTableKind.Kengeki)
    {
        var p = Parse(src, kind);
        var table = Table(p);
        var K = p.Kind;
        string name = $"{K.Prefix}{req.Slot:00}";
        KengekiEdit Fail(string why) => new(src, name, -1, why);
        if (table.Error != null) return Fail(table.Error);
        if (req.Slot is < 1 or > MaxSlot) return Fail($"The slot must be 1–{MaxSlot}: {K.Call} only reads slots 1–{MaxSlot}.");
        if (table.BySlot.TryGetValue(req.Slot, out var taken))
            return Fail($"Slot {req.Slot} already runs Goal.{taken.Function} (line {taken.Line + 1}).");
        if (p.Outline.Any(g => g.Name == name)) return Fail($"Goal.{name} already exists in this script.");
        if (req.Anims.Count == 0) return Fail("Add at least one animation.");
        if (req.Weights.Count == 0) return Fail(kind == GoalTableKind.Act ? "Pick at least one branch (or Always)." : "Pick at least one kengeki SpEffect.");
        if (req.Weights.Any(w => w.Weight <= 0)) return Fail("Weights must be above 0.");
        // Resolve every weight to its arm (null = a new arm) before writing anything.
        var placed = new List<(KengekiWeight W, Arm? Arm)>();
        foreach (var w in req.Weights.Where(w => w.SpEffectId != 0 || w.ArmLine >= 0))
        {
            Arm? arm = w.ArmLine >= 0
                ? p.Arms.FirstOrDefault(a => p.T[a.KeyIdx].Line == w.ArmLine)
                : p.Arms.FirstOrDefault(a => a.Ids.Contains(w.SpEffectId));
            if (w.ArmLine >= 0 && arm == null) return Fail($"Line {w.ArmLine + 1} is not a {K.What} branch (the script changed?).");
            placed.Add((w, arm));
        }
        if (placed.Where(x => x.Arm != null).GroupBy(x => x.Arm).Any(g => g.Count() > 1)
            || placed.Where(x => x.Arm == null).GroupBy(x => x.W.SpEffectId).Any(g => g.Count() > 1)
            || req.Weights.Count(w => w.SpEffectId == 0 && w.ArmLine < 0) > 1)
            return Fail("The same branch is listed twice.");

        var lines = p.Lines;
        string unit = IndentUnit(lines);
        var inserts = new List<Insert>();
        string W = p.W!, F = p.F!;

        // ---- 1. Goal.KengekiNN / Goal.ActNN after the last function of its kind ----
        bool act = kind == GoalTableKind.Act;
        var lastFn = p.Outline.Where(g => g.Group == K.Group && g.Name != K.Activate
                                          && (!act || g.Name.Length > 3 && char.IsDigit(g.Name[3]))).MaxBy(g => g.EndLine) ?? p.Activate!;
        string fIndent = Indent(lines, lastFn.Line);
        var fn = new List<string> { "" };
        string ai = "ai", goal = "goal";
        if (act)
        {
            // Acts: same parameter names and "function (" spacing as the acts already there (Goal.Act01 = function (ai, goal, paramTbl)).
            var prm = lastFn != p.Activate ? lastFn.Parameters.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
            if (prm.Length < 2) prm = new[] { "ai", "goal", "paramTbl" };
            (ai, goal) = (prm[0], prm[1]);
            string sp = lastFn != p.Activate && lines[lastFn.Line].Contains("function (", StringComparison.Ordinal) ? " " : "";
            fn.Add($"{fIndent}Goal.{name} = function{sp}({string.Join(", ", prm)})");
        }
        else fn.AddRange(new[] { $"{fIndent}Goal.{name} = function(ai, goal, _)", $"{fIndent}{unit}goal:ClearSubGoal()" });
        if (req.Approach is { } a)
        {
            string In(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            string body = fIndent + unit;
            fn.Add($"{body}local stopDist = {In(a.StopDist)} - {ai}:GetMapHitRadius(TARGET_SELF)");
            fn.Add($"{body}local canRunDist = {In(a.CanRunDist)} - {ai}:GetMapHitRadius(TARGET_SELF)");
            fn.Add($"{body}local forceRunMinDist = {In(a.ForceRunMinDist)} - {ai}:GetMapHitRadius(TARGET_SELF)");
            fn.Add($"{body}local runProbability = {a.RunProbability}");
            fn.Add($"{body}local guardProbability = {a.GuardProbability}");
            fn.Add($"{body}local walkLife = {In(a.WalkLife)}");
            fn.Add($"{body}local runLife = {In(a.RunLife)}");
            fn.Add($"{body}Approach_Act_Flex({ai}, {goal}, stopDist, canRunDist, forceRunMinDist, runProbability, guardProbability, walkLife, runLife)");
        }
        for (int i = 0; i < req.Anims.Count; i++)
        {
            bool lastAnim = i == req.Anims.Count - 1;
            string type = req.GoalType ?? (!act ? (lastAnim ? "GOAL_COMMON_ComboFinal" : "GOAL_COMMON_ComboRepeat")
                : req.Anims.Count == 1 ? "GOAL_COMMON_AttackTunableSpin"
                : i == 0 ? "GOAL_COMMON_ComboAttackTunableSpin" : lastAnim ? "GOAL_COMMON_ComboFinal" : "GOAL_COMMON_ComboRepeat");
            // TunableSpin goals take turnTime, turnFaceAngle after the success distance (as Goal.Act02 writes them).
            string args = act && type.EndsWith("TunableSpin", StringComparison.Ordinal) ? "9999, 0, 0, 0, 0" : "9999, 0, 0";
            fn.Add($"{fIndent}{unit}{goal}:AddSubGoal({type}, 10, {req.Anims[i]}, TARGET_ENE_0, {args})");
        }
        if (act)
        {
            // what the act hands to ActAfter_AdjustSpace (Common_Battle_Activate): the odds of spacing out afterwards
            fn.Add($"{fIndent}{unit}GetWellSpace_Odds = 100");
            fn.Add($"{fIndent}{unit}return GetWellSpace_Odds");
        }
        fn.Add($"{fIndent}end");
        inserts.Add(new Insert(lastFn.EndLine + 1, fn.ToArray()));

        // ---- 2. weights in the SpEffect arms (before any cooldown line: SetCoolTime reads the weight) ----
        var newArms = new List<KengekiWeight>();
        foreach (var (w, arm) in placed)
        {
            if (arm == null) { newArms.Add(w); continue; } // no arm for this SpEffect yet
            var then = p.T[arm.ThenIdx];
            if (p.T[arm.ThenIdx + 1].Line == then.Line)
                return Fail($"The branch `{arm.Condition}` (line {then.Line + 1}) is on one line; put its body on its own lines first.");
            string armIndent = Indent(lines, p.T[arm.KeyIdx].Line);
            string next = Indent(lines, p.T[arm.ThenIdx + 1].Line);
            string ind = next.Length > armIndent.Length ? next : armIndent + unit;
            inserts.Add(new Insert(then.Line + 1, new[] { $"{ind}{W}[{req.Slot}] = {w.Weight}" }));
        }
        if (newArms.Count > 0)
        {
            if (p.SpVar == null)
                return Fail(act ? "Acts are only added to the branches already there (or Always)." : "Goal.Kengeki_Activate has no `local x = ReturnKengekiSpecialEffect(...)` to branch on.");
            if (p.Arms.Count > 0)
            {
                var stop = p.T[p.ChainStopIdx];
                if (Indent(lines, stop.Line).Length != stop.Column)
                    return Fail($"The SpEffect branches end mid-line (line {stop.Line + 1}); can't add a branch there.");
                string chainIndent = Indent(lines, p.T[p.Arms[0].KeyIdx].Line);
                var block = new List<string>();
                foreach (var w in newArms)
                {
                    block.Add($"{chainIndent}elseif {p.SpVar} == {w.SpEffectId} then");
                    block.Add($"{chainIndent}{unit}{W}[{req.Slot}] = {w.Weight}");
                }
                inserts.Add(new Insert(stop.Line, block.ToArray()));
            }
            else
            {
                int at = FirstSectionLine(p);
                string ind = Indent(lines, at);
                var block = new List<string>();
                for (int i = 0; i < newArms.Count; i++)
                {
                    block.Add($"{ind}{(i == 0 ? "if" : "elseif")} {p.SpVar} == {newArms[i].SpEffectId} then");
                    block.Add($"{ind}{unit}{W}[{req.Slot}] = {newArms[i].Weight}");
                }
                block.Add($"{ind}end");
                inserts.Add(new Insert(at, block.ToArray()));
            }
        }

        // ---- 3. "every kengeki" weight and the cooldown: after the branches and the other cooldowns ----
        int chainEnd = p.Arms.Count > 0 ? StatementEndLine(p, p.Arms[0].KeyIdx) + 1 : 0;
        var cools = p.WeightLines.Where(x => x.Cool).ToList();
        int regAnchor = p.Regs.Count > 0 ? p.Regs.Max(r => r.Line) + 1 : p.CallLine;
        int coolAnchor = cools.Count > 0 ? Math.Max(cools.Max(c => c.Line) + 1, chainEnd) : Math.Max(FirstSectionLine(p), chainEnd);
        string coolIndent = Indent(lines, cools.Count > 0 ? cools[^1].Line : coolAnchor);
        if (req.Weights.FirstOrDefault(w => w.SpEffectId == 0 && w.ArmLine < 0) is { Weight: > 0 } any)
            inserts.Add(new Insert(coolAnchor, new[] { $"{coolIndent}{W}[{req.Slot}] = {any.Weight}" }));
        if (req.CooldownSeconds > 0)
            inserts.Add(new Insert(coolAnchor, new[]
                { $"{coolIndent}{W}[{req.Slot}] = SetCoolTime({p.Ai}, {p.Goal}, {req.Anims[0]}, {req.CooldownSeconds}, {W}[{req.Slot}], 1)" }));

        // ---- 4. registration ----
        string regIndent = Indent(lines, p.Regs.Count > 0 ? p.Regs.MaxBy(r => r.Line)!.Line : p.CallLine);
        inserts.Add(new Insert(regAnchor, new[] { $"{regIndent}{F}[{req.Slot}] = REGIST_FUNC({p.Ai}, {p.Goal}, {p.Self}.{name})" }));

        // Bottom-up so line numbers stay valid; inserts at the same line keep the order they were made in.
        foreach (var (ins, _) in inserts.Select((x, i) => (x, i)).OrderByDescending(x => x.x.BeforeLine).ThenByDescending(x => x.i))
            lines.InsertRange(Math.Min(ins.BeforeLine, lines.Count), ins.Lines);
        int fnLine = lines.FindIndex(l => l.TrimStart().StartsWith($"Goal.{name} = function", StringComparison.Ordinal));
        return new KengekiEdit(string.Join(p.Nl, lines), name, fnLine);
    }

    // ---------------------------------------------------------------- parsing

    private static Parsed Parse(string src, GoalTableKind kind)
    {
        var all = LuaLexer.Tokenize(src);
        string nl = src.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var p = new Parsed
        {
            Src = src, T = all.Where(x => x.Kind != LuaTokenKind.Comment).ToList(), Lines = src.Split(nl).ToList(), Nl = nl,
            Outline = GoalOutline.Build(src, all), Kind = Info(kind),
        };
        p.Activate = p.Outline.FirstOrDefault(g => g.Name == p.Kind.Activate);
        if (p.Activate == null) return p;
        var prm = p.Activate.Parameters.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (prm.Length >= 3) { p.Self = prm[0]; p.Ai = prm[1]; p.Goal = prm[2]; }
        var t = p.T;
        p.From = t.FindIndex(x => x.Line > p.Activate.Line);
        p.To = t.FindLastIndex(x => x.Line <= p.Activate.EndLine);
        if (p.From < 0 || p.To < p.From) return p;

        for (int j = p.From; j <= p.To; j++)
        {
            // sp = ReturnKengekiSpecialEffect(
            if (p.Kind.Group == GoalGroup.Kengeki && p.SpVar == null && t[j].Kind == LuaTokenKind.Identifier && j + 2 <= p.To && t[j + 1].Is(src, "=")
                && t[j + 2].Is(src, "ReturnKengekiSpecialEffect"))
                p.SpVar = t[j].Text(src).ToString();
            // Common_Kengeki_Activate ( a , b , W , F
            if (t[j].Is(src, p.Kind.Call) && j + 8 <= p.To && t[j + 1].Is(src, "("))
            {
                int k = j + 2, commas = 0, depth = 0;
                for (; k <= p.To && commas < 2; k++)
                {
                    var s = t[k].Text(src);
                    if (s is "(" or "{" or "[") depth++;
                    else if (s is ")" or "}" or "]") depth--;
                    else if (s is "," && depth == 0) commas++;
                }
                if (k + 2 <= p.To && t[k].Kind == LuaTokenKind.Identifier && t[k + 1].Is(src, ",") && t[k + 2].Kind == LuaTokenKind.Identifier)
                {
                    p.W = t[k].Text(src).ToString();
                    p.F = t[k + 2].Text(src).ToString();
                    p.CallLine = t[j].Line;
                }
            }
        }
        if (p.W == null || p.F == null) return p;

        for (int j = p.From; j + 5 <= p.To; j++)
        {
            // X [ N ] = ...
            if (t[j].Kind != LuaTokenKind.Identifier || !t[j + 1].Is(src, "[") || t[j + 2].Kind != LuaTokenKind.Number
                || !t[j + 3].Is(src, "]") || !t[j + 4].Is(src, "=") || !int.TryParse(t[j + 2].Text(src), out int slot)) continue;
            if (j > 0 && (t[j - 1].Is(src, ".") || t[j - 1].Is(src, ":"))) continue;
            string x = t[j].Text(src).ToString();
            if (x == p.F && t[j + 5].Is(src, "REGIST_FUNC"))
            {
                // REGIST_FUNC ( a , b , self . Name
                int k = j + 6, commas = 0;
                for (; k <= p.To && commas < 2 && !t[k].Is(src, ")"); k++) if (t[k].Is(src, ",")) commas++;
                string fnName = k + 2 <= p.To && t[k + 1].Is(src, ".") ? t[k + 2].Text(src).ToString()
                    : k <= p.To ? t[k].Text(src).ToString() : "?";
                p.Regs.Add(new KengekiRegistration(slot, fnName, t[j].Line));
            }
            else if (x == p.W)
            {
                bool cool = t[j + 5].Is(src, "SetCoolTime");
                int weight = t[j + 5].Kind == LuaTokenKind.Number && int.TryParse(t[j + 5].Text(src), out int wv) ? wv : cool ? 0 : -1;
                p.WeightLines.Add((slot, t[j].Line, cool, weight));
            }
        }

        // if/elseif <condition with sp == N> then: "sp == 200210", "sp == 200200 or sp == 200205", "sp == 200201 and dist < 3", …
        if (p.SpVar != null)
            for (int j = p.From; j < p.To; j++)
            {
                if (!(t[j].Is(src, "if") || t[j].Is(src, "elseif"))) continue;
                int then = -1, parens = 0;
                for (int k = j + 1; k <= p.To; k++)
                {
                    var s = t[k].Text(src);
                    if (s is "(" or "[" or "{") parens++;
                    else if (s is ")" or "]" or "}") parens--;
                    else if (parens == 0 && t[k].Kind == LuaTokenKind.Keyword && s is not ("and" or "or" or "not" or "nil" or "true" or "false"))
                    { if (s is "then") then = k; break; }
                }
                if (then < 0) continue;
                var ids = new List<int>();
                for (int k = j + 1; k + 2 < then; k++)
                    if (t[k].Is(src, p.SpVar) && t[k + 1].Is(src, "==") && t[k + 2].Kind == LuaTokenKind.Number
                        && int.TryParse(t[k + 2].Text(src), out int id) && id != 0 && !ids.Contains(id)) // "if sp == 0 then return false end"
                        ids.Add(id);
                if (ids.Count == 0) continue;
                string cond = string.Join(' ', src[t[j + 1].Start..(t[then - 1].Start + t[then - 1].Length)].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                bool simple = then == j + 4;
                p.Arms.Add(new Arm(ids, cond, simple, j, then, Scan(src, t, then + 1, p.To, stopAtElseif: true)));
                if (p.ChainStopIdx < 0) p.ChainStopIdx = Scan(src, t, then + 1, p.To, stopAtElseif: false);
            }

        // Acts: every if / elseif / else arm of Goal.Activate that sets act weights (distance bands, SpEffect checks, …).
        if (p.Kind.Group == GoalGroup.Act)
        {
            var condByEnd = new Dictionary<int, string>(); // token ending an arm → its condition, to name the else after it
            for (int j = p.From; j < p.To; j++)
            {
                bool isElse = t[j].Is(src, "else");
                if (!(isElse || t[j].Is(src, "if") || t[j].Is(src, "elseif"))) continue;
                int then = isElse ? j : -1;
                if (!isElse)
                {
                    int parens = 0;
                    for (int k = j + 1; k <= p.To; k++)
                    {
                        var s = t[k].Text(src);
                        if (s is "(" or "[" or "{") parens++;
                        else if (s is ")" or "]" or "}") parens--;
                        else if (parens == 0 && t[k].Kind == LuaTokenKind.Keyword && s is not ("and" or "or" or "not" or "nil" or "true" or "false"))
                        { if (s is "then") then = k; break; }
                    }
                    if (then < 0) continue;
                }
                int end = Scan(src, t, then + 1, p.To, stopAtElseif: true);
                string cond = isElse
                    ? "else" + (condByEnd.TryGetValue(j, out var before) ? $" (not: {before})" : "")
                    : string.Join(' ', src[t[j + 1].Start..(t[then - 1].Start + t[then - 1].Length)].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (!isElse) condByEnd[end] = cond;
                int fromLine = t[then].Line, toLine = t[end].Line;
                if (!p.WeightLines.Any(w => !w.Cool && w.Line >= fromLine && w.Line < toLine)) continue;
                p.Arms.Add(new Arm(new List<int>(), cond, false, j, then, end));
            }
        }
        return p;
    }

    private static KengekiTable Table(Parsed p)
    {
        var warnings = new List<string>();
        KengekiTable Err(string e) => new(e, p.SpVar, p.W, p.F, p.Regs, new Dictionary<int, KengekiRegistration>(),
            Array.Empty<KengekiBranch>(), new HashSet<int>(), warnings);
        if (p.Activate == null) return Err($"This script has no Goal.{p.Kind.Activate}.");
        if (p.W == null || p.F == null)
            return Err($"Goal.{p.Kind.Activate} doesn't end with {p.Kind.Call}(ai, goal, weights, functions, …).");

        var bySlot = new Dictionary<int, KengekiRegistration>();
        foreach (var r in p.Regs)
        {
            if (bySlot.TryGetValue(r.Slot, out var old) && old.Function != r.Function)
                warnings.Add($"Slot {r.Slot}: Goal.{old.Function} (line {old.Line + 1}) is replaced by {r.Function} (line {r.Line + 1}), so it never runs.");
            bySlot[r.Slot] = r;
        }
        var defined = p.Outline.Select(g => g.Name).ToHashSet();
        foreach (var r in bySlot.Values.OrderBy(r => r.Slot))
        {
            if (r.Slot is < 1 or > MaxSlot) warnings.Add($"Slot {r.Slot} (line {r.Line + 1}) is outside 1–{MaxSlot}: {p.Kind.Call} never picks it.");
            if (!defined.Contains(r.Function)) warnings.Add($"Slot {r.Slot}: Goal.{r.Function} is not defined in this script (line {r.Line + 1}).");
        }
        foreach (var w in p.WeightLines.Where(w => w.Weight > 0 && !bySlot.ContainsKey(w.Slot)).GroupBy(w => w.Slot).OrderBy(g => g.Key))
            warnings.Add($"Slot {w.Key} has a weight (line {w.First().Line + 1}) but no REGIST_FUNC: the game runs aicommon's defAct{w.Key:00} for it.");

        var branches = p.Arms.Select(a => new KengekiBranch(a.Ids, a.Condition, p.T[a.KeyIdx].Line,
            p.WeightLines.Where(w => !w.Cool && w.Line >= p.T[a.ThenIdx].Line && w.Line < p.T[a.EndIdx].Line)
                .Select(w => w.Slot).Distinct().ToList()) { IsSimple = a.Simple }).ToList();

        var used = new HashSet<int>(p.Regs.Select(r => r.Slot).Concat(p.WeightLines.Select(w => w.Slot)));
        foreach (var g in p.Outline)
            if (g.Name.StartsWith(p.Kind.Prefix, StringComparison.Ordinal) && int.TryParse(g.Name.AsSpan(p.Kind.Prefix.Length), out int n)) used.Add(n);
        int free = Enumerable.Range(1, MaxSlot).FirstOrDefault(s => !used.Contains(s), -1);
        return new KengekiTable(null, p.SpVar, p.W, p.F, p.Regs, bySlot, branches, used, warnings) { FirstFreeSlot = free };
    }

    /// <summary>
    /// From just after a <c>then</c>: index of the token ending this arm (<c>elseif</c> / <c>else</c> at this level when
    /// <paramref name="stopAtElseif"/>, else only <c>else</c>) or the <c>end</c> of the if statement.
    /// </summary>
    private static int Scan(string src, List<LuaToken> t, int from, int to, bool stopAtElseif)
    {
        int depth = 1;
        for (int j = from; j <= to; j++)
        {
            if (t[j].Kind != LuaTokenKind.Keyword) continue;
            var s = t[j].Text(src);
            if (s is "function" or "if" or "while" or "for" or "repeat") depth++;
            else if (s is "do" && !GoalOutline.IsLoopDo(src, t, j)) depth++;
            else if (depth == 1 && (s is "else" || stopAtElseif && s is "elseif")) return j;
            else if (s is "end" or "until" && --depth == 0) return j;
        }
        return to;
    }

    /// <summary>Line of the <c>end</c> closing the if statement an arm keyword belongs to.</summary>
    private static int StatementEndLine(Parsed p, int armKeyIdx)
    {
        int depth = 1;
        for (int j = armKeyIdx + 1; j <= p.To; j++)
        {
            if (p.T[j].Kind != LuaTokenKind.Keyword) continue;
            var s = p.T[j].Text(p.Src);
            if (s is "function" or "if" or "while" or "for" or "repeat") depth++;
            else if (s is "do" && !GoalOutline.IsLoopDo(p.Src, p.T, j)) depth++;
            else if (s is "end" or "until" && --depth == 0) return p.T[j].Line;
        }
        return p.T[p.To].Line;
    }

    /// <summary>First line of the cooldown / registration section (where weights must already be set).</summary>
    private static int FirstSectionLine(Parsed p)
    {
        var c = new List<int> { p.CallLine };
        c.AddRange(p.WeightLines.Where(w => w.Cool).Select(w => w.Line));
        c.AddRange(p.Regs.Select(r => r.Line));
        // REGIST_FUNC lines that aren't kengeki slots (local after = REGIST_FUNC(... ActAfter_AdjustSpace)) belong to the section too.
        for (int j = p.From; j <= p.To; j++)
            if (p.T[j].Is(p.Src, "REGIST_FUNC")) { c.Add(p.T[j].Line); break; }
        return c.Where(l => l >= 0).Min();
    }

    private static string Indent(List<string> lines, int line) =>
        line >= 0 && line < lines.Count ? new string(lines[line].TakeWhile(c => c is ' ' or '\t').ToArray()) : "";

    private static string IndentUnit(List<string> lines)
    {
        if (lines.Any(l => l.StartsWith('\t'))) return "\t";
        int best = int.MaxValue;
        for (int i = 1; i < lines.Count; i++)
        {
            int a = Indent(lines, i - 1).Length, b = Indent(lines, i).Length;
            if (b > a && lines[i].Trim().Length > 0) best = Math.Min(best, b - a);
        }
        return new string(' ', best is > 0 and <= 8 ? best : 4);
    }
}
