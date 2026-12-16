namespace Pinmeld.Api.Features.DataSources.Schema;

/// <summary>
/// Lays boxes out the way the docs graph lays docs out: boxes tied by links pull together, every box pushes the others
/// away, and a light pull to the middle keeps loose ones close, so related boxes end up in clusters across the board
/// rather than in one long column. Boxes never overlap afterwards. The same as the viewer's "Spread out like the graph"
/// (boards/shapes/spreadOut.ts), for boards made on the server. Pure and repeatable: the same boxes and links always
/// give the same places.
/// </summary>
internal static class ForceLayout
{
    /// <summary>The room kept between boxes.</summary>
    public const double Gap = 48;

    private const int Iterations = 320;

    private sealed class Body(int index, double w, double h)
    {
        public int Index { get; } = index;
        public double W { get; } = w;
        public double H { get; } = h;
        public double R { get; } = (Math.Max(w, h) / 2) + (Gap / 2);
        public double X { get; set; }
        public double Y { get; set; }
        public double Vx { get; set; }
        public double Vy { get; set; }
    }

    /// <summary>
    /// Each box's top left, laid out from (<paramref name="left"/>, <paramref name="top"/>). <paramref name="links"/> are
    /// pairs of indexes into <paramref name="sizes"/>.
    /// </summary>
    public static (double X, double Y)[] Place(IReadOnlyList<(double W, double H)> sizes, IEnumerable<(int A, int B)> links, double left = 40, double top = 40)
    {
        var n = sizes.Count;
        var result = new (double X, double Y)[n];
        if (n == 0)
        {
            return result;
        }

        var pairs = links.Where(l => l.A != l.B && l.A >= 0 && l.B >= 0 && l.A < n && l.B < n)
            .Select(l => l.A < l.B ? l : (l.B, l.A)).Distinct().ToList();
        var bodies = Enumerable.Range(0, n).Select(i => new Body(i, sizes[i].W, sizes[i].H)).ToArray();
        Start(bodies, pairs);
        Simulate(bodies, pairs);
        Untangle(bodies);

        var minX = bodies.Min(b => b.X - (b.W / 2));
        var minY = bodies.Min(b => b.Y - (b.H / 2));
        foreach (var b in bodies)
        {
            result[b.Index] = (Math.Round(b.X - (b.W / 2) - minX + left), Math.Round(b.Y - (b.H / 2) - minY + top));
        }

        return result;
    }

    /// <summary>Starts connected boxes near one another: in the order walks from the busiest boxes meet them, on a spiral.</summary>
    private static void Start(Body[] bodies, List<(int A, int B)> pairs)
    {
        var near = new List<int>[bodies.Length];
        for (var i = 0; i < near.Length; i++)
        {
            near[i] = [];
        }

        foreach (var (a, b) in pairs)
        {
            near[a].Add(b);
            near[b].Add(a);
        }

        var seen = new bool[bodies.Length];
        var order = new List<int>(bodies.Length);
        foreach (var start in Enumerable.Range(0, bodies.Length).OrderByDescending(i => near[i].Count).ThenBy(i => i))
        {
            if (seen[start])
            {
                continue;
            }

            seen[start] = true;
            var queue = new Queue<int>([start]);
            while (queue.Count > 0)
            {
                var i = queue.Dequeue();
                order.Add(i);
                foreach (var next in near[i].Order())
                {
                    if (!seen[next])
                    {
                        seen[next] = true;
                        queue.Enqueue(next);
                    }
                }
            }
        }

        var step = bodies.Average(b => b.R);
        var golden = Math.PI * (3 - Math.Sqrt(5));
        for (var k = 0; k < order.Count; k++)
        {
            var b = bodies[order[k]];
            var radius = step * Math.Sqrt(k + 0.5) * 1.6;
            b.X = Math.Cos(k * golden) * radius;
            b.Y = Math.Sin(k * golden) * radius;
        }
    }

