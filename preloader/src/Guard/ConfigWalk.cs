using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Guard
{
    /// <summary>Counts a mod's settings and reads its key settings (KeyboardShortcut and KeyCode). Uses only BepInEx.Configuration.</summary>
    internal static class ConfigWalk
    {
        public sealed class Result
        {
            public int Settings;
            public string Path;
            public readonly List<KeySetting> Keys = new List<KeySetting>();
        }

        public static Result Read(ConfigFile config, string mod)
        {
            var r = new Result { Path = config.ConfigFilePath };
            foreach (ConfigDefinition def in config.Keys.ToList())
            {
                r.Settings++;
                ConfigEntryBase entry;
                try { entry = config[def]; } catch (Exception) { continue; }
                if (entry == null || entry.SettingType == null) continue;
                string combo = null;
                try
                {
                    string type = entry.SettingType.FullName;
                    if (type == "BepInEx.Configuration.KeyboardShortcut") combo = ShortcutCombo(entry.BoxedValue);
                    else if (type == "UnityEngine.KeyCode") combo = ActivityRules.Combo(Convert.ToString(entry.BoxedValue), null);
                }
                catch (Exception) { }
                if (combo != null) r.Keys.Add(new KeySetting { Mod = mod, Setting = "[" + def.Section + "] " + def.Key, Combo = combo });
            }
            return r;
        }

        /// <summary>MainKey and Modifiers of a KeyboardShortcut, read by name so this file needs no Unity reference.</summary>
        public static string ShortcutCombo(object shortcut)
        {
            if (shortcut == null) return null;
            Type t = shortcut.GetType();
            PropertyInfo main = t.GetProperty("MainKey");
            PropertyInfo mods = t.GetProperty("Modifiers");
            if (main == null) return null;
            string mainKey = Convert.ToString(main.GetValue(shortcut, null));
            var list = new List<string>();
            var e = mods != null ? mods.GetValue(shortcut, null) as IEnumerable : null;
            if (e != null) foreach (object k in e) list.Add(Convert.ToString(k));
            return ActivityRules.Combo(mainKey, list);
        }
    }
}
