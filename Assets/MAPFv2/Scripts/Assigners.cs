using System.Collections.Generic;

namespace MapfV2
{
    /// <summary>
    /// Non-learned goal assignment baselines (review: "Hungarian or greedy nearest-goal with
    /// the same path agents"). Costs are shortest-path distances in grid cells.
    /// Every method returns, for each robot row, the chosen task column or -1.
    /// </summary>
    public static class Assigners
    {
        public const float Unreachable = 1e6f;

        public static int[] Random(int nRobots, int nTasks, System.Random rng)
        {
            var cols = new List<int>();
            for (int j = 0; j < nTasks; j++) cols.Add(j);
            for (int i = cols.Count - 1; i > 0; i--) { int k = rng.Next(i + 1); (cols[i], cols[k]) = (cols[k], cols[i]); }
            var res = new int[nRobots];
            for (int i = 0; i < nRobots; i++) res[i] = i < cols.Count ? cols[i] : -1;
            return res;
        }

        /// <summary>Repeatedly takes the cheapest remaining (robot, task) pair.</summary>
        public static int[] Greedy(float[,] cost)
        {
            int n = cost.GetLength(0), m = cost.GetLength(1);
            var res = new int[n];
            var rowDone = new bool[n]; var colDone = new bool[m];
            for (int i = 0; i < n; i++) res[i] = -1;
            for (int k = 0; k < System.Math.Min(n, m); k++)
            {
                float best = float.MaxValue; int bi = -1, bj = -1;
                for (int i = 0; i < n; i++)
                {
                    if (rowDone[i]) continue;
                    for (int j = 0; j < m; j++)
                        if (!colDone[j] && cost[i, j] < best) { best = cost[i, j]; bi = i; bj = j; }
                }
                if (bi < 0) break;
                res[bi] = bj; rowDone[bi] = true; colDone[bj] = true;
            }
            return res;
        }

        /// <summary>Minimum-total-cost assignment (Hungarian / Kuhn-Munkres, rectangular).</summary>
        public static int[] Hungarian(float[,] cost)
        {
            int n = cost.GetLength(0), m = cost.GetLength(1);
            var res = new int[n];
            for (int i = 0; i < n; i++) res[i] = -1;
            if (n == 0 || m == 0) return res;
            if (n > m)
            {
                // transpose: assign each task to a robot
                var t = new float[m, n];
                for (int i = 0; i < n; i++) for (int j = 0; j < m; j++) t[j, i] = cost[i, j];
                var colToRow = Hungarian(t);
                for (int j = 0; j < m; j++) if (colToRow[j] >= 0) res[colToRow[j]] = j;
                return res;
            }
            // e-maxx formulation, 1-indexed, n <= m
            var u = new double[n + 1]; var v = new double[m + 1];
            var p = new int[m + 1]; var way = new int[m + 1];
            for (int i = 1; i <= n; i++)
            {
                p[0] = i; int j0 = 0;
                var minv = new double[m + 1]; var used = new bool[m + 1];
                for (int j = 0; j <= m; j++) minv[j] = double.MaxValue;
                do
                {
                    used[j0] = true; int i0 = p[j0], j1 = 0; double delta = double.MaxValue;
                    for (int j = 1; j <= m; j++)
                    {
                        if (used[j]) continue;
                        double cur = cost[i0 - 1, j - 1] - u[i0] - v[j];
                        if (cur < minv[j]) { minv[j] = cur; way[j] = j0; }
                        if (minv[j] < delta) { delta = minv[j]; j1 = j; }
                    }
                    for (int j = 0; j <= m; j++)
                        if (used[j]) { u[p[j]] += delta; v[j] -= delta; } else minv[j] -= delta;
                    j0 = j1;
                } while (p[j0] != 0);
                do { int j1 = way[j0]; p[j0] = p[j1]; j0 = j1; } while (j0 != 0);
            }
            for (int j = 1; j <= m; j++) if (p[j] > 0) res[p[j] - 1] = j - 1;
            return res;
        }

        public static float TotalCost(float[,] cost, int[] assignment)
        {
            float s = 0;
            for (int i = 0; i < assignment.Length; i++) if (assignment[i] >= 0) s += cost[i, assignment[i]];
            return s;
        }
    }
}
