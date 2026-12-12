using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Guard
{
    /// <summary>Turns a BepInEx ConfigFile's bound settings into the plain form the checks use. Uses only BepInEx.Configuration.</summary>
    internal static class CfgBinding
    {
        public static List<BoundSetting> Read(ConfigFile config)
        {
            var bound = new List<BoundSetting>();
            foreach (ConfigDefinition def in config.Keys.ToList())
            {
                ConfigEntryBase entry;
                try { entry = config[def]; } catch (Exception) { continue; }
                if (entry == null) continue;
                Type type = entry.SettingType;
                AcceptableValueBase allowed = entry.Description != null ? entry.Description.AcceptableValues : null;
                string current;
                try { current = entry.GetSerializedValue(); } catch (Exception) { current = "?"; }
                string allowedText = null;
                if (allowed != null)
                {
                    try { allowedText = allowed.ToDescriptionString().TrimStart('#', ' ').Trim(); } catch (Exception) { allowedText = "see the file"; }
                }
                bound.Add(new BoundSetting
                {
                    Section = def.Section,
                    Key = def.Key,
                    SettingType = type,
                    Convert = s => TomlTypeConverter.ConvertToValue(s, type),
                    IsAllowed = allowed == null ? (Func<object, bool>)null : allowed.IsValid,
                    AllowedText = allowedText,
                    Current = current,
                });
            }
            return bound;
        }
    }
}
