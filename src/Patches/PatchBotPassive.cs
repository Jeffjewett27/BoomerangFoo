using System.Collections.Generic;
using HarmonyLib;
using Pathfinding;
using UnityEngine;

namespace BoomerangFoo.Patches
{
    // "Passive" bot difficulty (below Easy): bots just wander around like decoys.
    // When only passive bots are left, PassiveEndgame ends the round.
    // The game's botDifficulty is left at easy; this flag overrides the AI's decisions.
    public static class BotPassive
    {
        public static bool Enabled = false;

        public static void SyncSlider(UIMenuLobby lobby)
        {
            int index = Enabled ? 0 : (int)Singleton<SettingsManager>.Instance.botDifficulty + 1;
            lobby.botDifficultySlider.SetValue(index, sendCallback: false);
        }
    }

    // Bots start in Wandering (PlayerAI.Init); never let them leave it.
    // The game can still drop a bot into Idle by itself (MoveOnPath: path ending over a hazard while on a
    // moving floor), and Idle is only left through this method, so send those back to Wandering.
    [HarmonyPatch(typeof(PlayerAI), "ConsiderChangingState")]
    class PlayerAIConsiderChangingStatePatch
    {
        static bool Prefix(PlayerAI __instance)
        {
            if (!PassiveEndgame.IsRestricted(__instance)) return true;
            PassiveEndgame.LeaveIdle(__instance);
            return false;
        }
    }

    // No attacking, throwing, blocking or dashing at targets
    [HarmonyPatch(typeof(PlayerAI), "TakeAction")]
    class PlayerAITakeActionPatch
    {
        static bool Prefix(PlayerAI __instance) => !PassiveEndgame.IsRestricted(__instance);
    }

    [HarmonyPatch(typeof(PlayerAI), "Attack")]
    class PlayerAIAttackPatch
    {
        static bool Prefix(PlayerAI __instance) => !PassiveEndgame.IsRestricted(__instance);
    }

    [HarmonyPatch(typeof(PlayerAI), "Throw")]
    class PlayerAIThrowPatch
    {
        static bool Prefix(PlayerAI __instance) => !PassiveEndgame.IsRestricted(__instance);
    }

    [HarmonyPatch(typeof(PlayerAI), "Block")]
    class PlayerAIBlockPatch
    {
        static bool Prefix(PlayerAI __instance) => !PassiveEndgame.IsRestricted(__instance);
    }

    // Endgame: if every living player is a passive bot the round would never end.
    //   1. Self-destruct: each bot finds the nearest reachable exit on the nav graph (an edge node next to a
    //      pit/hazard or out of bounds, not a wall; see NavEscapeFinder), paths to it with the game's
    //      pathfinding and walks off (edge protection never applies to bots).
    //   2. Blood lust, if anyone is still standing after SuicideSeconds: one bot is picked as the hunter (normal
    //      AI, always attacking the nearest opponent); the rest path to it and stand there to be sacrificed.
    // Respawns: a dead player who will respawn (lives left) still counts, so a human waiting to respawn
    // blocks the endgame, and the hunter stays the hunter through its own respawns.
    // Golden Boomerang / King of the Hill end on score, not eliminations: the hunter just plays normally
    // (it can score) and the others keep wandering. Hide and Seek and the tutorial are left alone.
    static class PassiveEndgame
    {
        const float GraceSeconds = 1.5f;
        const float RepathSeconds = 0.5f;
        const float SuicideSeconds = 12f;
        const float RetargetSeconds = 2f;
        const float FinalApproachDistance = 1.5f;
        const float Overshoot = 3f;   // fallback targets: aim this far past the edge so bots commit
        static readonly System.Collections.Generic.Dictionary<PlayerAI, NavEscape> deathTargets = new();
        // Exits a bot already failed to get through (blocked after all); skipped when it looks again
        static readonly System.Collections.Generic.Dictionary<PlayerAI, System.Collections.Generic.HashSet<long>> failedExits = new();
        static readonly System.Collections.Generic.Dictionary<PlayerAI, float> nextRetarget = new();
        // Final approach state. The direction is locked so crossing the edge doesn't turn the bot around.
        // If it stalls (something unexpected in the way), the exit is marked failed and the next one is used.
        class Approach
        {
            public Vector2 dir;
            public NavEscape escape;
            public Vector2 lastPos;
            public float nextCheck;
        }
        const float StuckCheckSeconds = 0.5f;
        const float StuckDistance = 0.3f;
        static readonly System.Collections.Generic.Dictionary<PlayerAI, Approach> lockedDir = new();