    /// <summary>
    /// Springs along the links, a push between boxes near each other, a pull to the middle, and no two boxes closer than
    /// their sizes; cooling as it goes, as d3-force does.
    /// </summary>
    private static void Simulate(Body[] bodies, List<(int A, int B)> pairs)
    {
        var cell = (bodies.Max(b => b.R) * 2) + Gap;
        // Pushes reach this far (in cells): far enough to spread clusters apart, near enough to stay quick at a thousand boxes.
        const int Reach = 3;
        var degree = new int[bodies.Length];
        foreach (var (a, b) in pairs)
        {
            degree[a]++;
            degree[b]++;
        }

        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var alpha = Math.Pow(0.001, (double)iteration / Iterations);

            foreach (var (ia, ib) in pairs)
            {
                var a = bodies[ia];
                var b = bodies[ib];
                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var d = Math.Max(1e-6, Math.Sqrt((dx * dx) + (dy * dy)));
                var want = a.R + b.R;
                // Like d3's link force: busier boxes move less.
                var strength = 0.5 / Math.Min(degree[ia], degree[ib]);
                var f = (d - want) / d * alpha * strength;
                var share = (double)degree[ia] / (degree[ia] + degree[ib]);
                a.Vx += dx * f * (1 - share);
                a.Vy += dy * f * (1 - share);
                b.Vx -= dx * f * share;
                b.Vy -= dy * f * share;
            }

            var grid = Grid(bodies, cell);
            foreach (var a in bodies)
            {
                var gx = (int)Math.Floor(a.X / cell);
                var gy = (int)Math.Floor(a.Y / cell);
                for (var i = -Reach; i <= Reach; i++)
                {
                    for (var j = -Reach; j <= Reach; j++)
                    {
                        if (!grid.TryGetValue((gx + i, gy + j), out var there))
                        {
                            continue;
                        }

                        foreach (var b in there)
                        {
                            if (b.Index <= a.Index)
                            {
                                continue;
                            }

                            var dx = b.X - a.X;
                            var dy = b.Y - a.Y;
                            if (dx == 0 && dy == 0)
                            {
                                dx = (a.Index - b.Index) * 1e-3;
                                dy = 1e-3;
                            }

                            var d2 = (dx * dx) + (dy * dy);
                            var d = Math.Sqrt(d2);
                            // Each box pushes as hard as it's big (d3: -6 × its radius), falling off with distance.
                            var push = 6 * a.R * 6 * b.R / Math.Max(d2, a.R * b.R) * alpha * 0.25;
                            a.Vx -= dx / d * push / a.R;
                            a.Vy -= dy / d * push / a.R;
                            b.Vx += dx / d * push / b.R;
                            b.Vy += dy / d * push / b.R;

                            var overlap = a.R + b.R - d;
                            if (overlap > 0)
                            {
                                a.X -= dx / d * overlap / 2;
                                a.Y -= dy / d * overlap / 2;
                                b.X += dx / d * overlap / 2;
                                b.Y += dy / d * overlap / 2;
                            }
                        }
                    }
                }
            }

            foreach (var b in bodies)
            {
                b.Vx -= b.X * 0.04 * alpha;
                b.Vy -= b.Y * 0.04 * alpha;
                b.Vx *= 0.6;
                b.Vy *= 0.6;
                b.X += b.Vx;
                b.Y += b.Vy;
            }
        }
    }

    /// <summary>Boxes aren't circles: pushes apart any two whose boxes (with the gap) still overlap, the way they overlap least.</summary>
    private static void Untangle(Body[] bodies)
    {
        var cell = bodies.Max(b => Math.Max(b.W, b.H)) + Gap;
        for (var pass = 0; pass < 60; pass++)
        {
            var moved = false;
            var grid = Grid(bodies, cell);
            foreach (var a in bodies)
            {
                var gx = (int)Math.Floor(a.X / cell);
                var gy = (int)Math.Floor(a.Y / cell);
                for (var i = -1; i <= 1; i++)
                {
                    for (var j = -1; j <= 1; j++)
                    {
                        if (!grid.TryGetValue((gx + i, gy + j), out var there))
                        {
                            continue;
                        }

                        foreach (var b in there)
                        {
                            if (b.Index <= a.Index)
                            {
                                continue;
                            }

                            var ox = ((a.W + b.W) / 2) + Gap - Math.Abs(a.X - b.X);
                            var oy = ((a.H + b.H) / 2) + Gap - Math.Abs(a.Y - b.Y);
                            if (ox <= 0 || oy <= 0)
                            {
                                continue;
                            }

                            moved = true;
                            if (ox < oy)
                            {
                                var dir = a.X <= b.X ? -1 : 1;
                                a.X += dir * ox / 2;
                                b.X -= dir * ox / 2;
                            }
                            else
                            {
                                var dir = a.Y <= b.Y ? -1 : 1;
                                a.Y += dir * oy / 2;
                                b.Y -= dir * oy / 2;
                            }
                        }
                    }
                }
            }

            if (!moved)
            {
                return;
            }
        }
    }

    private static Dictionary<(int, int), List<Body>> Grid(Body[] bodies, double cell)
    {
        var grid = new Dictionary<(int, int), List<Body>>();
        foreach (var b in bodies)
        {
            var key = ((int)Math.Floor(b.X / cell), (int)Math.Floor(b.Y / cell));
            if (!grid.TryGetValue(key, out var list))
            {
                grid[key] = list = [];
            }

            list.Add(b);
        }

        return grid;
    }
}
