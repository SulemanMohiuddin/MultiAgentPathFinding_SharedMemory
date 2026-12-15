using System.Collections.Generic;
using UnityEngine;

namespace MapfV2
{
    /// <summary>
    /// Grid abstraction of one arena. Cells are blocked (shelf / wall) or free. Robots move
    /// continuously with physics; the grid is used only for map generation, spawning,
    /// shortest-path distances (BFS) and the hand-coded intent / guidance waypoints.
    /// </summary>
    public class GridMap
    {
        public readonly int W, H;
        public readonly float Cell;
        /// <summary>Cells a robot centre cannot occupy (walls inflated by the robot radius). Used for planning.</summary>
        public readonly bool[,] Blocked;
        /// <summary>Cells that hold a wall. Used for drawing.</summary>
        public readonly bool[,] Raw;
        public readonly List<Vector2Int> Free = new List<Vector2Int>();
        readonly Dictionary<int, int[]> distCache = new Dictionary<int, int[]>();
        static readonly Vector2Int[] Dirs = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };

        public GridMap(bool[,] walls, float cell, float robotRadius = 0.35f)
        {
            Raw = walls; W = walls.GetLength(0); H = walls.GetLength(1); Cell = cell;
            // configuration-space inflation: with small cells a robot does not fit next to a wall
            int k = robotRadius > cell * 0.5f ? Mathf.CeilToInt((robotRadius - cell * 0.5f) / cell - 1e-4f) : 0;
            Blocked = new bool[W, H];
            for (int x = 0; x < W; x++)
                for (int y = 0; y < H; y++)
                {
                    if (!walls[x, y]) continue;
                    for (int dx = -k; dx <= k; dx++)
                        for (int dy = -k; dy <= k; dy++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx >= 0 && ny >= 0 && nx < W && ny < H) Blocked[nx, ny] = true;
                        }
                }
            if (k > 0) KeepLargestComponent(Blocked);
            for (int x = 0; x < W; x++)
                for (int y = 0; y < H; y++)
                    if (!Blocked[x, y]) Free.Add(new Vector2Int(x, y));
        }

        /// <summary>
        /// Fixed layout from text (written by Tools > MAPF v2 > Import Old Maps). First line "cell=&lt;metres&gt;",
        /// then one row per line from the top (largest y) down: '#' wall, '.' free.
        /// </summary>
        public static bool[,] Parse(string text, out float cell) => Parse(text, out cell, null);

        /// <summary>As Parse, also returning wall boxes ("box=cx,cz,sx,sz,yawDeg", arena-local metres) if present.</summary>
        public static bool[,] Parse(string text, out float cell, List<Vector4> boxes, List<float> yaws = null)
        {
            var lines = new List<string>();
            cell = 1.5f;
            foreach (var raw in text.Split('\n'))
            {
                var l = raw.Trim();
                if (l.Length == 0) continue;
                if (l.StartsWith("mover=")) continue; // moving blocks are read by the arena
                if (l.StartsWith("box="))
                {
                    var f = l.Substring(4).Split(',');
                    float P(int i) => float.Parse(f[i], System.Globalization.CultureInfo.InvariantCulture);
                    boxes?.Add(new Vector4(P(0), P(1), P(2), P(3)));
                    yaws?.Add(f.Length > 4 ? P(4) : 0f);
                    continue;
                }
                if (l.StartsWith("cell="))
                {
                    float.TryParse(l.Substring(5), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out cell);
                    continue;
                }
                lines.Add(l);
            }
            int h = lines.Count, w = lines[0].Length;
            var b = new bool[w, h];
            for (int r = 0; r < h; r++)
                for (int x = 0; x < w; x++)
                    b[x, h - 1 - r] = x >= lines[r].Length || lines[r][x] == '#';
            return b;
        }

        public bool InBounds(Vector2Int c) => c.x >= 0 && c.y >= 0 && c.x < W && c.y < H;
        public bool IsFree(Vector2Int c) => InBounds(c) && !Blocked[c.x, c.y];
        int Idx(Vector2Int c) => c.y * W + c.x;

        /// <summary>Arena-local position of a cell centre (grid centred on the arena origin).</summary>
        public Vector3 CellToLocal(Vector2Int c) =>
            new Vector3((c.x - (W - 1) * 0.5f) * Cell, 0f, (c.y - (H - 1) * 0.5f) * Cell);

        public Vector2Int LocalToCell(Vector3 p)
        {
            int x = Mathf.RoundToInt(p.x / Cell + (W - 1) * 0.5f);
            int y = Mathf.RoundToInt(p.z / Cell + (H - 1) * 0.5f);
            return new Vector2Int(Mathf.Clamp(x, 0, W - 1), Mathf.Clamp(y, 0, H - 1));
        }

        /// <summary>
        /// Planning cell for a robot at local position p: its own cell, or, when that cell is inside the
        /// robot-width margin around a wall (a robot scraping a wall on a fine grid), the nearest free cell.
        /// </summary>
        public Vector2Int PlanCell(Vector3 p)
        {
            var c = LocalToCell(p);
            if (IsFree(c)) return c;
            Vector2Int best = c; float bestD = float.MaxValue;
            for (int r = 1; r <= 6 && bestD == float.MaxValue; r++)
                for (int dx = -r; dx <= r; dx++)
                    for (int dy = -r; dy <= r; dy++)
                    {
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) != r) continue;
                        var n = new Vector2Int(c.x + dx, c.y + dy);
                        if (!IsFree(n)) continue;
                        float d = (CellToLocal(n) - p).sqrMagnitude;
                        if (d < bestD) { bestD = d; best = n; }
                    }
            return best;
        }

        /// <summary>True if the straight segment between two local points stays on free (inflated) cells.</summary>
        public bool LineFree(Vector3 a, Vector3 b)
        {
            float len = Vector3.Distance(a, b);
            int n = Mathf.Max(1, Mathf.CeilToInt(len / (Cell * 0.5f)));
            for (int i = 1; i <= n; i++)
                if (!IsFree(LocalToCell(Vector3.Lerp(a, b, i / (float)n)))) return false;
            return true;
        }

        /// <summary>
        /// Steering target: the farthest point along the shortest path, up to 'metres' ahead, that the robot at p
        /// can reach in a straight line without entering the wall margin (no corner cutting on narrow maps).
        /// </summary>
        public Vector3 LookAhead(Vector3 p, Vector2Int goal, float metres)
        {
            var c = PlanCell(p);
            var target = CellToLocal(c);
            int steps = Cells(metres);
            for (int i = 0; i < steps; i++)
            {
                var n = Step(c, goal);
                if (n == c) break;
                c = n;
                var q = CellToLocal(c);
                if (i > 0 && !LineFree(p, q)) break;
                target = q;
            }
            return c == goal && LineFree(p, CellToLocal(goal)) ? CellToLocal(goal) : target;
        }

        /// <summary>BFS distance (in cells) from every cell to the goal; -1 if unreachable. Cached.</summary>
        public int[] DistField(Vector2Int goal)
        {
            int key = Idx(goal);
            if (distCache.TryGetValue(key, out var d)) return d;
            if (distCache.Count > 512) distCache.Clear(); // bound memory on large fine grids
            d = new int[W * H];
            for (int i = 0; i < d.Length; i++) d[i] = -1;
            var q = new Queue<Vector2Int>();
            d[key] = 0; q.Enqueue(goal);
            while (q.Count > 0)
            {
                var c = q.Dequeue();
                foreach (var dir in Dirs)
                {
                    var n = c + dir;
                    if (!IsFree(n) || d[Idx(n)] >= 0) continue;
                    d[Idx(n)] = d[Idx(c)] + 1;
                    q.Enqueue(n);
                }
            }
            distCache[key] = d;
            return d;
        }

        public int Dist(Vector2Int from, Vector2Int goal)
        {
            if (!InBounds(from)) return -1;
            return DistField(goal)[Idx(from)];
        }

        /// <summary>Neighbour of 'from' one step closer to 'goal' (or 'from' itself).</summary>
        public Vector2Int Step(Vector2Int from, Vector2Int goal)
        {
            var d = DistField(goal);
            int best = InBounds(from) ? d[Idx(from)] : int.MaxValue;
            if (best < 0) best = int.MaxValue;
            var next = from;
            foreach (var dir in Dirs)
            {
                var n = from + dir;
                if (!IsFree(n)) continue;
                int v = d[Idx(n)];
                if (v >= 0 && v < best) { best = v; next = n; }
            }
            return next;
        }

        /// <summary>The next 'count' cells along the shortest path (repeats the goal at the end).</summary>
        public void PathAhead(Vector2Int from, Vector2Int goal, Vector2Int[] buffer, int count)
        {
            var c = from;
            for (int i = 0; i < count; i++) { c = Step(c, goal); buffer[i] = c; }
        }

        /// <summary>Path cells every 'stride' steps ahead (metric look-ahead independent of the cell size).</summary>
        public void PathAheadStride(Vector2Int from, Vector2Int goal, Vector2Int[] buffer, int count, int stride)
        {
            var c = from;
            for (int i = 0; i < count; i++)
            {
                for (int k = 0; k < stride; k++) c = Step(c, goal);
                buffer[i] = c;
            }
        }

        /// <summary>Number of cells that span roughly 'metres'.</summary>
        public int Cells(float metres) => Mathf.Max(1, Mathf.RoundToInt(metres / Cell));

        public int MaxDist => W + H;

        // ---------------------------------------------------------------------------------
        // Generators. All maps have a solid border and keep only the largest free component.
        // ---------------------------------------------------------------------------------
        public static bool[,] Generate(MapType type, int size, float density, System.Random rng)
        {
            bool[,] b;
            switch (type)
            {
                case MapType.Warehouse: b = Warehouse(size, rng); break;
                case MapType.Maze: b = Maze(size, rng); break;
                case MapType.Rooms: b = Rooms(size, rng); break;
                default: b = RandomObstacles(size, density, rng); break;
            }
            KeepLargestComponent(b);
            return b;
        }

        static bool[,] Empty(int n)
        {
            var b = new bool[n, n];
            for (int i = 0; i < n; i++) { b[i, 0] = b[i, n - 1] = b[0, i] = b[n - 1, i] = true; }
            return b;
        }

        // Rows of shelves (length 3, gap 1) separated by two-cell aisles; open ring aisle.
        static bool[,] Warehouse(int n, System.Random rng)
        {
            var b = Empty(n);
            int shelfLen = 3;
            int offset = rng.Next(0, 2);
            for (int y = 2 + offset; y <= n - 3; y += 3)
                for (int x = 2; x <= n - 3; x++)
                    if ((x - 2) % (shelfLen + 1) < shelfLen) b[x, y] = true;
            return b;
        }

        // Perfect maze on odd cells, then ~20% of the internal walls removed to create loops.
        static bool[,] Maze(int n, System.Random rng)
        {
            var b = new bool[n, n];
            for (int x = 0; x < n; x++) for (int y = 0; y < n; y++) b[x, y] = true;
            int m = (n - 1) % 2 == 0 ? n - 1 : n - 2; // last usable odd extent
            var stack = new Stack<Vector2Int>();
            var start = new Vector2Int(1, 1);
            b[1, 1] = false; stack.Push(start);
            var dirs = new[] { new Vector2Int(2, 0), new Vector2Int(-2, 0), new Vector2Int(0, 2), new Vector2Int(0, -2) };
            while (stack.Count > 0)
            {
                var c = stack.Peek();
                var options = new List<Vector2Int>();
                foreach (var d in dirs)
                {
                    var nn = c + d;
                    if (nn.x >= 1 && nn.y >= 1 && nn.x < m && nn.y < m && b[nn.x, nn.y]) options.Add(nn);
                }
                if (options.Count == 0) { stack.Pop(); continue; }
                var pick = options[rng.Next(options.Count)];
                b[(c.x + pick.x) / 2, (c.y + pick.y) / 2] = false;
                b[pick.x, pick.y] = false;
                stack.Push(pick);
            }
            // braid: open some internal walls that separate two free cells
            for (int x = 1; x < n - 1; x++)
                for (int y = 1; y < n - 1; y++)
                {
                    if (!b[x, y] || rng.NextDouble() > 0.2) continue;
                    bool h = x - 1 >= 1 && x + 1 < n - 1 && !b[x - 1, y] && !b[x + 1, y];
                    bool v = y - 1 >= 1 && y + 1 < n - 1 && !b[x, y - 1] && !b[x, y + 1];
                    if (h ^ v) b[x, y] = false;
                }
            return b;
        }

        // 3 x 3 rooms with one or two doors in each internal wall segment.
        static bool[,] Rooms(int n, System.Random rng)
        {
            var b = Empty(n);
            int a = n / 3, c = 2 * n / 3;
            for (int i = 1; i < n - 1; i++) { b[a, i] = b[c, i] = b[i, a] = b[i, c] = true; }
            int[] lines = { a, c };
            int[] bounds = { 0, a, c, n - 1 };
            foreach (int L in lines)
                for (int s = 0; s < 3; s++)
                {
                    int lo = bounds[s] + 1, hi = bounds[s + 1] - 1;
                    if (hi < lo) continue;
                    int doors = rng.NextDouble() < 0.35 ? 2 : 1;
                    for (int k = 0; k < doors; k++)
                    {
                        int p = rng.Next(lo, hi + 1);
                        b[L, p] = false; // door in vertical wall
                        int p2 = rng.Next(lo, hi + 1);
                        b[p2, L] = false; // door in horizontal wall
                    }
                }
            return b;
        }

        static bool[,] RandomObstacles(int n, float density, System.Random rng)
        {
            var b = Empty(n);
            for (int x = 1; x < n - 1; x++)
                for (int y = 1; y < n - 1; y++)
                    if (rng.NextDouble() < density) b[x, y] = true;
            return b;
        }

        static void KeepLargestComponent(bool[,] b)
        {
            int w = b.GetLength(0), h = b.GetLength(1);
            var comp = new int[w, h];
            int id = 0, bestId = -1, bestSize = 0;
            var q = new Queue<Vector2Int>();
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                {
                    if (b[x, y] || comp[x, y] != 0) continue;
                    id++; int size = 0;
                    comp[x, y] = id; q.Enqueue(new Vector2Int(x, y));
                    while (q.Count > 0)
                    {
                        var c = q.Dequeue(); size++;
                        foreach (var d in Dirs)
                        {
                            var nn = c + d;
                            if (nn.x < 0 || nn.y < 0 || nn.x >= w || nn.y >= h) continue;
                            if (b[nn.x, nn.y] || comp[nn.x, nn.y] != 0) continue;
                            comp[nn.x, nn.y] = id; q.Enqueue(nn);
                        }
                    }
                    if (size > bestSize) { bestSize = size; bestId = id; }
                }
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    if (!b[x, y] && comp[x, y] != bestId) b[x, y] = true;
        }
    }
}
