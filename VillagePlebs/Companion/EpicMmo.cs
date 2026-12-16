using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using static VillagePlebs.Words;

namespace VillagePlebs
{
    internal static class EpicMmo
    {
        public const string PluginId = "WackyMole.EpicMMOSystem";
        public const string XpKey = "vp_mmoxp";

        private static bool _checked, _have;
        private static Type _main;
        private static MethodInfo _key, _xpOverride, _contains, _exp, _maxExp;

        public static bool Installed { get { if (!_checked) Detect(); return _have; } }

        public static bool On => Installed && MainConfig.mmoExp.Value > 0f;

        private static void Detect()
        {
            if (ZNetScene.instance == null) return;
            _checked = true;
            try
            {
                Type main = BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(PluginId, out PluginInfo info) && info.Instance != null
                    ? info.Instance.GetType() : Type.GetType("EpicMMOSystem.EpicMMOSystem, EpicMMOSystem");
                if (main == null) return;
                Type monsters = main.Assembly.GetType("EpicMMOSystem.DataMonsters");
                const BindingFlags S = BindingFlags.Public | BindingFlags.Static;
                _key = monsters?.GetMethod("GetConfigurationKey", S, null, new[] { typeof(Character) }, null);
                _xpOverride = monsters?.GetMethod("GetXPOverride", S, null, new[] { typeof(Character) }, null);
                _contains = monsters?.GetMethod("contains", S, null, new[] { typeof(string) }, null);
                _exp = monsters?.GetMethod("getExp", S, null, new[] { typeof(string) }, null);
                _maxExp = monsters?.GetMethod("getMaxExp", S, null, new[] { typeof(string) }, null);
                _main = main;
                _have = _contains != null && _exp != null && _maxExp != null && Entry("maxLevel") != null && Entry("levelExp") != null;
                VillagePlebsPlugin.Instance?.Note(_have ? "EpicMMO System found: companions earn experience and levels, and their kills count for their player as a tame's"
                                            : "EpicMMO System found, but not the parts companions need (a new version?): companions don't level with it");
            }
            catch (Exception e) { _have = false; VillagePlebsPlugin.Instance?.Warn("Looking for EpicMMO System: " + e.Message); }
        }

        private static readonly Dictionary<string, ConfigEntryBase> Entries = new Dictionary<string, ConfigEntryBase>();