        public static void LeaveIdle(PlayerAI ai)
        {
            var fsm = Traverse.Create(ai).Field("fsm");
            if (fsm.Property<AI.AIState>("State").Value == AI.AIState.Idle)
                fsm.Method("ChangeState", new[] { typeof(AI.AIState) }).GetValue(AI.AIState.Wandering);
        }
        static float onlyBotsSince = -1f;
        static int lastCheckFrame = -1;
        static bool active;
        static Player hunter;
        static readonly System.Collections.Generic.Dictionary<PlayerAI, float> nextRepath = new();

        public static bool Running => BotPassive.Enabled && active && Time.time - onlyBotsSince >= GraceSeconds;

        // Round ends by eliminations, so the others should be sacrificed
        static bool SacrificeMode => Singleton<SettingsManager>.Instance.matchType == SettingsManager.MatchType.DeathMatch;

        static bool Supported
        {
            get
            {
                var level = Singleton<LevelManager>.Instance.level;
                return Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.HideAndSeek
                    && (level == null || !level.isTutorialLevel);
            }
        }

        // Alive, or dead but will respawn (Lives setting; every death in Golden Boomerang / King of the Hill)
        static bool InPlay(Player p)
        {
            if (p.actorState != Actor.ActorState.Dead) return true;
            var settings = Singleton<SettingsManager>.Instance;
            if (settings.matchType == SettingsManager.MatchType.GoldenDisc || settings.matchType == SettingsManager.MatchType.KingOfTheHill) return true;
            return settings.PlayersHaveLives && p.numLivesLeft > 0;
        }

        // Score modes skip self-destruct (deaths just respawn); the hunter plays for the win right away
        static bool BloodlustPhase => !SacrificeMode || Time.time - onlyBotsSince >= GraceSeconds + SuicideSeconds;

        public static Player Hunter
        {
            get { Update(); return Running && BloodlustPhase ? hunter : null; }
        }

        public static bool SuicidePhase
        {
            get { Update(); return Running && SacrificeMode && !BloodlustPhase; }
        }

        public static bool SacrificeModeActive => SacrificeMode;

        public static Player GetPlayer(PlayerAI ai) => Traverse.Create(ai).Field<Player>("player").Value;

        // Passive restrictions apply to everyone except the hunter
        public static bool IsRestricted(PlayerAI ai)
        {
            if (!BotPassive.Enabled) return false;
            Player h = Hunter;
            return h == null || GetPlayer(ai) != h;
        }

        public static void Tick(PlayerAI ai)
        {
            if (SuicidePhase)
            {
                SuicideTick(ai);
                return;
            }
            Player h = Hunter;
            if (h == null) return;
            Player player = GetPlayer(ai);
            if (player == null || player.actorState != Actor.ActorState.Alive) return;

            var fsm = Traverse.Create(ai).Field("fsm");
            var state = fsm.Property<AI.AIState>("State").Value;

            if (!SacrificeMode) return;   // score modes: the hunter's normal AI plays for the win
            if (player == h)
            {
                // Blood lust: never idle, always hunting the nearest opponent
                if (state == AI.AIState.Wandering || state == AI.AIState.Idle || state == AI.AIState.Diverting)
                {
                    Player victim = NearestOpponent(h);
                    if (victim == null) return;
                    ai.targetObject = victim.gameObject;
                    ai.victimTarget = victim;
                    fsm.Method("ChangeState", new[] { typeof(AI.AIState) }).GetValue(AI.AIState.Attacking);
                }
                return;
            }

            // Sacrifice: walk to the hunter (wait while it is dead/respawning or falling)
            if (state != AI.AIState.Wandering || h.actorState != Actor.ActorState.Alive) return;
            ai.targetPosition = h.transform.position;
            if (!nextRepath.TryGetValue(ai, out float next) || Time.time >= next)
            {
                nextRepath[ai] = Time.time + RepathSeconds;
                ai.CreatePath();
            }
        }

