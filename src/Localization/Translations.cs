using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Runeskald.Content;
using Runeskald.Core;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Localization
{
    /// <summary>
    /// Translations for mods. Keys are written without the leading "$" ("item_mymead"); use "$item_mymead" in prefabs and UI.
    /// English is the fallback for every language. Words added after the language was set are applied at once. When two mods
    /// set the same word the last one wins and the log names both. Players can correct any word, also the game's own, with
    /// files in BepInEx/config/Runeskald/Translations (same layout as a mod's Translations folder); those always win.
    /// </summary>
    public static class Translations
    {
        public const string Fallback = "English";
        private const string BaseLanguageKey = "language_base";
        private const int MaxProblems = 500;

        private sealed class AddedLanguage { public string Name, Display, Base; }

        private static readonly TranslationTable Table = new TranslationTable();
        private static readonly Dictionary<string, Assembly> Owners = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        private static readonly Dictionary<string, AddedLanguage> Added = new Dictionary<string, AddedLanguage>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> InMenu = new HashSet<string>(StringComparer.Ordinal); // added languages put into the game's list
        private static readonly Dictionary<string, string> Written = new Dictionary<string, string>(StringComparer.Ordinal); // our words in the game's table
        private static readonly List<string> ProblemList = new List<string>();
        private static string _baseLoadedFor;
        private static bool _languagesChecked;
        private static FieldInfo _instanceField, _translationsField, _settingsField, _cacheField;
        private static MethodInfo _evictAll;

        /// <summary>Fired after Runeskald words were put into the game's current language.</summary>
        public static event Action LanguageApplied;

        internal static string PlayersFolder { get { return Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "Runeskald"), "Translations"); } }

        internal static void Init()
        {
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Field(typeof(global::Localization), "m_instance", out _instanceField),
                MemberInfoCheck.Field(typeof(global::Localization), "m_translations", out _translationsField),
                MemberInfoCheck.Field(typeof(global::Localization), "m_localizationSettings", out _settingsField),
            };
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(global::Localization), "SetupLanguage", new[] { typeof(string) }, PatchKind.Postfix, typeof(Translations), nameof(SetupLanguagePostfix)),
            };
            if (!Patches.Apply("Localization", specs, members)) return;
            _cacheField = typeof(global::Localization).GetField("m_cache", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_cacheField != null) _evictAll = _cacheField.FieldType.GetMethod("EvictAll", Type.EmptyTypes);
            LoadPlayersFiles();
            ApplyNow(); // the game may have set its language before Runeskald loaded
        }

        /// <summary>Adds or replaces one word for a language ("English", "German", "Swedish", ... as the game names them).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Add(string language, string key, string text)
        {
            key = AddInternal(Owner(Assembly.GetCallingAssembly()), language, key, text);
            ApplyOne(language, key);
        }

        /// <summary>Adds many words for a language.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Add(string language, IDictionary<string, string> words)
        {
            if (words == null) throw new ArgumentNullException("words");
            string owner = Owner(Assembly.GetCallingAssembly());
            foreach (var kv in words) AddInternal(owner, language, kv.Key, kv.Value);
            ApplyNow();
        }

        /// <summary>
        /// Adds a language the game does not have to the language setting. Until a word is translated the player sees it in the
        /// base language, and in English where that has none either, the game's own texts included. Does nothing for a language the
        /// game already has. A language file can do the same without code: give it the word "language_&lt;name&gt;" (the name shown
        /// in the settings) and, when the base is not English, "language_base".
        /// </summary>
        /// <param name="language">Its name in files and code: letters, digits and _ ("Nynorsk").</param>
        /// <param name="displayName">The name shown in the settings. With a * in it the game shows its "community translation" note.</param>
        /// <param name="baseLanguage">A language of the game that fills the gaps ("Norwegian").</param>
        public static void AddLanguage(string language, string displayName, string baseLanguage = Fallback)
        {
            if (!LanguageRules.IsValidName(language)) throw new ArgumentException("A language name has letters, digits and _ only: '" + language + "'", "language");
            if (Added.ContainsKey(language)) return; // another mod added it; the words of both are used
            Added[language] = new AddedLanguage
            {
                Name = language,
                Display = string.IsNullOrEmpty(displayName) ? language : displayName,
                Base = string.IsNullOrEmpty(baseLanguage) ? Fallback : baseLanguage,
            };
            ApplyNow();
        }

        /// <summary>The languages the player can choose: the game's and the added ones. Empty before the game has loaded its own.</summary>
        public static IList<string> Languages
        {
            get
            {
                var loc = Live();
                return loc == null ? new List<string>() : new List<string>(loc.GetLanguages());
            }
        }

        /// <summary>
        /// Loads the calling mod's translation files from a "Translations" folder next to the DLL and from embedded resources
        /// named *.Translations.&lt;...&gt;. Returns the number of words loaded. Files:
        /// Translations/&lt;Language&gt;.json or .yaml, or any such files in Translations/&lt;Language&gt;/ - one language, "key": "text";
        /// any .csv or .tsv file - a sheet whose first row is key,English,German,... with one language per column.
        /// A line that cannot be used is logged with its number and the rest of the file is used.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int LoadModFiles(Assembly mod = null)
        {
            mod = mod ?? Assembly.GetCallingAssembly();
            string owner = Owner(mod);
            int count = LoadFolder(owner, Path.Combine(Path.GetDirectoryName(mod.Location), "Translations"));
            string[] resources = mod.GetManifestResourceNames();
            Array.Sort(resources, StringComparer.Ordinal);
            foreach (var res in resources)
            {
                var format = TranslationFormats.Of(res);
                if (format == TranslationFormats.Format.None || res.IndexOf(".Translations.", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string language = null;
                if (!TranslationFormats.IsSheet(format) && (language = TranslationNames.LanguageFromResource(res)) == null)
                {
                    Log.Warn("Translation resource '" + res + "' has no language in its name (expected *.Translations.<Language>.json); skipped.");
                    continue;
                }
                count += Load(owner, language, format, res, () =>
                {
                    using (var s = mod.GetManifestResourceStream(res))
                    using (var r = new StreamReader(s)) return r.ReadToEnd();
                });
            }
            ApplyNow();
            return count;
        }

        /// <summary>
        /// Takes out every word the calling mod (or the given one) added. The text that was there before comes back: another mod's,
        /// or the game's. A language it added stays in the settings until the game is restarted. Returns the number of words.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Remove(Assembly mod = null)
        {
            return TakeOut(Owner(mod ?? Assembly.GetCallingAssembly()));
        }

        /// <summary>
        /// The mod whose text is used for a word: its plugin GUID, "players" for a correction from BepInEx/config, or null when
        /// no mod has set the word in this language (it is the game's own, or missing).
        /// </summary>
        public static string GetOwner(string language, string key)
        {
            string text, owner;
            if (!Table.TryGet(language, Bare(key), out text, out owner)) return null;
            Assembly a;
            return Owners.TryGetValue(owner, out a) ? ContentRegistry.OwnerGuid(a) : owner;
        }

        /// <summary>What could not be used or is set by two mods: one line per file line, word or language, as in the log.</summary>
        public static IList<string> Problems { get { return new List<string>(ProblemList); } }

        /// <summary>Translates a "$key" text with the game's current language (shortcut for Localization.instance.Localize).</summary>
        public static string Localize(string text)
        {
            return global::Localization.instance != null ? global::Localization.instance.Localize(text) : text;
        }

        // ---- files ----

        private static void LoadPlayersFiles()
        {
            int count = LoadFolder(TranslationTable.Players, PlayersFolder);
            if (count > 0) Log.Info("Translations: " + count + " corrected words from " + PlayersFolder + ".");
        }

        private static int LoadFolder(string owner, string root)
        {
            int count = 0;
            try
            {
                if (!Directory.Exists(root)) return 0;
                // Sorted, so the same file wins on every machine when two of them set one word.
                string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
                Array.Sort(files, StringComparer.Ordinal);
                foreach (var path in files)
                {
                    var format = TranslationFormats.Of(path);
                    if (format == TranslationFormats.Format.None) continue;
                    string[] parts = path.Substring(root.Length).TrimStart('\\', '/').Split('\\', '/');
                    string language = TranslationFormats.IsSheet(format) ? null : parts.Length > 1 ? parts[0] : Path.GetFileNameWithoutExtension(path);
                    count += Load(owner, language, format, path, () => File.ReadAllText(path));
                }
            }
            catch (Exception e) { Log.Error("Translation folder '" + root + "' could not be read: " + e.Message); }
            return count;
        }

        /// <summary>Each file on its own: one that cannot be read is logged and the others still load.</summary>
        private static int Load(string owner, string language, TranslationFormats.Format format, string source, Func<string> read)
        {
            TranslationFile file;
            try
            {
                string text = read();
                file = format == TranslationFormats.Format.Json ? ReadJson(text)
                    : format == TranslationFormats.Format.Yaml ? TranslationFormats.ReadYaml(text)
                    : TranslationFormats.ReadSheet(text, format == TranslationFormats.Format.Tsv ? '\t' : ',');
            }
            catch (Exception e) { Log.Error("Translation file '" + source + "' could not be read: " + e.Message); return 0; }

            int count = 0;
            var bases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var w in file.Words) if (w.Key == BaseLanguageKey) bases[w.Language ?? language] = w.Text;
            foreach (var w in file.Words)
            {
                string lang = w.Language ?? language;
                if (w.Key == BaseLanguageKey) continue;
                if (string.Equals(w.Key, "language_" + lang, StringComparison.OrdinalIgnoreCase) && LanguageRules.IsValidName(lang))
                {
                    string from;
                    AddLanguage(lang, w.Text, bases.TryGetValue(lang, out from) ? from : Fallback); // no effect for a language of the game
                }
                AddInternal(owner, lang, w.Key, w.Text);
                count++;
            }
            for (int i = 0; i < file.Problems.Count; i++)
            {
                Problem(source + ", " + file.Problems[i]);
                if (i < 5) Log.Warn("Translation file '" + source + "', " + file.Problems[i] + ". The rest of the file is used.");
                else if (i == 5) Log.Warn("Translation file '" + source + "' has " + file.Problems.Count + " such lines; console command \"runeskald translations\" lists them.");
            }
            return count;
        }

        private static TranslationFile ReadJson(string text)
        {
            var file = new TranslationFile();
            using (var r = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
            {
                try
                {
                    if (!r.Read()) return file; // empty
                    if (r.TokenType != JsonToken.StartObject) { file.Problem(r.LineNumber, "expected { \"key\": \"text\", ... }"); return file; }
                    while (r.Read() && r.TokenType != JsonToken.EndObject)
                    {
                        if (r.TokenType != JsonToken.PropertyName) continue; // a comment
                        string key = (string)r.Value;
                        int line = r.LineNumber;
                        if (!r.Read()) break;
                        if (r.TokenType == JsonToken.StartObject || r.TokenType == JsonToken.StartArray)
                        {
                            file.Problem(line, "'" + key + "' is not a text");
                            r.Skip();
                        }
                        else file.Add(null, key, Convert.ToString(r.Value, CultureInfo.InvariantCulture), line);
                    }
                }
                catch (JsonReaderException e) { file.Problem(e.LineNumber, "the JSON is broken here and nothing after it can be read (" + e.Message + ")"); }
            }
            return file;
        }

        // ---- words ----

        private static string Owner(Assembly a)
        {
            // The plugin's GUID is not known yet while the plugin is in its own Awake, so the DLL's name is kept here.
            string name = a.GetName().Name;
            Owners[name] = a;
            return name;
        }

        private static string Bare(string key) { return !string.IsNullOrEmpty(key) && key[0] == '$' ? key.Substring(1) : key; }

        private static string AddInternal(string owner, string language, string key, string text)
        {
            if (string.IsNullOrEmpty(language) || string.IsNullOrEmpty(key)) throw new ArgumentException("language and key are required");
            key = Bare(key);
            string other = Table.Set(owner, language, key, text);
            // Runeskald's own words are the names mods give their skills: translating those is the normal use.
            string self = typeof(Translations).Assembly.GetName().Name;
            if (other != null && other != self && owner != self)
            {
                Problem(owner + " replaces " + other + "'s text of '" + key + "' (" + language + ")");
                Log.WarnOnce("tr-" + owner + "|" + other, "Translations: " + owner + " replaces " + other + "'s text of '" + key + "' (" + language
                    + "). The last mod wins; console command \"runeskald translations\" lists all such words.");
            }
            return key;
        }

        private static void Problem(string line)
        {
            if (ProblemList.Count < MaxProblems && !ProblemList.Contains(line)) ProblemList.Add(line);
        }

        private static int TakeOut(string owner)
        {
            var keys = Table.RemoveOwner(owner);
            var loc = Live();
            if (loc == null || keys.Count == 0) return keys.Count;
            try
            {
                var table = _translationsField.GetValue(loc) as Dictionary<string, string>;
                if (table != null) foreach (var key in keys) { table.Remove(key); Written.Remove(key); }
                loc.SetupLanguage(loc.GetSelectedLanguage()); // the game's own texts again; our postfix puts the other words on top
            }
            catch (Exception e) { Log.Error("Taking translations out failed: " + e); }
            return keys.Count;
        }

        // ---- the game's table ----

        private static global::Localization Live()
        {
            // Never global::Localization.instance: that would create it early.
            return !Patches.IsActive("Localization") || _instanceField == null ? null : _instanceField.GetValue(null) as global::Localization;
        }

        private static void SetupLanguagePostfix(global::Localization __instance, string language)
        {
            _baseLoadedFor = null;
            Inject(__instance, language);
        }

        private static void ApplyNow()
        {
            var loc = Live();
            if (loc != null) Inject(loc, loc.GetSelectedLanguage());
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>The added language of this name, or null when there is none or the game has the language itself.</summary>
        private static AddedLanguage AddedOnly(string language)
        {
            AddedLanguage added;
            return language != null && Added.TryGetValue(language, out added) && InMenu.Contains(added.Name) ? added : null;
        }

        /// <summary>The languages whose words are used, best first, and how many of them replace the game's text (the rest only fill gaps).</summary>
        private static List<string> Chain(string language, out int own)
        {
            var chain = new List<string> { language };
            AddedLanguage added = AddedOnly(language);
            if (added != null && !Same(added.Base, language) && !Same(added.Base, Fallback)) chain.Add(added.Base);
            own = chain.Count;
            if (!Same(language, Fallback))
            {
                chain.Add(Fallback);
                if (added != null && Same(added.Base, Fallback)) own++; // its game text is the English one
            }
            return chain;
        }

        /// <summary>Puts one word into the game's table by the same rule as <see cref="Inject"/>, instead of all words again.</summary>
        private static void ApplyOne(string language, string key)
        {
            var loc = Live();
            if (loc == null) return;
            try
            {
                var table = _translationsField.GetValue(loc) as Dictionary<string, string>;
                if (table == null) return;
                int own;
                var chain = Chain(loc.GetSelectedLanguage(), out own);
                bool written = false;
                for (int i = 0; i < chain.Count; i++)
                {
                    string text, owner;
                    if (!Table.TryGet(chain[i], key, out text, out owner)) continue;
                    if (Same(chain[i], language)) written = Write(table, key, text, i >= own);
                    break;
                }
                if (!written) return; // another language: it goes in when the player switches to it
                Evict(loc);
            }
            catch (Exception e) { Log.Error("Adding a translation failed: " + e); return; }
            SafeEvents.Invoke(LanguageApplied, "Translations.LanguageApplied");
        }

        /// <summary>A gap filler takes the place of nothing but a missing word or our own earlier one.</summary>
        private static bool Write(Dictionary<string, string> table, string key, string text, bool onlyGap)
        {
            string live, ours;
            if (onlyGap && table.TryGetValue(key, out live) && !(Written.TryGetValue(key, out ours) && ours == live)) return false;
            table[key] = text;
            Written[key] = text;
            return true;
        }

        private static void Inject(global::Localization loc, string language)
        {
            try
            {
                var table = _translationsField.GetValue(loc) as Dictionary<string, string>;
                if (table == null) return;
                List<string> menu = loc.GetLanguages(); // the game's own list, not a copy
                foreach (var a in Added.Values)
                {
                    if (!InMenu.Contains(a.Name))
                    {
                        if (menu.Exists(l => Same(l, a.Name))) continue; // the game has it
                        menu.Add(a.Name);
                        InMenu.Add(a.Name);
                        Log.Info("Translations: language " + a.Name + " (" + a.Display + ") added to the settings; gaps are filled from " + a.Base + ".");
                    }
                    else if (!menu.Contains(a.Name)) menu.Add(a.Name);
                    table["language_" + a.Name.ToLower()] = a.Display; // the settings page shows this in every language
                }
                var added = AddedOnly(language);
                if (added != null && _baseLoadedFor != added.Name)
                {
                    LoadGameTexts(loc, added, menu);
                    _baseLoadedFor = added.Name;
                }
                int own;
                var chain = Chain(language, out own);
                for (int i = chain.Count - 1; i >= 0; i--) // best last, so it stays
                    foreach (var kv in Table.Words(chain[i]))
                        Write(table, kv.Key, kv.Value, i >= own);
                Evict(loc);
            }
            catch (Exception e) { Log.Error("Adding translations failed: " + e); return; }
            SafeEvents.Invoke(LanguageApplied, "Translations.LanguageApplied");
        }

        /// <summary>
        /// The game has no column for an added language and would show [key] everywhere. Its base language is read instead, file
        /// by file, so a file that does have the language keeps its own texts.
        /// </summary>
        private static void LoadGameTexts(global::Localization loc, AddedLanguage added, List<string> menu)
        {
            var settings = _settingsField.GetValue(null) as LocalizationSettings;
            if (settings == null) return;
            string from = menu.Find(l => Same(l, added.Base) && !InMenu.Contains(l));
            if (from == null)
            {
                Log.WarnOnce("tr-base-" + added.Name, "Translations: the base language '" + added.Base + "' of " + added.Name + " is not one of the game's; English is used.");
                from = Fallback;
            }
            foreach (TextAsset asset in settings.Localizations)
            {
                if (asset == null) continue;
                List<string> has = TranslationFormats.Header(asset.text);
                loc.LoadCSV(asset, has.Contains(from) ? from : Fallback);
                if (has.Contains(added.Name)) loc.LoadCSV(asset, added.Name);
            }
        }

        private static void Evict(global::Localization loc)
        {
            if (_evictAll != null) _evictAll.Invoke(_cacheField.GetValue(loc), null);
        }

        // ---- checks and the console command ----

        /// <summary>Once, when every mod has loaded and the game's languages are known: names that fit no language.</summary>
        internal static void Tick()
        {
            if (_languagesChecked) return;
            var loc = Live();
            if (loc == null) return;
            _languagesChecked = true;
            CheckLanguages(loc);
        }

        private static void CheckLanguages(global::Localization loc)
        {
            var menu = loc.GetLanguages();
            foreach (var language in new List<string>(Table.Languages))
            {
                if (menu.Exists(l => Same(l, language))) continue;
                string near = LanguageRules.Nearest(language, menu);
                string line = "there is no language '" + language + "' in the game" + (near != null ? "; did you mean '" + near + "'?" : ".")
                    + " Its words are not used. A new language needs the word \"language_" + language.ToLowerInvariant() + "\" in its file, or Translations.AddLanguage.";
                if (ProblemList.Contains(line)) continue;
                Problem(line);
                Log.Warn("Translations: " + line);
            }
        }

        /// <summary>"runeskald translations [reload]".</summary>
        internal static void Command(bool reload, Action<string> reply)
        {
            if (reload)
            {
                ProblemList.RemoveAll(p => p.StartsWith(PlayersFolder, StringComparison.OrdinalIgnoreCase));
                TakeOut(TranslationTable.Players);
                int count = LoadFolder(TranslationTable.Players, PlayersFolder);
                ApplyNow();
                var loc = Live();
                if (loc != null) CheckLanguages(loc);
                reply("Read " + count + " corrected words again. Texts already on the screen change when they are shown the next time.");
            }
            reply("Your own corrections go into " + PlayersFolder + " (<Language>.json, .yaml, or a .csv or .tsv sheet).");
            foreach (var kv in Table.CountByOwner()) reply("  " + kv.Key + ": " + kv.Value + " words in use");
            foreach (var a in Added.Values) if (InMenu.Contains(a.Name)) reply("  added language " + a.Name + " (" + a.Display + "), base " + a.Base);
            reply(ProblemList.Count == 0 ? "No problems." : "Problems: " + ProblemList.Count);
            foreach (var p in ProblemList) reply("  " + p);
        }
    }
}
