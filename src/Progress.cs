using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>Things one player obtains and both get: keys, skills, modules, maps, upgrades. XP is each player's own.</summary>
    public static class Progress
    {
        public enum Kind : byte { DungeonKey, BossKey, Currency, Module, Skill, UniqueKey, Map, StatPickup }

        public static void Send(Kind kind, int id, int value)
        {
            string item = Items.Current;
            if (!Coop.Sharing || Items.Followed(item)) return; // whoever took it tells everybody
            Announce("Conseguiste", kind, id, value);
            Coop.Instance.Send(true, Msg.Progress, w =>
            {
                w.Write((byte)kind);
                w.Write((short)id);
                w.Write((short)value);
                w.Write(item);
            });
        }

        private static void Announce(string who, Kind kind, int id, int value)
        {
            if (value > 0) Menu.Notify(who + ": " + NameOf(kind, id)); // spending a key is no news
        }

        /// <summary>The item's name in the game's language.</summary>
        private static string NameOf(Kind kind, int id)
        {
            switch (kind)
            {
                case Kind.DungeonKey: return "llave de la mazmorra";
                case Kind.BossKey: return "llave del jefe";
                case Kind.Currency: return (Currency)id == Currency.Scarab ? "escarabajo" : Localized("Other", "LoreTablet");
                case Kind.Module: return Localized("Module", (Modules)id);
                case Kind.Skill: return Localized("Skill", (Skill)id);
                case Kind.UniqueKey: return Localized("KeyUnique", (KeyUse)id);
                case Kind.StatPickup: return Localized("Stats", (Stats)id);
                default: return Localized("Other", "MapFragment");
            }
        }

        private static string Localized(string category, object item)
        {
            string text = Loc.Get("Inventory/" + category + "/" + item);
            return string.IsNullOrEmpty(text) ? item.ToString() : text;
        }

        // Upgrades that only come from items, whose names end like "Hp7"
        private static readonly Stats[] found = { Stats.Hp, Stats.Energy, Stats.BulletNumber };
        private static readonly Regex foundName = new Regex(@"^[A-Za-z]+\d?(Hp|Energy|BulletNumber)\d+$");
        private static float nextCount;

        public static void Tick()
        {
            if (Time.unscaledTime < nextCount || !GameManager.InGame) return;
            nextCount = Time.unscaledTime + 1f;
            CountFound();
        }

        /// <summary>One level per item taken, whatever went wrong before: hearts, energy and bullets cannot drift apart.</summary>
        private static void CountFound()
        {
            var names = WorldState.State.Where(p => p.Value).Select(p => foundName.Match(p.Key)).Where(m => m.Success)
                .Select(m => m.Groups[1].Value).ToList();
            foreach (Stats id in found)
            {
                int level = Math.Min(names.Count(n => n == id.ToString()), PlayerData.GetStatsData(id).LevelMax);
                if (PlayerState.StatsLevel[id] == level) continue;
                PlayerState.StatsLevel[id] = level;
                Player.Instance.UpdateStats();
                SaveManager.SaveSlot();
            }
        }

        public static void Receive(BinaryReader r)
        {
            var kind = (Kind)r.ReadByte();
            int id = r.ReadInt16(), value = r.ReadInt16();
            string item = r.ReadString();
            if (!Items.CollectedHere(item) || Items.Followed(item)) Announce(Coop.Sender.Name + " consiguió", kind, id, value);
            if (!Items.FirstNews(item, value)) return; // its own scene gives (or gave) the reward
            switch (kind)
            {
                case Kind.DungeonKey:
                    PlayerState.DungeonKeys[id] = Math.Max(0, PlayerState.DungeonKeys[id] + value);
                    Private.Raise(typeof(PlayerState), "KeysChanged");
                    SaveManager.SaveSlot();
                    break;
                case Kind.BossKey:
                    PlayerState.DungeonBossKeys[id] = Math.Max(0, PlayerState.DungeonBossKeys[id] + value);
                    Private.Raise(typeof(PlayerState), "KeysChanged");
                    SaveManager.SaveSlot();
                    break;
                case Kind.Currency: PlayerState.SetCurrency((Currency)id, value); break;
                case Kind.Module: PlayerState.SetModule((Modules)id, value != 0); break;
                case Kind.UniqueKey: PlayerState.SetUniqueKey((KeyUse)id, value != 0); break;
                case Kind.Map: PlayerState.SetMap((MapRegion)id, (MapRegionState)value); break;
                case Kind.Skill:
                    PlayerState.SetSkill((Skill)id, value != 0);
                    Player.Instance.UpdateStats();
                    Private.Raise(typeof(SkillPickup), "SkillAquired", (Skill)id);
                    break;
                case Kind.StatPickup:
                    PlayerState.SetStatsLevel((Stats)id, value);
                    Player.Instance.UpdateStats((Stats)id == Stats.Hp);
                    CountFound();
                    Private.Raise(typeof(StatsPickup), "PowerCollected");
                    break;
            }
        }
    }
}