        private static ConfigEntryBase Entry(string field)
        {
            if (Entries.TryGetValue(field, out ConfigEntryBase e)) return e;
            try { e = _main?.GetField(field, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as ConfigEntryBase; } catch { e = null; }
            return Entries[field] = e;
        }

        private static float F(string field, float fallback) { try { return Entry(field) is ConfigEntryBase e ? Convert.ToSingle(e.BoxedValue, CultureInfo.InvariantCulture) : fallback; } catch { return fallback; } }
        private static int I(string field, int fallback) { try { return Entry(field) is ConfigEntryBase e ? Convert.ToInt32(e.BoxedValue, CultureInfo.InvariantCulture) : fallback; } catch { return fallback; } }
        private static bool B(string field, bool fallback) => Entry(field)?.BoxedValue is bool b ? b : fallback;
        private static string Str(string field) => Entry(field)?.BoxedValue as string ?? "";

        private static long[] _need;
        private static string _needFor;

        private static long[] Need()
        {
            int max = Mathf.Max(1, I("maxLevel", 100)), first = I("levelExp", 300);
            float mult = F("multiNextLevel", 1.05f);
            bool add = B("levelexpforeachlevel", true);
            string sig = $"{max}|{first}|{mult}|{add}";
            if (sig == _needFor) return _need;
            var need = new long[max + 1];
            long n = add ? 0L : first;
            for (int i = 1; i <= max; i++)
            {
                n = add ? (long)Math.Round(n * mult + first) : (long)Math.Round(n * mult);
                need[i] = Math.Max(1L, n);
            }
            _needFor = sig;
            return _need = need;
        }

        public static int LevelOf(long total, out long into, out long toGo)
        {
            long[] need = Need();
            int max = need.Length - 1, level = 1;
            long rest = Math.Max(0L, total);
            while (level < max && rest >= need[level]) { rest -= need[level]; level++; }
            into = rest;
            toGo = level < max ? need[level] : 0L;
            return level;
        }

        public static long Xp(Component c)
        {
            long saved = Companion.Zdo(c)?.GetLong(XpKey, 0L) ?? 0L;
            return c is Humanoid h && Unsaved.TryGetValue(h, out Held held) ? saved + held.Xp : saved;
        }

        public static void SetXp(Humanoid c, long total)
        {
            Unsaved.Remove(c);
            ZDO z = Companion.Zdo(c);
            if (z != null && z.GetLong(XpKey, 0L) != Math.Max(0L, total)) z.Set(XpKey, Math.Max(0L, total));
        }

        internal struct Bonus
        {
            public int Level, Points, Strength, Intellect, Body, Vigour;
            public float Physical, Magic, Health, Stamina, PhysicalArmor, MagicArmor;
        }

        private static readonly Dictionary<long, (float at, Bonus bonus)> Worth = new Dictionary<long, (float, Bonus)>();

        public static Bonus Of(Component c)
        {
            var b = new Bonus { Level = 1 };
            if (!On || c == null) return b;
            // Asked for several times a step by every companion: worked out once a second for each amount of experience.
            long xp = Xp(c);
            if (Worth.TryGetValue(xp, out var known) && Time.time - known.at < 1f) return known.bonus;
            b.Level = LevelOf(xp, out _, out _);
            int points = b.Level * I("freePointForLevel", 5) + I("startFreePoint", 5);
            foreach (string part in Str("levelsForBinusFreePoint").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] f = part.Split(':');
                if (f.Length == 2 && int.TryParse(f[0].Trim(), out int at) && int.TryParse(f[1].Trim(), out int more) && at <= b.Level) points += more;
            }
            b.Points = points;
            int attack = Mathf.RoundToInt(points * 0.4f), body = Mathf.RoundToInt(points * 0.3f), vigour = points - attack - body;
            b.Strength = Mathf.Min(attack, I("maxValueStrength", 200));
            b.Intellect = Mathf.Min(attack, I("maxValueIntelligence", 200));
            b.Body = Mathf.Min(body, I("maxValueEndurance", 200));
            b.Vigour = Mathf.Min(vigour, I("maxValueVigour", 200));
            b.Physical = b.Strength * F("physicDamage", 0.2f);
            b.Magic = b.Intellect * F("magicDamage", 0.2f);
            b.Stamina = b.Body * F("addStamina", 1f);
            b.PhysicalArmor = Mathf.Min(80f, b.Body * F("physicArmor", 0.15f));
            b.Health = b.Vigour * F("addHp", 1f);
            b.MagicArmor = Mathf.Min(80f, b.Vigour * F("magicArmor", 0.1f));
            if (Worth.Count > 64) Worth.Clear();
            Worth[xp] = (Time.time, b);
            return b;
        }

        public static float Health(Component c) => On ? Of(c).Health : 0f;
        public static float Stamina(Component c) => On ? Of(c).Stamina : 0f;

        private static int KillXp(Character victim, string name, int stars)
        {
            string key = victim != null && _key != null ? _key.Invoke(null, new object[] { victim }) as string ?? name : name;
            if (!Contains(key)) key = name;
            int over = victim != null && _xpOverride != null ? (int)_xpOverride.Invoke(null, new object[] { victim }) : -1;
            if (over >= 0) return over;
            if (!Contains(key)) return 0;
            int exp = (int)_exp.Invoke(null, new object[] { key }), max = (int)_maxExp.Invoke(null, new object[] { key });
            return Convert.ToInt32(exp + max * F("expForLvlMonster", 0.25f) * Mathf.Max(0, stars - 1));
        }

        private static bool Contains(string key) => !string.IsNullOrEmpty(key) && (bool)_contains.Invoke(null, new object[] { key });

        public static void Killed(Humanoid c, Character victim)
        {
            if (!On || c == null || victim == null || victim.IsPlayer() || Companion.Is(victim) || victim.IsTamed()) return;
            try { Earn(c, KillXp(victim, victim.gameObject.name, victim.GetLevel())); }
            catch (Exception e) { VillagePlebsPlugin.Instance?.Warn("EpicMMO experience for a kill: " + e.Message); }
        }

