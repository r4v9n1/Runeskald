using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Runeskald.Core;
using Runeskald.Localization;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Content
{
    /// <summary>A custom skill.</summary>
    public sealed class SkillDefinition
    {
        /// <summary>
        /// The permanent identifier, for example "MyMod.Runecraft". The skill's id comes from it with the same formula
        /// Jötunn and SkillManager use, so a mod that moves to Runeskald with the same identifier keeps players' levels.
        /// Never change it once players have the skill.
        /// </summary>
        public string Identifier;
        /// <summary>English name shown in the skills list. Add other languages with Translations ("skill_&lt;id&gt;").</summary>
        public string Name;
        /// <summary>English description shown in the skills list tooltip.</summary>
        public string Description = "";
        public Sprite Icon;
        /// <summary>How fast the skill rises; 1 is the game's normal speed.</summary>
        public float IncreaseStep = 1f;
    }

    /// <summary>
    /// Custom skills: added to every player, kept in the save (the game normally drops unknown skills when loading),
    /// named in the skills list, and usable with the "raiseskill" and "resetskill" console commands by identifier or name.
    /// </summary>
    public static class CustomSkills
    {
        private sealed class Entry
        {
            public SkillDefinition Def;
            public Skills.SkillType Type;
            public Skills.SkillDef GameDef;
            public string Owner;
        }

        private static readonly Dictionary<int, Entry> ById = new Dictionary<int, Entry>();
        private static MethodInfo _getSkill;
        private static bool _active;

        internal static void Init()
        {
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Method(typeof(Skills), "GetSkill", new[] { typeof(Skills.SkillType) }, out _getSkill),
            };
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(Skills), "Awake", null, PatchKind.Postfix, typeof(CustomSkills), nameof(SkillsAwakePostfix)),
                PatchSpec.Of(typeof(Skills), "IsSkillValid", new[] { typeof(Skills.SkillType) }, PatchKind.Prefix, typeof(CustomSkills), nameof(IsSkillValidPrefix)),
                PatchSpec.Of(typeof(Skills), "CheatRaiseSkill", new[] { typeof(string), typeof(float), typeof(bool) }, PatchKind.Prefix, typeof(CustomSkills), nameof(CheatRaisePrefix)),
                PatchSpec.Of(typeof(Skills), "CheatResetSkill", new[] { typeof(string) }, PatchKind.Prefix, typeof(CustomSkills), nameof(CheatResetPrefix)),
            };
            _active = Patches.Apply("Skills", specs, members);
        }

        /// <summary>The skill id an identifier gets (without adding it).</summary>
        public static Skills.SkillType IdOf(string identifier) { return (Skills.SkillType)SkillIds.FromIdentifier(identifier); }

        /// <summary>Adds a skill. Returns its id, or <see cref="Skills.SkillType.None"/> when it was refused (the log says why).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Skills.SkillType Add(SkillDefinition def)
        {
            Assembly ownerAssembly = Assembly.GetCallingAssembly();
            if (def == null) throw new ArgumentNullException("def");
            if (string.IsNullOrEmpty(def.Identifier)) throw new ArgumentException("A skill needs an Identifier");
            string owner = ownerAssembly.GetName().Name;
            if (!_active) { Log.Error("Skill '" + def.Identifier + "' of " + owner + " not added: the Skills module is off."); return Skills.SkillType.None; }

            int id = SkillIds.FromIdentifier(def.Identifier);
            Entry existing;
            if (ById.TryGetValue(id, out existing) && existing.Def.Identifier == def.Identifier) return existing.Type;
            var vanilla = new HashSet<int>();
            foreach (var v in Enum.GetValues(typeof(Skills.SkillType))) vanilla.Add((int)v);
            var taken = new Dictionary<int, string>();
            foreach (var kv in ById) taken[kv.Key] = kv.Value.Owner + " (" + kv.Value.Def.Identifier + ")";
            string problem = SkillIds.Problem(id, vanilla, taken);
            if (problem != null) { Log.Error("Skill '" + def.Identifier + "' of " + owner + " refused: " + problem + ". Pick another identifier."); return Skills.SkillType.None; }

            var type = (Skills.SkillType)id;
            var e = new Entry
            {
                Def = def,
                Type = type,
                Owner = owner,
                GameDef = new Skills.SkillDef { m_skill = type, m_icon = def.Icon, m_description = "$skill_" + id + "_description", m_increseStep = def.IncreaseStep > 0 ? def.IncreaseStep : 1f },
            };
            ById[id] = e;
            ContentRegistry.Record(ownerAssembly, ContentKind.Skill, def.Identifier);
            Translations.Add(Translations.Fallback, new Dictionary<string, string>
            {
                { "skill_" + id, string.IsNullOrEmpty(def.Name) ? def.Identifier : def.Name },
                { "skill_" + id + "_description", def.Description ?? "" },
            });
            // A player already in the world gets it at once.
            if (Player.m_localPlayer != null) AddTo(Player.m_localPlayer.GetSkills());
            return type;
        }

        /// <summary>The skill's level (0 to 100) for a player, 0 when unknown.</summary>
        public static float GetLevel(Player player, Skills.SkillType skill)
        {
            var s = player != null ? player.GetSkills() : null;
            return s != null ? s.GetSkillLevel(skill) : 0f;
        }

        /// <summary>The skill's factor (0 to 1) for a player.</summary>
        public static float GetFactor(Player player, Skills.SkillType skill)
        {
            var s = player != null ? player.GetSkills() : null;
            return s != null ? s.GetSkillFactor(skill) : 0f;
        }

        /// <summary>Raises a skill like the game does when the player uses it (factor 1 = one normal use).</summary>
        public static void Raise(Player player, Skills.SkillType skill, float factor = 1f)
        {
            if (player != null) player.RaiseSkill(skill, factor);
        }

        internal static int Count { get { return ById.Count; } }

        private static void AddTo(Skills skills)
        {
            if (skills == null || skills.m_skills == null) return;
            foreach (var e in ById.Values)
            {
                bool have = false;
                foreach (var d in skills.m_skills) if (d != null && d.m_skill == e.Type) { have = true; break; }
                if (!have) skills.m_skills.Add(e.GameDef);
            }
        }

        private static void SkillsAwakePostfix(Skills __instance) { AddTo(__instance); }

        private static bool IsSkillValidPrefix(Skills.SkillType type, ref bool __result)
        {
            if (!ById.ContainsKey((int)type)) return true;
            __result = true;
            return false;
        }

        private static Entry Match(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string n = name.Replace(" ", "").Replace("_", "");
            foreach (var e in ById.Values)
            {
                if (string.Equals(e.Def.Identifier, name, StringComparison.OrdinalIgnoreCase)) return e;
                if (!string.IsNullOrEmpty(e.Def.Name) && string.Equals(e.Def.Name.Replace(" ", "").Replace("_", ""), n, StringComparison.OrdinalIgnoreCase)) return e;
                if (string.Equals(((int)e.Type).ToString(), name, StringComparison.Ordinal)) return e;
            }
            return null;
        }

        private static bool CheatRaisePrefix(Skills __instance, string name, float value, bool showMessage)
        {
            if (name != null && name.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var e in ById.Values) RaiseBy(__instance, e, value, false);
                return true; // the game raises its own skills and prints its message
            }
            var hit = Match(name);
            if (hit == null) return true;
            RaiseBy(__instance, hit, value, showMessage);
            return false;
        }

        private static void RaiseBy(Skills skills, Entry e, float value, bool showMessage)
        {
            try
            {
                var skill = (Skills.Skill)_getSkill.Invoke(skills, new object[] { e.Type });
                skill.m_level = Mathf.Clamp(skill.m_level + value, 0f, 100f);
                string text = "Skill " + (e.Def.Name ?? e.Def.Identifier) + " is now " + skill.m_level.ToString("0.#");
                if (global::Console.instance != null) global::Console.instance.Print(text);
                if (showMessage && Player.m_localPlayer != null) Player.m_localPlayer.Message(MessageHud.MessageType.TopLeft, text);
            }
            catch (Exception ex) { Log.Error("Raising skill " + e.Def.Identifier + " failed: " + ex.Message); }
        }

        private static bool CheatResetPrefix(Skills __instance, string name)
        {
            if (name != null && name.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var e in ById.Values) __instance.ResetSkill(e.Type);
                return true;
            }
            var hit = Match(name);
            if (hit == null) return true;
            __instance.ResetSkill(hit.Type);
            if (global::Console.instance != null) global::Console.instance.Print("Skill " + (hit.Def.Name ?? hit.Def.Identifier) + " reset");
            return false;
        }
    }
}
