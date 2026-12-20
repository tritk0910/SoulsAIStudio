#nullable enable
using System;
using System.Collections.Generic;
using SoulsAiStudio.Core.Combo;
using XColor = Microsoft.Xna.Framework.Color;
using XVector2 = Microsoft.Xna.Framework.Vector2;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// TAE graph look (Action Graph menu). Block Colors "By Event Kind": every block gets the color of its kind of event (SpEffect,
    /// attack, bullet, effect, sound, blend, flags...), the "End If AI ComboAttack Queued" window stands out in gold
    /// ("Default" keeps DSAS's blue). Clean Look: corners are rounded, the block text shows the event name bright with its values dimmer. A color the user set
    /// on an event (DSAS's custom color) still wins. The kind comes from the event's template name, so it works for any game.
    /// </summary>
    public static class GraphStyle
    {
        public enum Kind { Other, SpEffect, Attack, Bullet, Effect, Sound, Flag, Combo, Blend, Camera, Motion, Model, Invincible }

        private static readonly Dictionary<Kind, XColor> Colors = new()
        {
            [Kind.Other] = new XColor(125, 132, 148),
            [Kind.SpEffect] = new XColor(172, 104, 232),
            [Kind.Attack] = new XColor(236, 78, 78),
            [Kind.Bullet] = new XColor(242, 142, 52),
            [Kind.Effect] = new XColor(58, 188, 212),
            [Kind.Sound] = new XColor(88, 200, 112),
            [Kind.Flag] = new XColor(146, 132, 104),
            [Kind.Combo] = new XColor(255, 206, 40),
            [Kind.Blend] = new XColor(122, 142, 232),
            [Kind.Camera] = new XColor(232, 112, 172),
            [Kind.Motion] = new XColor(78, 142, 204),
            [Kind.Model] = new XColor(178, 142, 106),
            [Kind.Invincible] = new XColor(152, 184, 88),
        };

        // first match wins: effects before SpEffect ("SpawnFFX_BySpEffect1"), sounds before effects ("...CutsceneSE")
        private static readonly (string Part, Kind Kind)[] NameRules =
        {
            ("Sound", Kind.Sound), ("CutsceneSE", Kind.Sound),
            ("FFX", Kind.Effect), ("Sfx", Kind.Effect), ("Decal", Kind.Effect), ("WeaponTrail", Kind.Effect), ("Blur", Kind.Effect),
            ("SpEffect", Kind.SpEffect),
            ("Bullet", Kind.Bullet),
            ("AttackBehavior", Kind.Attack), ("CommonBehavior", Kind.Attack), ("PCBehavior", Kind.Attack), ("Throw", Kind.Attack),
            ("IFrames", Kind.Invincible),
            ("Blend", Kind.Blend),
            ("Camera", Kind.Camera), ("Rumble", Kind.Camera), ("Cam", Kind.Camera),
            ("ChrActionFlag", Kind.Flag), ("JumpTable", Kind.Flag), ("ActionRequest", Kind.Flag), ("EzState", Kind.Flag), ("Flag", Kind.Flag),
            ("Turn", Kind.Motion), ("RootMotion", Kind.Motion), ("Velosity", Kind.Motion), ("Velocity", Kind.Motion), ("Physics", Kind.Motion),
            ("Rotation", Kind.Motion), ("Facing", Kind.Motion), ("LookAt", Kind.Motion), ("Twist", Kind.Motion), ("Bone", Kind.Motion),
            ("Height", Kind.Motion), ("Aim", Kind.Motion), ("Wire", Kind.Motion),
            ("Model", Kind.Model), ("Weapon", Kind.Model), ("Mask", Kind.Model), ("Opacity", Kind.Model), ("Equip", Kind.Model),
            ("Bolt", Kind.Model), ("Fade", Kind.Model), ("Wet", Kind.Model),
        };

        private static readonly Dictionary<string, Kind> KindByName = new(StringComparer.Ordinal);

        public static bool On => SasHooks.App.Settings.GraphCleanLook;

        /// <summary>Corner rounding of the blocks (pixels), 0 when the look is off or the block is too narrow for it.</summary>
        public static float Rounding(float width) => On && width >= 8 ? 3f : 0f;

        public static Kind KindOf(DSAnimStudio.DSAProj.Action act)
        {
            string? name = act.Parameters?.Template?.Name;
            if (string.IsNullOrEmpty(name)) return Kind.Other;
            if (!KindByName.TryGetValue(name, out var kind))
            {
                kind = Kind.Other;
                foreach (var (part, k) in NameRules)
                    if (name.Contains(part, StringComparison.OrdinalIgnoreCase)) { kind = k; break; }
                KindByName[name] = kind;
            }
            if (kind == Kind.Flag && name.StartsWith("ChrActionFlag", StringComparison.Ordinal)
                && act.ParameterBytes is { Length: >= 4 } p && BitConverter.ToInt32(p, 0) == ComboScript.EnemyComboAtkFlag)
                return Kind.Combo;
            return kind;
        }

        /// <summary>
        /// DSAS block drawing, before its own custom color / simulation / selection tints: the kind's fill, and an outline
        /// a darker shade of it (DSAS: one blue for every block).
        /// </summary>
        public static void Tint(DSAnimStudio.DSAProj.Action act, ref XColor fill, ref XColor line)
        {
            if (!SasHooks.App.Settings.GraphBlockColorsByKind) return;
            var c = Colors[KindOf(act)];
            fill = c;
            line = new XColor((byte)(c.R * 0.35f), (byte)(c.G * 0.35f), (byte)(c.B * 0.35f), (byte)255);
        }

        /// <summary>
        /// The block text: the event name in <paramref name="color"/>, its values after it dimmer, a thin shadow. False when
        /// the look is off (DSAS draws its own). Same position and size as DSAS's text.
        /// </summary>
        public static bool DrawText(string text, XVector2 pos, XColor color, XColor shadow, float fontSize)
        {
            if (!On) return false;
            int split = text.IndexOfAny(new[] { '[', '(' });
            if (split <= 0)
            {
                DSAnimStudio.ImGuiDebugDrawer.DrawText(text, pos, color, shadow * 0.8f, fontSize: fontSize, shadowThickness: 1);
                return true;
            }
            string name = text[..split], rest = text[split..];
            DSAnimStudio.ImGuiDebugDrawer.DrawText(name, pos, color, shadow * 0.8f, fontSize: fontSize, shadowThickness: 1);
            // DrawText scales position and size by the DPI; the font measures in screen pixels
            float dpi = DSAnimStudio.Main.DPI;
            float width = ImGuiNET.ImGui.CalcTextSize(name).X * (fontSize * dpi / ImGuiNET.ImGui.GetFontSize()) / dpi; // ImGui.NET 1.87: no CalcTextSizeA
            var dim = XColor.Lerp(color, new XColor(150, 150, 150, (int)color.A), 0.3f) * 0.92f;
            DSAnimStudio.ImGuiDebugDrawer.DrawText(rest, pos + new XVector2(width + 2, 0), dim, shadow * 0.6f, fontSize: fontSize * 0.92f, shadowThickness: 1);
            return true;
        }

        public static void MenuItem()
        {
            var s = SasHooks.App.Settings;
            if (ImGuiNET.ImGui.MenuItem("Clean Look", "", s.GraphCleanLook)) { s.GraphCleanLook = !s.GraphCleanLook; s.Save(); }
            if (ImGuiNET.ImGui.IsItemHovered())
                ImGuiNET.ImGui.SetTooltip("Rounded corners, event names bright and values dimmer. Off: DSAS's square blocks and plain text.");
            if (ImGuiNET.ImGui.BeginMenu("Block Colors"))
            {
                if (ImGuiNET.ImGui.MenuItem("Default", "", !s.GraphBlockColorsByKind)) { s.GraphBlockColorsByKind = false; s.Save(); }
                if (ImGuiNET.ImGui.IsItemHovered())
                    ImGuiNET.ImGui.SetTooltip("DSAS's colors: the same blue for every block.");
                if (ImGuiNET.ImGui.MenuItem("By Event Kind", "", s.GraphBlockColorsByKind)) { s.GraphBlockColorsByKind = true; s.Save(); }
                if (ImGuiNET.ImGui.IsItemHovered())
                    ImGuiNET.ImGui.SetTooltip("Purple SpEffect · red attack/throw · orange bullet · cyan effect · green sound · blue-violet blend\n" +
                                              "gold ComboAttack Queued (JumpTable 23) · khaki other flags · pink camera · steel blue movement · brown model/weapon · olive i-frames.");
                ImGuiNET.ImGui.TextDisabled("A color set on an event (Edit → Set Custom Color) always wins.");
                ImGuiNET.ImGui.EndMenu();
            }
        }
    }
}
