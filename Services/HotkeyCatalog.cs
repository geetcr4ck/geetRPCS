/**
 * geetRPCS - Keyboard shortcut catalog
 * The global shortcuts the app offers, their defaults, and a small gesture
 * model ("Ctrl+Alt+P") that is parsed, formatted and validated without any
 * UI or Win32 dependency, so the rules are unit-testable on any OS.
 *
 * Saved form (settings.json "hotkeys"): action id → gesture text. A missing
 * id means "use the default", an empty string means the user removed it.
 */
/*
 * Copyright (c) 2026 geetcr4ck
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 */

using System;
using System.Collections.Generic;
using System.Linq;

namespace geetRPCS.Services
{
    /// <summary>A key combination: modifiers + one Win32 virtual-key code.</summary>
    internal readonly struct HotkeyGesture : IEquatable<HotkeyGesture>
    {
        public const int ModAlt = 0x0001, ModControl = 0x0002, ModShift = 0x0004, ModWin = 0x0008;

        public HotkeyGesture(int modifiers, int virtualKey)
        {
            Modifiers = modifiers & (ModAlt | ModControl | ModShift | ModWin);
            VirtualKey = virtualKey;
        }

        /// <summary>RegisterHotKey fsModifiers flags (MOD_ALT/CONTROL/SHIFT/WIN).</summary>
        public int Modifiers { get; }
        public int VirtualKey { get; }

        public bool Ctrl => (Modifiers & ModControl) != 0;
        public bool Alt => (Modifiers & ModAlt) != 0;
        public bool Shift => (Modifiers & ModShift) != 0;
        public bool Win => (Modifiers & ModWin) != 0;

        /// <summary>Display/storage parts in a fixed order: Ctrl, Alt, Shift, Win, key.</summary>
        public IReadOnlyList<string> Parts
        {
            get
            {
                var parts = new List<string>(5);
                if (Ctrl) parts.Add("Ctrl");
                if (Alt) parts.Add("Alt");
                if (Shift) parts.Add("Shift");
                if (Win) parts.Add("Win");
                parts.Add(HotkeyCatalog.KeyName(VirtualKey) ?? $"0x{VirtualKey:X2}");
                return parts;
            }
        }

        public override string ToString() => string.Join("+", Parts);

        public bool Equals(HotkeyGesture other) => Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;
        public override bool Equals(object obj) => obj is HotkeyGesture g && Equals(g);
        public override int GetHashCode() => (Modifiers << 16) ^ VirtualKey;
    }

    internal sealed class HotkeyAction
    {
        public string Id { get; init; }
        /// <summary>English name, used when the language file has no entry.</summary>
        public string Name { get; init; }
        public string Description { get; init; }
        /// <summary>Default gesture text; null = no default (opt-in action).</summary>
        public string Default { get; init; }
    }

    internal enum HotkeyProblem
    {
        None,
        /// <summary>Only Shift (or nothing) held: would hijack normal typing.</summary>
        NeedsModifier,
        /// <summary>The key itself is a modifier or not supported.</summary>
        UnsupportedKey,
        /// <summary>Another geetRPCS action already uses it.</summary>
        Duplicate,
    }

    internal static class HotkeyCatalog
    {
        public const string Pause = "pause", Preview = "preview", Reload = "reload",
            Private = "private", Stats = "stats", ManageApps = "manage";

        public static readonly IReadOnlyList<HotkeyAction> Actions = new List<HotkeyAction>
        {
            new HotkeyAction { Id = Pause,   Name = "Pause / resume presence",  Description = "Stop or restart sharing your activity on Discord.", Default = "Ctrl+Alt+P" },
            new HotkeyAction { Id = Private, Name = "Private mode",             Description = "Hide what you're doing but keep a generic presence.", Default = "Ctrl+Alt+H" },
            new HotkeyAction { Id = Preview, Name = "Preview window",           Description = "Show or hide the live Discord preview.",              Default = "Ctrl+Alt+V" },
            new HotkeyAction { Id = Reload,  Name = "Reload everything",        Description = "Re-read config, apps and language files.",           Default = "Ctrl+Alt+R" },
            new HotkeyAction { Id = Stats,   Name = "Today's statistics",       Description = "Pop up how long you used each app today.",          Default = "Ctrl+Alt+S" },
            new HotkeyAction { Id = ManageApps, Name = "Open Manage Apps",       Description = "Jump straight to the app list.",                     Default = null },
        };

        public static HotkeyAction Find(string id)
            => Actions.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------------
        // Key names (Win32 virtual-key codes)
        // ------------------------------------------------------------------
        private static readonly Dictionary<int, string> _names = BuildNames();
        private static readonly Dictionary<string, int> _codes =
            _names.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);

        private static Dictionary<int, string> BuildNames()
        {
            var d = new Dictionary<int, string>();
            for (int c = 'A'; c <= 'Z'; c++) d[c] = ((char)c).ToString();
            for (int c = '0'; c <= '9'; c++) d[c] = ((char)c).ToString();
            for (int i = 1; i <= 24; i++) d[0x6F + i] = "F" + i;
            for (int i = 0; i <= 9; i++) d[0x60 + i] = "Num" + i;
            d[0x6A] = "Num*"; d[0x6B] = "Num+"; d[0x6D] = "Num-"; d[0x6E] = "Num."; d[0x6F] = "Num/";
            d[0x20] = "Space"; d[0x21] = "PageUp"; d[0x22] = "PageDown"; d[0x23] = "End"; d[0x24] = "Home";
            d[0x25] = "Left"; d[0x26] = "Up"; d[0x27] = "Right"; d[0x28] = "Down";
            d[0x2C] = "PrintScreen"; d[0x2D] = "Insert"; d[0x2E] = "Delete"; d[0x13] = "Pause";
            d[0x08] = "Backspace"; d[0x0D] = "Enter"; d[0x09] = "Tab"; d[0x1B] = "Esc";
            d[0xBA] = ";"; d[0xBB] = "="; d[0xBC] = ","; d[0xBD] = "-"; d[0xBE] = ".";
            d[0xBF] = "/"; d[0xC0] = "`"; d[0xDB] = "["; d[0xDC] = "\\"; d[0xDD] = "]"; d[0xDE] = "'";
            return d;
        }