        static void SuicideTick(PlayerAI ai)
        {
            Player player = GetPlayer(ai);
            if (player == null || player.actorState != Actor.ActorState.Alive)
            {
                lockedDir.Remove(ai);
                return;
            }
            LeaveIdle(ai);
            var t = Traverse.Create(ai);
            if (t.Field("fsm").Property<AI.AIState>("State").Value != AI.AIState.Wandering) return;

            if (lockedDir.TryGetValue(ai, out Approach ap))
            {
                Vector2 here = player.transform.position;
                if (Time.time >= ap.nextCheck)
                {
                    bool stuck = (here - ap.lastPos).magnitude < StuckDistance;
                    ap.lastPos = here;
                    ap.nextCheck = Time.time + StuckCheckSeconds;
                    if (stuck)
                    {
                        // blocked after all: skip this exit and path to the next one
                        if (!failedExits.TryGetValue(ai, out var failed)) failedExits[ai] = failed = new();
                        failed.Add(ap.escape.Key);
                        lockedDir.Remove(ai);
                        nextRetarget.Remove(ai);
                        return;
                    }
                }
                Walk(ai, t, player, ap.dir);
                return;
            }

            var escape = DeathTarget(ai, player);
            if (escape == null) return;   // nowhere deadly to go; blood lust takes over later
            Vector2 pos = player.transform.position;
            Vector2 edge = escape.Edge;
            ai.targetPosition = edge;

            // Path to the exit node; repath as needed (a moving floor carries the exit along)
            if ((edge - pos).magnitude > FinalApproachDistance)
            {
                if (!nextRepath.TryGetValue(ai, out float next) || Time.time >= next || ai.reachedEndOfPath)
                {
                    nextRepath[ai] = Time.time + RepathSeconds;
                    ai.CreatePath();
                }
                return;
            }

            // At the exit: walk off the edge toward the deadly cell and keep going
            Vector2 toDead = escape.Dead - pos;
            Vector2 dir = toDead.sqrMagnitude > 0.0001f ? toDead.normalized : (Vector2)player.transform.up;
            lockedDir[ai] = new Approach { dir = dir, escape = escape, lastPos = pos, nextCheck = Time.time + StuckCheckSeconds };
            Walk(ai, t, player, dir);
        }

        static void Walk(PlayerAI ai, Traverse t, Player player, Vector2 dir)
        {
            t.Field<Vector2>("moveDir").Value = dir;
            var input = t.Field<PlayerInput>("playerInput").Value;
            if (input != null) input.inputMove = dir;
            player.inputMove = dir;
        }

        static NavEscape DeathTarget(PlayerAI ai, Player player)
        {
            if (deathTargets.TryGetValue(ai, out var cached) && nextRetarget.TryGetValue(ai, out float next) && Time.time < next)
                return cached;
            // Moving floors change what is nearest, so look again every few seconds
            Vector2 pos = player.transform.position;
            failedExits.TryGetValue(ai, out var failed);
            NavEscape found = null;
            try { found = NavEscapeFinder.Find(pos, failed); }
            catch (System.Exception e) { BoomerangFoo.Logger.LogWarning("Nav escape search failed: " + e.Message); }
            if (found == null)
            {
                // No usable graph: fall back to the nearest deadly point in a straight line
                Vector2? pt = FindDeathPoint(pos);
                if (pt != null) found = new NavEscape { EdgeLocal = pt.Value, DeadLocal = pt.Value, Key = -1 };
            }
            deathTargets[ai] = found;
            nextRetarget[ai] = Time.time + RetargetSeconds;
            return found;
        }

        // Nearest point (expanding rings) that is over a pit/hazard or outside the level boundary
        static Vector2? FindDeathPoint(Vector2 from)
        {
            var lm = Singleton<LevelManager>.Instance;
            float maxR = 40f;
            if (lm.levelBoundary != null) maxR = lm.levelBoundary.bounds.size.magnitude;
            const int Angles = 24;
            for (float r = 1.5f; r <= maxR; r += 1f)
            {
                for (int i = 0; i < Angles; i++)
                {
                    float a = i * Mathf.PI * 2f / Angles;
                    Vector2 pt = from + r * new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    if (!lm.IsInBounds(pt) || lm.IsPointOnHazard(pt))
                        return pt + (pt - from).normalized * Overshoot;
                }
            }
            return null;
        }