        public enum Work { Tree, Mining, Destructible, Pick }

        public static void Worked(Humanoid c, Component thing, Work kind, int times = 1, bool away = false)
        {
            if (!On || c == null || thing == null || times <= 0 || B("disableNonCombatObjects", false)) return;
            if (B(kind == Work.Tree ? "disableTreeXP" : kind == Work.Destructible ? "disableDestructablesXP" : "disableMiningXP", false)) return;
            try
            {
                string name = thing.gameObject.name;
                if (kind == Work.Pick && !away)
                {
                    if (!Unsaved.TryGetValue(c, out Held held) || Time.time >= held.NextPick) Hold(c).NextPick = Time.time + 3f;
                    else return;
                }
                if (!Contains(name)) return;
                int xp = 0;
                for (int i = 0; i < times; i++) xp += (int)_exp.Invoke(null, new object[] { name });
                Earn(c, xp);
            }
            catch (Exception e) { VillagePlebsPlugin.Instance?.Warn("EpicMMO experience for work: " + e.Message); }
        }

        public static void WorkedAway(Humanoid c, GameObject prefab, Work kind, int times)
        {
            if (prefab == null || !On || B("disableNonCombatObjects", false) || B(kind == Work.Tree ? "disableTreeXP" : "disableMiningXP", false)) return;
            try
            {
                string name = prefab.name + "(Clone)";
                if (!Contains(name)) return;
                int xp = 0;
                for (int i = 0; i < times; i++) xp += (int)_exp.Invoke(null, new object[] { name });
                Earn(c, xp);
            }
            catch (Exception e) { VillagePlebsPlugin.Instance?.Warn("EpicMMO experience while away: " + e.Message); }
        }

        public static void KilledAway(Humanoid c, GameObject prefab)
        {
            if (!On || c == null || prefab == null) return;
            try { Earn(c, KillXp(null, prefab.name + "(Clone)", 1)); }
            catch (Exception e) { VillagePlebsPlugin.Instance?.Warn("EpicMMO experience while away: " + e.Message); }
        }

        private class Held { public long Xp; public float Due, NextPick; }
        private static readonly Dictionary<Humanoid, Held> Unsaved = new Dictionary<Humanoid, Held>();

        private static Held Hold(Humanoid c)
        {
            if (Unsaved.TryGetValue(c, out Held held)) return held;
            foreach (Humanoid gone in new List<Humanoid>(Unsaved.Keys)) if (gone == null) Unsaved.Remove(gone);
            return Unsaved[c] = new Held();
        }

        private static void Earn(Humanoid c, int xp)
        {
            if (xp <= 0 || Companion.Zdo(c) == null || !c.GetComponent<ZNetView>().IsOwner()) return;
            long gained = (long)Math.Round(xp * F("rateExp", 1f) * MainConfig.mmoExp.Value);
            if (gained <= 0L) return;
            long before = Xp(c);
            int was = LevelOf(before, out _, out _), now = LevelOf(before + gained, out _, out _);
            Held held = Hold(c);
            if (held.Xp == 0L) held.Due = Time.time + 10f;
            held.Xp += gained;
            if (now > was) { Save(c); LevelUp(c, now); }
        }

        private static void Save(Humanoid c)
        {
            if (!Unsaved.TryGetValue(c, out Held held)) return;
            Unsaved.Remove(c);
            ZDO z = Companion.Zdo(c);
            if (z == null || held.Xp <= 0L || !c.GetComponent<ZNetView>().IsOwner()) return;
            z.Set(XpKey, z.GetLong(XpKey, 0L) + held.Xp);
            Unsaved[c] = new Held { NextPick = held.NextPick };
        }

        public static void Tick(Humanoid c)
        {
            if (Unsaved.TryGetValue(c, out Held held) && held.Xp > 0L && Time.time >= held.Due) Save(c);
        }

