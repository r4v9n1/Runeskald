using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Runeskald.Core;
using Runeskald.Pure;

namespace Runeskald.Localization
{
    /// <summary>
    /// Translations for mods. Keys are written without the leading "$" ("item_mymead"); use "$item_mymead" in prefabs and UI.
    /// English is the fallback for every language. Words added after the language was set are applied at once.
    /// </summary>
    public static class Translations
    {
        public const string Fallback = "English";
        private static readonly Dictionary<string, Dictionary<string, string>> Words = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private static FieldInfo _instanceField, _translationsField, _cacheField;
        private static MethodInfo _evictAll;

        /// <summary>Fired after Runeskald words were put into the game's current language.</summary>
        public static event Action LanguageApplied;

        internal static void Init()
        {
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Field(typeof(global::Localization), "m_instance", out _instanceField),
                MemberInfoCheck.Field(typeof(global::Localization), "m_translations", out _translationsField),
            };
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(global::Localization), "SetupLanguage", new[] { typeof(string) }, PatchKind.Postfix, typeof(Translations), nameof(SetupLanguagePostfix)),
            };
            if (!Patches.Apply("Localization", specs, members)) return;
            _cacheField = typeof(global::Localization).GetField("m_cache", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_cacheField != null) _evictAll = _cacheField.FieldType.GetMethod("EvictAll", Type.EmptyTypes);
            ApplyNow(); // the game may have set its language before Runeskald loaded
        }

        /// <summary>Adds or replaces one word for a language ("English", "German", "Swedish", ... as the game names them).</summary>
        public static void Add(string language, string key, string text)
        {
            key = AddInternal(language, key, text);
            ApplyOne(language, key, text ?? "");
        }

        /// <summary>Adds many words for a language.</summary>
        public static void Add(string language, IDictionary<string, string> words)
        {
            if (words == null) throw new ArgumentNullException("words");
            foreach (var kv in words) AddInternal(language, kv.Key, kv.Value);
            ApplyNow();
        }

        /// <summary>
        /// Loads the calling mod's translation files: JSON objects of "key": "text", in a "Translations" folder next to the DLL
        /// as Translations/&lt;Language&gt;.json or Translations/&lt;Language&gt;/*.json, and embedded resources named
        /// *.Translations.&lt;Language&gt;.json. Returns the number of words loaded.
        /// </summary>
        public static int LoadModFiles(Assembly mod = null)
        {
            mod = mod ?? Assembly.GetCallingAssembly();
            int count = 0;
            string root = Path.Combine(Path.GetDirectoryName(mod.Location), "Translations");
            // Each file on its own: one unreadable file is logged and the others still load.
            if (Directory.Exists(root))
            {
                foreach (var file in Directory.GetFiles(root, "*.json"))
                    count += LoadFile(Path.GetFileNameWithoutExtension(file), file);
                foreach (var dir in Directory.GetDirectories(root))
                    foreach (var file in Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories))
                        count += LoadFile(Path.GetFileName(dir), file);
            }
            foreach (var res in mod.GetManifestResourceNames())
            {
                if (res.IndexOf(".Translations.", StringComparison.OrdinalIgnoreCase) < 0 || !res.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                string language = TranslationNames.LanguageFromResource(res);
                if (language == null)
                {
                    Log.Warn("Translation resource '" + res + "' has no language in its name (expected *.Translations.<Language>.json); skipped.");
                    continue;
                }
                try
                {
                    using (var s = mod.GetManifestResourceStream(res))
                    using (var r = new StreamReader(s))
                        count += LoadJson(language, r.ReadToEnd(), res);
                }
                catch (Exception e) { Log.Error("Translation resource '" + res + "' could not be read: " + e.Message); }
            }
            ApplyNow();
            return count;
        }

        private static int LoadFile(string language, string path)
        {
            try { return LoadJson(language, File.ReadAllText(path), path); }
            catch (Exception e) { Log.Error("Translation file '" + path + "' could not be read: " + e.Message); return 0; }
        }

        private static int LoadJson(string language, string json, string source)
        {
            Dictionary<string, string> words;
            try { words = JsonConvert.DeserializeObject<Dictionary<string, string>>(json); }
            catch (Exception e) { Log.Error("Translation file '" + source + "' is not a JSON object of strings: " + e.Message); return 0; }
            if (words == null) return 0;
            foreach (var kv in words) AddInternal(language, kv.Key, kv.Value);
            return words.Count;
        }

        private static string AddInternal(string language, string key, string text)
        {
            if (string.IsNullOrEmpty(language) || string.IsNullOrEmpty(key)) throw new ArgumentException("language and key are required");
            if (key[0] == '$') key = key.Substring(1);
            Dictionary<string, string> map;
            if (!Words.TryGetValue(language, out map)) Words[language] = map = new Dictionary<string, string>(StringComparer.Ordinal);
            map[key] = text ?? "";
            return key;
        }

        /// <summary>Translates a "$key" text with the game's current language (shortcut for Localization.instance.Localize).</summary>
        public static string Localize(string text)
        {
            return global::Localization.instance != null ? global::Localization.instance.Localize(text) : text;
        }

        private static void SetupLanguagePostfix(global::Localization __instance, string language)
        {
            Inject(__instance, language);
        }

        private static void ApplyNow()
        {
            if (!Patches.IsActive("Localization") || _instanceField == null) return;
            var loc = _instanceField.GetValue(null) as global::Localization; // never create it early
            if (loc != null) Inject(loc, loc.GetSelectedLanguage());
        }

        /// <summary>Writes one word into the live table by the same rule as <see cref="Inject"/>, instead of all words again.</summary>
        private static void ApplyOne(string language, string key, string text)
        {
            if (!Patches.IsActive("Localization") || _instanceField == null) return;
            var loc = _instanceField.GetValue(null) as global::Localization; // never create it early
            if (loc == null) return;
            try
            {
                var table = _translationsField.GetValue(loc) as Dictionary<string, string>;
                if (table == null) return;
                string current = loc.GetSelectedLanguage();
                bool currentIsFallback = string.Equals(current, Fallback, StringComparison.OrdinalIgnoreCase);
                if (string.Equals(language, current, StringComparison.OrdinalIgnoreCase)) table[key] = text;
                else if (string.Equals(language, Fallback, StringComparison.OrdinalIgnoreCase) && !currentIsFallback && !table.ContainsKey(key)) table[key] = text;
                else return; // another language: it goes in when the player switches to it
                if (_evictAll != null) _evictAll.Invoke(_cacheField.GetValue(loc), null);
            }
            catch (Exception e) { Log.Error("Adding a translation failed: " + e); return; }
            SafeEvents.Invoke(LanguageApplied, "Translations.LanguageApplied");
        }

        private static void Inject(global::Localization loc, string language)
        {
            try
            {
                var table = _translationsField.GetValue(loc) as Dictionary<string, string>;
                if (table == null) return;
                Dictionary<string, string> map;
                if (Words.TryGetValue(Fallback, out map))
                    foreach (var kv in map)
                        if (string.Equals(language, Fallback, StringComparison.OrdinalIgnoreCase) || !table.ContainsKey(kv.Key)) table[kv.Key] = kv.Value;
                if (!string.Equals(language, Fallback, StringComparison.OrdinalIgnoreCase) && Words.TryGetValue(language, out map))
                    foreach (var kv in map) table[kv.Key] = kv.Value;
                if (_evictAll != null) _evictAll.Invoke(_cacheField.GetValue(loc), null);
            }
            catch (Exception e) { Log.Error("Adding translations failed: " + e); return; }
            SafeEvents.Invoke(LanguageApplied, "Translations.LanguageApplied");
        }
    }
}