        // Wandering destination during self-destruct
        public static bool TryGetDeathTarget(PlayerAI ai, out Vector2 target)
        {
            target = default;
            if (!SuicidePhase) return false;
            Player player = GetPlayer(ai);
            if (player == null) return false;
            var found = DeathTarget(ai, player);
            if (found == null) return false;
            target = found.Edge;
            return true;
        }

        static Player NearestOpponent(Player self)
        {
            Player best = null;
            float bestDist = float.MaxValue;
            foreach (var p in Singleton<GameManager>.Instance.players)
            {
                if (p == null || p == self || p.actorState != Actor.ActorState.Alive) continue;
                if (!Singleton<GameManager>.Instance.AreOpponents(self, p)) continue;
                float d = (p.transform.position - self.transform.position).sqrMagnitude;
                if (d < bestDist) { bestDist = d; best = p; }
            }
            return best;
        }

        // Evaluated once per frame: are all living players bots? Picks (or re-picks) the hunter.
        static void Update()
        {
            if (lastCheckFrame == Time.frameCount) return;
            lastCheckFrame = Time.frameCount;

            var inPlay = new System.Collections.Generic.List<Player>();
            bool onlyBots = BotPassive.Enabled && Singleton<GameManager>.Instance.gameState == GameManager.GameState.Playing && Supported;
            if (onlyBots)
            {
                foreach (var p in Singleton<GameManager>.Instance.players)
                {
                    if (p == null || !p.gameObject.activeSelf || !InPlay(p)) continue;
                    if (p.playerType != PlayerType.Bot) { onlyBots = false; break; }
                    inPlay.Add(p);
                }
            }
            onlyBots &= inPlay.Count > 0;

            if (onlyBots && !active) onlyBotsSince = Time.time;
            active = onlyBots;
            if (!active)
            {
                hunter = null;
                nextRepath.Clear();
                deathTargets.Clear();
                failedExits.Clear();
                lockedDir.Clear();
                nextRetarget.Clear();
                return;
            }
            // Keep the hunter while it is in play (including while it respawns); otherwise pick a living bot
            if (hunter == null || !inPlay.Contains(hunter))
            {
                hunter = null;
                var living = inPlay.FindAll(p => p.actorState == Actor.ActorState.Alive);
                if (living.Count == 0) return;
                hunter = living[Random.Range(0, living.Count)];
                BoomerangFoo.Logger.LogDebug($"Passive endgame: player {hunter.playerID} is the hunter");
            }
        }
    }

    [HarmonyPatch(typeof(PlayerAI), "UpdateBehaviour")]
    class PlayerAIPassiveEndgamePatch
    {
        static void Postfix(PlayerAI __instance) => PassiveEndgame.Tick(__instance);
    }

    // Wandering picks a new random destination whenever it reaches the end of its path; sacrificed bots
    // keep heading to the hunter instead.
    [HarmonyPatch(typeof(AI), "SetRandomTargetPos")]
    class AISetRandomTargetPosPassivePatch
    {
        static bool Prefix(AI __instance)
        {
            if (__instance is not PlayerAI ai) return true;
            if (PassiveEndgame.TryGetDeathTarget(ai, out Vector2 death))
            {
                ai.targetPosition = death;
                return false;
            }
            Player h = PassiveEndgame.Hunter;
            if (h == null || PassiveEndgame.GetPlayer(ai) == h || !PassiveEndgame.SacrificeModeActive) return true;
            ai.targetPosition = h.transform.position;
            return false;
        }
    }

    // A way off the level: a walkable nav node on the edge of the traversable area, and the deadly point
    // (pit/hazard or out of bounds) right past it. Stored in the graph's own space, so on a moving floor it
    // follows the floor.
    public class NavEscape
    {
        public MovingFloor Floor;      // null for the main level graph
        public Vector3 EdgeLocal;
        public Vector3 DeadLocal;
        public long Key;               // identifies the edge node, to skip it after a failed attempt

        public Vector2 Edge => ToWorld(EdgeLocal);
        public Vector2 Dead => ToWorld(DeadLocal);

        Vector2 ToWorld(Vector3 p) => Floor != null ? (Vector2)Floor.GetTransformPoint(p) : (Vector2)p;
    }