        public static void Forget()
        {
            foreach (Humanoid c in new List<Humanoid>(Unsaved.Keys)) if (c != null) { try { Save(c); } catch { } }
            Unsaved.Clear();
        }

        private static void LevelUp(Humanoid c, int level)
        {
            Brain.Get(c)?.Remember(P("villagepleb_mmo_reached", level));
            if (level % 5 == 0) Journal.Add(c, P("villagepleb_mmo_reached", level));
            if (Player.m_localPlayer != null && Companion.Master(c) == Player.m_localPlayer)
                VillagePlebsPlugin.Tell(P("villagepleb_mmo_levelup_tell", Companion.NameOf(c), level));
            Player proto = ZNetScene.instance?.GetPrefab("Player")?.GetComponent<Player>();
            proto?.m_skillLevelupEffects.Create(c.GetHeadPoint(), c.transform.rotation, c.transform);
            VillagePlebsPlugin.Instance?.Note($"{Companion.NameOf(c)} reached EpicMMO level {level}");
        }

        public static long AfterDeath(long total)
        {
            if (!Installed || total <= 0L || !B("lossExp", true)) return total;
            LevelOf(total, out long into, out _);
            float loss = Mathf.Clamp01(UnityEngine.Random.Range(F("minLossExp", 0.05f), F("maxLossExp", 0.25f)));
            return total - (long)(into * loss);
        }

        public static void Boost(Character c, HitData hit)
        {
            Bonus b = Of(c);
            float p = 1f + b.Physical / 100f, m = 1f + b.Magic / 100f;
            hit.m_damage.m_blunt *= p; hit.m_damage.m_slash *= p; hit.m_damage.m_pierce *= p; hit.m_damage.m_chop *= p; hit.m_damage.m_pickaxe *= p;
            hit.m_damage.m_fire *= m; hit.m_damage.m_frost *= m; hit.m_damage.m_lightning *= m; hit.m_damage.m_poison *= m; hit.m_damage.m_spirit *= m;
        }

