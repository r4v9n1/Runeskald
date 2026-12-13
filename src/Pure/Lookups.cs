using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>
    /// A name index over something expensive to list (all loaded prefabs or sprites). It is listed again only after
    /// <see cref="Invalidate"/> says new things may have loaded, never because a name was not found: asking for a missing
    /// name every frame then costs a dictionary lookup, not a full listing.
    /// </summary>
    public sealed class LookupIndex<T> where T : class
    {
        private readonly Func<IEnumerable<KeyValuePair<string, T>>> _list;
        private readonly Func<T, bool> _alive;
        private Dictionary<string, T> _index;
        private bool _fresh;

        /// <summary>How many times the expensive listing ran (for tests and diagnostics).</summary>
        public int Builds { get; private set; }

        public LookupIndex(Func<IEnumerable<KeyValuePair<string, T>>> list, Func<T, bool> alive = null)
        {
            if (list == null) throw new ArgumentNullException("list");
            _list = list;
            _alive = alive ?? (x => x != null);
        }

        /// <summary>The names of the last listing (none before the first).</summary>
        public IEnumerable<string> Names { get { return _index != null ? (IEnumerable<string>)_index.Keys : new string[0]; } }

        /// <summary>New things may exist now (a world table was built, assets were loaded): the next miss lists again.</summary>
        public void Invalidate() { _fresh = false; }

        public bool TryGet(string name, out T value)
        {
            value = null;
            if (string.IsNullOrEmpty(name)) return false;
            if (_index != null && _index.TryGetValue(name, out value) && _alive(value)) return true;
            if (_fresh) { value = null; return false; }
            Build();
            if (_index.TryGetValue(name, out value) && _alive(value)) return true;
            value = null;
            return false;
        }

        private void Build()
        {
            var index = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach (var kv in _list())
                if (kv.Key != null && kv.Value != null && !index.ContainsKey(kv.Key)) index[kv.Key] = kv.Value;
            _index = index;
            _fresh = true;
            Builds++;
        }
    }

    /// <summary>Names of embedded translation files.</summary>
    public static class TranslationNames
    {
        private const string Marker = ".Translations.";

        /// <summary>
        /// The language of an embedded resource named *.Translations.&lt;Language&gt;.json or .yaml (also with more parts after the
        /// language, as *.Translations.&lt;Language&gt;.words.json), or null when the name holds no language.
        /// </summary>
        public static string LanguageFromResource(string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName)) return null;
            var format = TranslationFormats.Of(resourceName);
            if (format != TranslationFormats.Format.Json && format != TranslationFormats.Format.Yaml) return null; // a sheet names its languages itself
            int at = resourceName.IndexOf(Marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            string rest = resourceName.Substring(at + Marker.Length);
            int dot = rest.IndexOf('.');
            if (dot <= 0) return null; // "X.Translations.json": no language part
            return rest.Substring(0, dot);
        }
    }
}