        public static string KeyName(int vk) => _names.TryGetValue(vk, out var n) ? n : null;

        private static bool IsModifierKey(int vk)
            => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

        // ------------------------------------------------------------------
        // Parse / validate
        // ------------------------------------------------------------------
        /// <summary>Parses "Ctrl+Alt+P" (case-insensitive; "Control", "Win"/"Windows"
        /// accepted). Returns false for empty or malformed text.</summary>
        public static bool TryParse(string text, out HotkeyGesture gesture)
        {
            gesture = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var tokens = SplitTokens(text.Trim());
            if (tokens.Count == 0) return false;
            int mods = 0;
            for (int i = 0; i < tokens.Count - 1; i++)
            {
                switch (tokens[i].ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= HotkeyGesture.ModControl; break;
                    case "alt": mods |= HotkeyGesture.ModAlt; break;
                    case "shift": mods |= HotkeyGesture.ModShift; break;
                    case "win": case "windows": mods |= HotkeyGesture.ModWin; break;
                    default: return false;
                }
            }
            if (!_codes.TryGetValue(tokens[^1], out int vk)) return false;
            gesture = new HotkeyGesture(mods, vk);
            return true;
        }

        /// <summary>Splits on '+' but keeps a trailing "+" key name ("Ctrl+Num+").</summary>
        private static List<string> SplitTokens(string text)
        {
            var list = new List<string>();
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '+') continue;
                if (i == start) continue; // "+" as part of the next token, e.g. "Num+"
                list.Add(text.Substring(start, i - start).Trim());
                start = i + 1;
            }
            if (start < text.Length) list.Add(text.Substring(start).Trim());
            else if (text.EndsWith("+") && list.Count > 0)
                list[^1] += "+"; // "Ctrl+Num+" → [Ctrl, Num+]
            return list.Where(t => t.Length > 0).ToList();
        }

        /// <summary>Rules a gesture must pass before it is saved.</summary>
        public static HotkeyProblem Validate(HotkeyGesture g)
        {
            if (IsModifierKey(g.VirtualKey) || KeyName(g.VirtualKey) == null) return HotkeyProblem.UnsupportedKey;
            // Ctrl, Alt or Win is required: a bare key (or Shift+key) as a
            // global shortcut would swallow that key in every other program.
            if (!g.Ctrl && !g.Alt && !g.Win) return HotkeyProblem.NeedsModifier;
            return HotkeyProblem.None;
        }

        // ------------------------------------------------------------------
        // Saved map ↔ effective bindings
        // ------------------------------------------------------------------
        /// <summary>Effective binding per action: saved value, else the default;
        /// null when removed, unset or unparsable.</summary>
        public static Dictionary<string, HotkeyGesture?> Resolve(IReadOnlyDictionary<string, string> saved)
        {
            var result = new Dictionary<string, HotkeyGesture?>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in Actions)
            {
                string text = saved != null && saved.TryGetValue(a.Id, out var s) ? s : a.Default;
                result[a.Id] = TryParse(text, out var g) && Validate(g) == HotkeyProblem.None ? g : (HotkeyGesture?)null;
            }
            return result;
        }

        /// <summary>The other action already bound to this gesture, or null.</summary>
        public static string FindDuplicate(string actionId, HotkeyGesture g, IReadOnlyDictionary<string, string> saved)
        {
            foreach (var kv in Resolve(saved))
                if (!string.Equals(kv.Key, actionId, StringComparison.OrdinalIgnoreCase) && kv.Value.HasValue && kv.Value.Value.Equals(g))
                    return kv.Key;
            return null;
        }

        /// <summary>Stores a binding in the saved map: the default is stored as
        /// "no entry" (so future default changes apply), null/removed as "".</summary>
        public static void Set(Dictionary<string, string> saved, string actionId, HotkeyGesture? g)
        {
            var a = Find(actionId);
            if (a == null) return;
            if (g == null)
            {
                if (a.Default == null) saved.Remove(a.Id);
                else saved[a.Id] = "";
                return;
            }
            if (TryParse(a.Default, out var def) && def.Equals(g.Value)) saved.Remove(a.Id);
            else saved[a.Id] = g.Value.ToString();
        }

        /// <summary>True when the action is bound to something other than its default.</summary>
        public static bool IsCustomized(string actionId, IReadOnlyDictionary<string, string> saved)
            => saved != null && saved.ContainsKey(actionId);

        /// <summary>Display text for menus/guides, e.g. "Ctrl+Alt+P"; null when unbound.</summary>
        public static string Display(string actionId, IReadOnlyDictionary<string, string> saved)
            => Resolve(saved).TryGetValue(actionId, out var g) && g.HasValue ? g.Value.ToString() : null;
    }
}
