using System;
using System.Collections.Generic;
using System.Linq;
using BoomerangFoo.Spawns;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFoo.Patches
{
    // Adds pre-sampled extra spawn points (level_spawns.json) when a level has fewer spawns than players.
    // Runs before Level.Init shuffles the list, and only adds as many as needed, so <= 6 player matches
    // (including respawns with lives) keep the vanilla spawn set. Points on moving floors are parented to
    // the floor, like the designed spawn transforms. Levels without data fall back to the duplicate failsafe
    // in LevelShuffleSpawnPointsPatch.
    [HarmonyPatch(typeof(Level), nameof(Level.Init))]
    class LevelInitSpawnsPatch
    {
        public const string SpawnPrefix = "BFoo_Spawn_";

        static void Prefix(Level __instance)
        {
            try { AddSpawns(__instance); }
            catch (Exception e) { BoomerangFoo.Logger.LogError("Adding level spawns failed: " + e); }
        }

        static void AddSpawns(Level level)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || level.playerSpawnPoints == null) return;
            var spawns = level.playerSpawnPoints;

            // count distinct spawns, and don't add twice if Init runs again on the same level instance
            // ordered: team mode relies on the designed spawns keeping indices 0-5
            var seen = new HashSet<Transform>();
            var distinct = new List<Transform>();
            int alreadyAdded = 0;
            float z = 0f;
            foreach (var t in spawns)
            {
                if (t == null || !seen.Add(t)) continue;
                distinct.Add(t);
                if (t.name.StartsWith(SpawnPrefix)) alreadyAdded++;
                z += t.position.z;
            }
            int needed = gm.players.Count - distinct.Count;
            if (needed <= 0) return;

            string sceneName = level.gameObject.scene.name;
            var data = LevelSpawnData.Get(sceneName);
            if (data == null || data.Count == 0)
            {
                BoomerangFoo.Logger.LogWarning($"No extra spawn data for {sceneName}; {gm.players.Count} players on {distinct.Count} spawns, duplicating");
                PadWithDuplicates(spawns, distinct, gm.players.Count);
                return;
            }
            z = distinct.Count > 0 ? z / distinct.Count : 0f;

            // spawns can be padded with duplicates by an earlier failsafe; keep only the distinct ones
            spawns.Clear();
            spawns.AddRange(distinct);

            int added = 0, attached = 0;
            for (int i = alreadyAdded; i < data.Count && added < needed; i++)
            {
                var p = data[i];
                var go = new GameObject(SpawnPrefix + i);
                Transform parent = p.HasParent ? LevelSpawnData.ResolveParent(level.gameObject.scene, p) : null;
                if (parent != null)
                {
                    go.transform.SetParent(parent, false);
                    go.transform.localPosition = new Vector3(p.Local[0], p.Local[1], p.Local[2]);
                    attached++;
                }
                else
                {
                    if (p.HasParent)
                        BoomerangFoo.Logger.LogWarning($"{sceneName}: moving floor '{p.Parent}' not found, using world position for spawn {i}");
                    // under the level so it is unloaded with the scene
                    go.transform.SetParent(level.transform, true);
                    go.transform.position = new Vector3(p.X, p.Y, z);
                }
                spawns.Add(go.transform);
                added++;
            }
            BoomerangFoo.Logger.LogDebug($"{sceneName}: added {added} spawn points ({attached} on moving floors) for {gm.players.Count} players");
            if (spawns.Count < gm.players.Count)
            {
                BoomerangFoo.Logger.LogWarning($"{sceneName}: only {spawns.Count} spawns for {gm.players.Count} players, duplicating");
                PadWithDuplicates(spawns, new List<Transform>(spawns), gm.players.Count);
            }
        }

        // Last resort so no code path indexes past the list (team mode never runs the ShuffleSpawnPoints failsafe).
        static void PadWithDuplicates(List<Transform> spawns, List<Transform> source, int count)
        {
            if (source.Count == 0) return;
            for (int i = 0; spawns.Count < count; i++) spawns.Add(source[i % source.Count]);
        }
    }

    // Team matches: vanilla PrepareRound uses fixed 6-entry tables per team (2 teams, <= 6 players).
    // Right after it places everyone (StartMovingObjects is only called there), re-place team players using
    // TeamSpawnAssigner over all spawn points, for any number of teams and players.
    [HarmonyPatch(typeof(LevelManager), nameof(LevelManager.StartMovingObjects))]
    class TeamSpawnAssignPatch
    {
        static void Prefix(LevelManager __instance)
        {
            try { Reassign(__instance.level); }
            catch (Exception e) { BoomerangFoo.Logger.LogError("Team spawn assignment failed: " + e); }
        }

        static int Rank(Transform t) =>
            int.TryParse(t.name.Substring(LevelInitSpawnsPatch.SpawnPrefix.Length), out int r) ? r : int.MaxValue;

        static void Reassign(Level level)
        {
            var settings = Singleton<SettingsManager>.Instance;
            var gm = Singleton<GameManager>.Instance;
            if (level == null || gm == null || !settings.teamMatch) return;

            var players = new List<Player>();
            foreach (var p in gm.players)
                if (p != null && p.gameObject.activeSelf) players.Add(p);   // tie breaker deactivates non-finalists
            if (players.Count == 0) return;

            // designed spawns + only the best extras needed for this player count (BFoo_Spawn_<rank>, best first)
            var seen = new HashSet<Transform>();
            var designed = new List<Vector2>();
            var extras = new List<Transform>();
            foreach (var t in level.playerSpawnPoints)
            {
                if (t == null || !seen.Add(t)) continue;
                if (t.name.StartsWith(LevelInitSpawnsPatch.SpawnPrefix)) extras.Add(t);
                else designed.Add(t.position);
            }
            extras.Sort((x, y) => Rank(x).CompareTo(Rank(y)));
            var points = new List<Vector2>(designed);
            for (int i = 0; i < extras.Count && points.Count < players.Count; i++) points.Add(extras[i].position);

            var result = TeamSpawnAssigner.Assign(players, points, designed);
            if (result == null) return;
            foreach (var kv in result)
            {
                var player = kv.Key;
                player.transform.position = new Vector3(kv.Value.x, kv.Value.y, Actor.zPos);
                player.GetComponent<InterpolatedTransform>().ForgetPreviousTransforms();
            }
            int teams = 0;
            foreach (var g in players.GroupBy(p => p.team)) teams++;
            BoomerangFoo.Logger.LogDebug($"Team spawns: {players.Count} players, {teams} teams, {points.Count} spawn points");
        }
    }
}