        public static void Resist(Character c, HitData hit)
        {
            Bonus b = Of(c);
            float p = 1f - b.PhysicalArmor / 100f, m = 1f - b.MagicArmor / 100f;
            hit.m_damage.m_blunt *= p; hit.m_damage.m_slash *= p; hit.m_damage.m_pierce *= p; hit.m_damage.m_chop *= p; hit.m_damage.m_pickaxe *= p;
            hit.m_damage.m_fire *= m; hit.m_damage.m_frost *= m; hit.m_damage.m_lightning *= m; hit.m_damage.m_poison *= m; hit.m_damage.m_spirit *= m;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    internal static class EpicMmo_Boost
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            if (hit == null || !EpicMmo.On) return;
            Character a = hit.GetAttacker();
            if (a == null || a == __instance || !Companion.Is(a) || !a.GetComponent<ZNetView>().IsOwner()) return;
            EpicMmo.Boost(a, hit);
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    internal static class EpicMmo_CreditKill
    {
        private static readonly AccessTools.FieldRef<Character, bool> Tamed = AccessTools.FieldRefAccess<Character, bool>("m_tamed");
        private static readonly AccessTools.FieldRef<Character, float> TamedCheck = AccessTools.FieldRefAccess<Character, float>("m_lastTamedCheck");
        private static Character _as;
        private static float _check;

        [HarmonyPriority(Priority.First), HarmonyBefore(EpicMmo.PluginId)]
        private static void Prefix(Character __instance, HitData hit)
        {
            if (_as != null || hit == null || !EpicMmo.Installed || __instance.IsPlayer() || __instance.IsTamed() || Companion.Is(__instance)) return;
            Character a = hit.GetAttacker();
            if (a == null || a == __instance || !Companion.Is(a) || a.IsTamed()) return;
            _as = a;
            _check = TamedCheck(a);
            Tamed(a) = true;
            TamedCheck(a) = Time.time;
        }

        internal static void Restore()
        {
            if (ReferenceEquals(_as, null)) return;
            Character a = _as;
            _as = null;
            if (a == null) return;
            Tamed(a) = false;
            TamedCheck(a) = _check;
        }

        private static Exception Finalizer(Exception __exception) { Restore(); return __exception; }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    internal static class EpicMmo_CreditKill_End
    {
        [HarmonyPriority(Priority.Last), HarmonyAfter(EpicMmo.PluginId)]
        private static void Prefix() => EpicMmo_CreditKill.Restore();
    }

    internal static class EpicMmo_Work
    {
        internal static Humanoid Worker(HitData hit, int minToolTier)
        {
            if (hit == null || !hit.CheckToolTier(minToolTier) || hit.GetTotalDamage() < 1f) return null;
            return hit.GetAttacker() is Humanoid h && Companion.Is(h) && h.GetComponent<ZNetView>().IsOwner() ? h : null;
        }

        internal static bool Standing(Component thing, float health)
        {
            if (!EpicMmo.On) return false;
            ZNetView v = thing.GetComponent<ZNetView>();
            return v != null && v.IsValid() && v.IsOwner() && v.GetZDO().GetFloat(ZDOVars.s_health, health) > 0f;
        }

        internal static bool Gone(Component thing) { ZNetView v = thing.GetComponent<ZNetView>(); return v == null || !v.IsValid(); }
    }

    [HarmonyPatch(typeof(TreeBase), "RPC_Damage")]
    internal static class EpicMmo_Tree
    {
        private static void Prefix(TreeBase __instance, out bool __state) => __state = EpicMmo_Work.Standing(__instance, __instance.m_health);

        private static void Postfix(TreeBase __instance, HitData hit, bool __state)
        {
            if (__state && EpicMmo_Work.Gone(__instance) && EpicMmo_Work.Worker(hit, __instance.m_minToolTier) is Humanoid h) EpicMmo.Worked(h, __instance, EpicMmo.Work.Tree);
        }
    }

    [HarmonyPatch(typeof(TreeLog), "RPC_Damage")]
    internal static class EpicMmo_Log
    {
        private static void Prefix(TreeLog __instance, out bool __state) => __state = EpicMmo_Work.Standing(__instance, __instance.m_health);

        private static void Postfix(TreeLog __instance, HitData hit, bool __state)
        {
            if (__state && EpicMmo_Work.Worker(hit, __instance.m_minToolTier) is Humanoid h) EpicMmo.Worked(h, __instance, EpicMmo.Work.Tree);
        }
    }

    [HarmonyPatch(typeof(MineRock), "RPC_Hit")]
    internal static class EpicMmo_Rock
    {
        private static void Prefix(MineRock __instance, out bool __state) => __state = EpicMmo_Work.Standing(__instance, 1f);

        private static void Postfix(MineRock __instance, HitData hit, bool __state)
        {
            if (__state && EpicMmo_Work.Worker(hit, __instance.m_minToolTier) is Humanoid h) EpicMmo.Worked(h, __instance, EpicMmo.Work.Mining);
        }
    }

    [HarmonyPatch(typeof(MineRock5), "RPC_Damage")]
    internal static class EpicMmo_Rock5
    {
        private static void Prefix(MineRock5 __instance, out bool __state) => __state = EpicMmo_Work.Standing(__instance, 1f);

        private static void Postfix(MineRock5 __instance, HitData hit, bool __state)
        {
            if (__state && EpicMmo_Work.Worker(hit, __instance.m_minToolTier) is Humanoid h) EpicMmo.Worked(h, __instance, EpicMmo.Work.Mining);
        }
    }

    [HarmonyPatch(typeof(Destructible), "RPC_Damage")]
    internal static class EpicMmo_Destructible
    {
        private static readonly AccessTools.FieldRef<Destructible, bool> Destroyed = AccessTools.FieldRefAccess<Destructible, bool>("m_destroyed");

        private static void Prefix(Destructible __instance, out bool __state) => __state = EpicMmo_Work.Standing(__instance, __instance.m_health) && !Destroyed(__instance);

        private static void Postfix(Destructible __instance, HitData hit, bool __state)
        {
            if (__state && Destroyed(__instance) && EpicMmo_Work.Worker(hit, __instance.m_minToolTier) is Humanoid h) EpicMmo.Worked(h, __instance, EpicMmo.Work.Destructible);
        }
    }
}