    // Uses the level's grid nav graphs to find the nearest (by walking distance) way off the level.
    // Breadth-first over the walkable nodes connected to the bot, so anything returned is reachable.
    // A node is an exit when one of its missing neighbours leads, within a few cells and with no obstacle
    // in between, to a pit/hazard or out of bounds. Edges that are walls (obstacles) are not exits.
    public static class NavEscapeFinder
    {
        const int MaxNodes = 40000;
        const int ProbeCells = 4;          // grid graphs erode a margin around unwalkable areas; look past it
        const float ObstacleProbeRadius = 0.3f;

        static int obstacleMask = -1;

        public static NavEscape Find(Vector2 worldPos, HashSet<long> skip)
        {
            var lm = Singleton<LevelManager>.Instance;
            var astar = AstarPath.active;
            if (lm == null || lm.level == null || astar == null || astar.data == null || astar.data.graphs == null) return null;
            if (obstacleMask == -1) obstacleMask = 1 << LayerMask.NameToLayer("Obstacle");

            // The graph the bot is on (main level, or the moving floor it stands on)
            GraphMask mask = lm.GetBestGraphForTarget(worldPos, worldPos);
            GridGraph graph = null;
            foreach (var g in astar.data.graphs)
            {
                if (g is GridGraph gg && GraphMask.FromGraph(g) == mask) { graph = gg; break; }
            }
            if (graph == null || graph.nodes == null) return null;

            MovingFloor floor = null;
            if (graph.graphIndex != 0)
            {
                foreach (var mf in lm.level.allMovingFloors)
                {
                    if (mf != null && mf.graphMask == mask) { floor = mf; break; }
                }
                if (floor == null) return null;
            }

            Vector3 local = floor != null ? floor.GetInverseTransformPoint(worldPos) : (Vector3)worldPos;
            var start = graph.GetNearest(local, NNConstraint.Default).node as GridNodeBase;
            if (start == null) return null;

            var visited = new bool[graph.nodes.Length];
            var queue = new Queue<GridNodeBase>();
            queue.Enqueue(start);
            visited[start.NodeInGridIndex] = true;
            int count = 0;

            while (queue.Count > 0 && count++ < MaxNodes)
            {
                var node = queue.Dequeue();

                if (!node.HasConnectionsToAllEightNeighbours)
                {
                    long key = ((long)graph.graphIndex << 32) | (uint)node.NodeInGridIndex;
                    if (skip == null || !skip.Contains(key))
                    {
                        var exit = ExitFrom(graph, floor, node, key, lm);
                        if (exit != null) return exit;
                    }
                }

                for (int dir = 0; dir < 8; dir++)
                {
                    var nb = node.GetNeighbourAlongDirection(dir);
                    if (nb == null || !nb.Walkable || visited[nb.NodeInGridIndex]) continue;
                    visited[nb.NodeInGridIndex] = true;
                    queue.Enqueue(nb);
                }
            }
            return null;
        }

        static NavEscape ExitFrom(GridGraph graph, MovingFloor floor, GridNodeBase node, long key, LevelManager lm)
        {
            int x = node.XCoordinateInGrid;
            int z = node.ZCoordinateInGrid;
            // cardinal directions only: a clean, perpendicular walk off the edge
            for (int dir = 0; dir < 4; dir++)
            {
                if (node.HasConnectionInDirection(dir)) continue;
                int dx = GridGraph.neighbourXOffsets[dir];
                int dz = GridGraph.neighbourZOffsets[dir];
                for (int step = 1; step <= ProbeCells; step++)
                {
                    Vector3 cellLocal = (Vector3)graph.GraphPointToWorld(x + dx * step, z + dz * step, 0f);
                    Vector2 cellWorld = floor != null ? (Vector2)floor.GetTransformPoint(cellLocal) : (Vector2)cellLocal;
                    if (Physics2D.OverlapCircle(cellWorld, ObstacleProbeRadius, obstacleMask) != null) break;   // wall
                    if (!lm.IsInBounds(cellWorld) || lm.IsPointOnHazard(cellWorld))
                    {
                        return new NavEscape
                        {
                            Floor = floor,
                            EdgeLocal = (Vector3)node.position,
                            DeadLocal = cellLocal,
                            Key = key,
                        };
                    }
                }
            }
            return null;
        }
    }
}
