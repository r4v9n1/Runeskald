using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>
    /// Every translated word with the mod that set it. The last mod to set a word wins, the players' own corrections win over
    /// every mod, and taking one mod out brings back the text that was there before it.
    /// </summary>
    internal sealed class TranslationTable
    {
        /// <summary>The owner name of the players' corrections.</summary>
        internal const string Players = "players";

        private sealed class Word { internal string Owner, Text; internal Word Under; }

        private readonly Dictionary<string, Dictionary<string, Word>> _languages = new Dictionary<string, Dictionary<string, Word>>(StringComparer.OrdinalIgnoreCase);

        internal ICollection<string> Languages { get { return _languages.Keys; } }

        /// <summary>Sets a word; returns the other mod whose different text it replaces, or null.</summary>
        internal string Set(string owner, string language, string key, string text)
        {
            Dictionary<string, Word> map;
            if (!_languages.TryGetValue(language, out map)) _languages[language] = map = new Dictionary<string, Word>(StringComparer.Ordinal);
            Word top;
            map.TryGetValue(key, out top);
            top = Without(top, owner);
            var word = new Word { Owner = owner, Text = text ?? "" };
            if (top != null && top.Owner == Players) // a correction stays on top
            {
                word.Under = top.Under;
                top.Under = word;
            }
            else
            {
                word.Under = top;
                top = word;
            }
            map[key] = top;
            var under = word.Under;
            return owner != Players && under != null && under.Text != word.Text ? under.Owner : null;
        }

        private static Word Without(Word top, string owner)
        {
            if (top == null) return null;
            if (top.Owner == owner) return top.Under; // an owner is in the pile once
            top.Under = Without(top.Under, owner);
            return top;
        }

        internal bool TryGet(string language, string key, out string text, out string owner)
        {
            Dictionary<string, Word> map;
            Word w;
            if (language != null && key != null && _languages.TryGetValue(language, out map) && map.TryGetValue(key, out w)) { text = w.Text; owner = w.Owner; return true; }
            text = owner = null;
            return false;
        }

        internal IEnumerable<KeyValuePair<string, string>> Words(string language)
        {
            Dictionary<string, Word> map;
            if (!_languages.TryGetValue(language, out map)) yield break;
            foreach (var kv in map) yield return new KeyValuePair<string, string>(kv.Key, kv.Value.Text);
        }

        /// <summary>Takes every word of an owner out; returns the keys it had, once per language.</summary>
        internal List<string> RemoveOwner(string owner)
        {
            var keys = new List<string>();
            foreach (var map in _languages.Values)
                foreach (var key in new List<string>(map.Keys))
                {
                    bool had = false;
                    for (var w = map[key]; w != null && !had; w = w.Under) had = w.Owner == owner;
                    if (!had) continue;
                    keys.Add(key);
                    var rest = Without(map[key], owner);
                    if (rest == null) map.Remove(key); else map[key] = rest;
                }
            foreach (var language in new List<string>(_languages.Keys)) if (_languages[language].Count == 0) _languages.Remove(language);
            return keys;
        }

        /// <summary>The words in force per owner, for the status command.</summary>
        internal SortedDictionary<string, int> CountByOwner()
        {
            var counts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var map in _languages.Values)
                foreach (var w in map.Values) { int n; counts.TryGetValue(w.Owner, out n); counts[w.Owner] = n + 1; }
            return counts;
        }
    }
}
