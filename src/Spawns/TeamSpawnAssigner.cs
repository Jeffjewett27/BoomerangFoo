using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BoomerangFoo.Spawns
{
    // General team spawn assignment for any number of teams and players.
    //
    // Two teams on a level with >= 6 designed spawns: semi-supervised maximum-margin clustering (alternating
    // optimization), seeded with the vanilla sides. Points are partitioned into two linearly separated regions,
    // sized to the teams:
    //   1. Initial labels: for exactly 2 teams on a level with >= 6 designed spawns, the vanilla sides
    //      {0,1,4} and {2,3,5} (the first entries of the game's team tables). Otherwise N spread-out seed
    //      points (farthest-point) and every spawn labelled by its nearest seed.
    //   2. Train one linear SVM per team on the labelled points (Pegasos, hinge loss, 2D normalized coords).
    //   3. Assign: each team gets exactly as many spawns as it has players, choosing the global assignment
    //      that maximizes the SVM decision values (Hungarian algorithm on team "slots" x spawn points).
    //   4. Retrain on the new labels and repeat until the labels stop changing.
    // Otherwise (3+ teams, or 2 teams without designed sides): radial sectors. Points are sorted by angle around
    // their centroid and each team gets one contiguous arc sized to the team, so every boundary is a ray from
    // the centre and no team can be sandwiched between others. All arc start positions and team orders are
    // tried; the arrangement with the largest gap (minimum distance between points of different teams) wins.
    // Team order is shuffled every round, so which team gets which side is random (like vanilla's num3).
    // Within a team, players are shuffled onto the team's points.
    public static class TeamSpawnAssigner
    {
        const int MaxIterations = 10;
        const int Epochs = 200;
        const float Lambda = 0.01f;
        const int MaxPermutedTeams = 6;   // try every team order up to 6 teams (720 orders)

        // Returns player -> spawn position, or null if there is nothing to do.
        public static Dictionary<Player, Vector2> Assign(List<Player> players, List<Vector2> points, List<Vector2> designed)
        {
            if (players.Count == 0 || points.Count == 0) return null;

            // teams present, shuffled
            var teams = players.Select(p => p.team).Distinct().ToList();
            Shuffle(teams);
            int k = teams.Count;
            var members = teams.Select(t => players.Where(p => p.team == t).ToList()).ToList();

            // points may be fewer than players on levels without extra spawn data: reuse them cyclically
            var cols = new List<Vector2>(points);
            while (cols.Count < players.Count) cols.Add(points[cols.Count % points.Count]);
            int n = cols.Count;

            // normalize coordinates for the SVM
            Vector2 center = Vector2.zero;
            foreach (var p in cols) center += p;
            center /= n;
            float scale = 0f;
            foreach (var p in cols) scale = Mathf.Max(scale, (p - center).magnitude);
            if (scale < 0.001f) scale = 1f;
            var X = cols.Select(p => (p - center) / scale).ToArray();

            var capacity = members.Select(m => m.Count).ToArray();
            bool seeded = k == 2 && designed.Count >= 6;
            int[] assignment = seeded
                ? Cluster(X, InitialLabels(cols, designed, k, true), k, capacity)
                : RadialAssign(cols, center, capacity);

            var result = new Dictionary<Player, Vector2>();
            for (int c = 0; c < k; c++)
            {
                var teamPoints = new List<Vector2>();
                for (int i = 0; i < n; i++) if (assignment[i] == c) teamPoints.Add(cols[i]);
                var team = new List<Player>(members[c]);
                Shuffle(team);
                for (int j = 0; j < team.Count && j < teamPoints.Count; j++) result[team[j]] = teamPoints[j];
            }
            return result;
        }

        // Alternate: train linear max-margin separators on the labels, reassign under team-size constraints.
        static int[] Cluster(Vector2[] X, int[] labels, int k, int[] capacity)
        {
            int[] assignment = labels;
            for (int iter = 0; iter < MaxIterations; iter++)
            {
                var models = new Vector3[k];   // (w.x, w.y, b)
                for (int c = 0; c < k; c++) models[c] = TrainOneVsRest(X, labels, c);
                assignment = CapacityAssign(X, models, capacity);
                bool changed = false;
                for (int i = 0; i < X.Length; i++)
                    if (assignment[i] != labels[i]) { labels[i] = assignment[i]; changed = true; }
                if (!changed) break;
            }
            return assignment;
        }

        // Contiguous angular arcs around `center`, one per team. Spare points (more spawns than players) form one
        // unused arc. Tries every start index and team order (ties keep the shuffled order -> random sides).
        static int[] RadialAssign(List<Vector2> cols, Vector2 center, int[] capacity)
        {
            int n = cols.Count, k = capacity.Length;
            var order = Enumerable.Range(0, n)
                .OrderBy(i => Mathf.Atan2(cols[i].y - center.y, cols[i].x - center.x)).ToArray();

            var teamOrders = k <= MaxPermutedTeams
                ? Permutations(Enumerable.Range(0, k).ToList())
                : new List<List<int>> { Enumerable.Range(0, k).ToList() };

            int[] best = null;
            float bestGap = float.MinValue;
            var a = new int[n];
            foreach (var perm in teamOrders)
                for (int start = 0; start < n; start++)
                {
                    for (int i = 0; i < n; i++) a[i] = -1;
                    int pos = start;
                    foreach (int team in perm)
                        for (int j = 0; j < capacity[team]; j++, pos++) a[order[pos % n]] = team;
                    float gap = Gap(cols, a);
                    if (gap > bestGap) { bestGap = gap; best = (int[])a.Clone(); }
                }
            return best;
        }

        static List<List<int>> Permutations(List<int> items)
        {
            var result = new List<List<int>>();
            if (items.Count <= 1) { result.Add(new List<int>(items)); return result; }
            for (int i = 0; i < items.Count; i++)
            {
                var rest = new List<int>(items);
                rest.RemoveAt(i);
                foreach (var p in Permutations(rest)) { p.Insert(0, items[i]); result.Add(p); }
            }
            return result;
        }

        // Separation of a partition: smallest distance between two used points of different teams.
        static float Gap(List<Vector2> cols, int[] a)
        {
            float gap = float.MaxValue;
            for (int i = 0; i < cols.Count; i++)
                for (int j = i + 1; j < cols.Count; j++)
                    if (a[i] >= 0 && a[j] >= 0 && a[i] != a[j]) gap = Mathf.Min(gap, (cols[i] - cols[j]).magnitude);
            return gap;
        }

        // Label -1 = unlabelled (ignored in training).
        static int[] InitialLabels(List<Vector2> cols, List<Vector2> designed, int k, bool seeded)
        {
            int n = cols.Count;
            var labels = Enumerable.Repeat(-1, n).ToArray();

            if (seeded)
            {
                int[][] sides = { new[] { 0, 1, 4 }, new[] { 2, 3, 5 } };
                for (int c = 0; c < 2; c++)
                    foreach (int d in sides[c])
                    {
                        int idx = cols.FindIndex(p => (p - designed[d]).sqrMagnitude < 0.0001f);
                        if (idx >= 0) labels[idx] = c;
                    }
                // label the rest by nearest seed centroid so every point has a starting label
                var cents = new Vector2[2];
                for (int c = 0; c < 2; c++) cents[c] = sides[c].Aggregate(Vector2.zero, (a, d) => a + designed[d]) / 3f;
                for (int i = 0; i < n; i++)
                    if (labels[i] < 0) labels[i] = (cols[i] - cents[0]).sqrMagnitude <= (cols[i] - cents[1]).sqrMagnitude ? 0 : 1;
                return labels;
            }

            // farthest-point seeds from a random start
            var seeds = new List<Vector2> { cols[UnityEngine.Random.Range(0, n)] };
            while (seeds.Count < k)
            {
                int best = 0; float bestD = -1f;
                for (int i = 0; i < n; i++)
                {
                    float d = seeds.Min(s => (cols[i] - s).sqrMagnitude);
                    if (d > bestD) { bestD = d; best = i; }
                }
                seeds.Add(cols[best]);
            }
            for (int i = 0; i < n; i++)
            {
                int best = 0; float bestD = float.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    float d = (cols[i] - seeds[c]).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = c; }
                }
                labels[i] = best;
            }
            return labels;
        }

        // Pegasos linear SVM, class c vs rest. Deterministic sample order for stable results.
        static Vector3 TrainOneVsRest(Vector2[] X, int[] labels, int c)
        {
            Vector2 w = Vector2.zero;
            float b = 0f;
            int t = 0;
            for (int epoch = 0; epoch < Epochs; epoch++)
                for (int i = 0; i < X.Length; i++)
                {
                    if (labels[i] < 0) continue;
                    t++;
                    float eta = 1f / (Lambda * t);
                    float y = labels[i] == c ? 1f : -1f;
                    float margin = y * (Vector2.Dot(w, X[i]) + b);
                    w *= 1f - eta * Lambda;
                    if (margin < 1f)
                    {
                        w += eta * y * X[i];
                        b += eta * y * 0.1f;   // smaller step for the (unregularized) bias
                    }
                }
            return new Vector3(w.x, w.y, b);
        }

        // Each team c gets capacity[c] points; maximize total decision value via Hungarian (min cost).
        static int[] CapacityAssign(Vector2[] X, Vector3[] models, int[] capacity)
        {
            int n = X.Length;
            var slotTeam = new List<int>();
            for (int c = 0; c < capacity.Length; c++)
                for (int j = 0; j < capacity[c]; j++) slotTeam.Add(c);
            int m = slotTeam.Count;   // m <= n

            var cost = new float[m, n];
            for (int s = 0; s < m; s++)
            {
                var md = models[slotTeam[s]];
                for (int i = 0; i < n; i++) cost[s, i] = -(md.x * X[i].x + md.y * X[i].y + md.z);
            }
            int[] slotToPoint = Hungarian(cost, m, n);

            var result = Enumerable.Repeat(-1, n).ToArray();
            for (int s = 0; s < m; s++) if (slotToPoint[s] >= 0) result[slotToPoint[s]] = slotTeam[s];
            return result;
        }

        // Rectangular Hungarian (rows <= cols), returns column for each row.
        static int[] Hungarian(float[,] a, int rows, int cols)
        {
            var u = new double[rows + 1];
            var v = new double[cols + 1];
            var p = new int[cols + 1];
            var way = new int[cols + 1];
            for (int i = 1; i <= rows; i++)
            {
                p[0] = i;
                int j0 = 0;
                var minv = Enumerable.Repeat(double.MaxValue, cols + 1).ToArray();
                var used = new bool[cols + 1];
                do
                {
                    used[j0] = true;
                    int i0 = p[j0], j1 = 0;
                    double delta = double.MaxValue;
                    for (int j = 1; j <= cols; j++)
                    {
                        if (used[j]) continue;
                        double cur = a[i0 - 1, j - 1] - u[i0] - v[j];
                        if (cur < minv[j]) { minv[j] = cur; way[j] = j0; }
                        if (minv[j] < delta) { delta = minv[j]; j1 = j; }
                    }
                    for (int j = 0; j <= cols; j++)
                    {
                        if (used[j]) { u[p[j]] += delta; v[j] -= delta; }
                        else minv[j] -= delta;
                    }
                    j0 = j1;
                } while (p[j0] != 0);
                do
                {
                    int j1 = way[j0];
                    p[j0] = p[j1];
                    j0 = j1;
                } while (j0 != 0);
            }
            var ans = Enumerable.Repeat(-1, rows).ToArray();
            for (int j = 1; j <= cols; j++) if (p[j] > 0) ans[p[j] - 1] = j - 1;
            return ans;
        }

        static void Shuffle<T>(List<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                var t = list[i]; list[i] = list[j]; list[j] = t;
            }
        }
    }
}
