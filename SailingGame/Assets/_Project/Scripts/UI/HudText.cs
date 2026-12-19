using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The HUD's texts kept ready (#250, MECHANICS.md M15.9). GUI.Label with a string makes garbage every frame even for a
    /// text that never changes (Unity joins a copy of it inside GUIContent), and a number in it makes the string anew too.
    /// Here each text is made the first time it is shown and the same GUIContent is handed out after that.
    /// </summary>
    public static class HudText
    {
        readonly struct Key : IEquatable<Key>
        {
            readonly string before, after;
            readonly int n;
            public Key(string before, int n, string after) { this.before = before; this.n = n; this.after = after; }
            public bool Equals(Key k) => n == k.n && before == k.before && after == k.after;
            public override bool Equals(object o) => o is Key k && Equals(k);
            public override int GetHashCode() => (before.GetHashCode() * 397 ^ n) * 397 ^ after.GetHashCode();
        }

        /// <summary>Texts kept at most, of each sort; past it they are dropped and made again as they are shown.</summary>
        const int Most = 2000;
        static readonly Dictionary<string, GUIContent> texts = new Dictionary<string, GUIContent>();
        static readonly Dictionary<Key, GUIContent> numbers = new Dictionary<Key, GUIContent>();

        /// <summary>A text as it is.</summary>
        public static GUIContent Of(string text)
        {
            text ??= "";
            if (texts.TryGetValue(text, out var c)) return c;
            if (texts.Count >= Most) texts.Clear();
            return texts[text] = new GUIContent(text);
        }

        /// <summary>A whole number with what stands before and after it.</summary>
        public static GUIContent Num(string before, int n, string after = "")
        {
            var key = new Key(before, n, after);
            if (numbers.TryGetValue(key, out var c)) return c;
            if (numbers.Count >= Most) numbers.Clear();
            return numbers[key] = new GUIContent(before + n + after);
        }

        /// <summary>The same for a float, rounded as ":F0" does.</summary>
        public static GUIContent Num(string before, float v, string after = "") =>
            Num(before, (int)Math.Round(v, MidpointRounding.AwayFromZero), after);
    }
}
