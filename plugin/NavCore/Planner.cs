// CUNeural Navigator core: body-aware A* over simulation-validated motion edges.
// C# port of navigator/blocknav.py.
using System;
using System.Collections.Generic;

namespace CUNeural.Navigator.Core
{
    public struct Node : IEquatable<Node>, IComparable<Node>
    {
        public const int Stand = 0, Crouch = 1, Climb = 2;
        public readonly int Hx, Y, Mode;
        public Node(int hx, int y, int mode) { Hx = hx; Y = y; Mode = mode; }
        public double X { get { return Hx * 0.5; } }
        public bool Equals(Node o) { return Hx == o.Hx && Y == o.Y && Mode == o.Mode; }
        public override bool Equals(object o) { return o is Node && Equals((Node)o); }
        public override int GetHashCode() { return (Hx * 73856093) ^ (Y * 19349663) ^ (Mode * 83492791); }
        public int CompareTo(Node o)
        {
            if (Hx != o.Hx) return Hx.CompareTo(o.Hx);
            if (Y != o.Y) return Y.CompareTo(o.Y);
            return Mode.CompareTo(o.Mode);
        }
        public override string ToString() { return "(" + Hx + ", " + Y + ", " + Mode + ")"; }
    }

    public static class EdgeKind
    {
        public const int Walk = 0, Step = 1, Crawl = 2, Jump = 3, Drop = 4, Grab = 5, ClimbMove = 6, Dismount = 7;
        public static readonly string[] Names = { "walk", "step", "crawl", "jump", "drop", "grab", "climb", "dismount" };
    }

    public sealed class NavSettings
    {
        public bool AllowJump = true, AllowClimb = true, AllowCrouch = true, AllowDrops = true;
        public double MaxHazard = 0.0, ImpactMargin = 0.85, JumpPenalty = 0.35, HazardWeight = 2.0;
        public int MaxExpansions = 20000;
        public NavSettings Clone() { return (NavSettings)MemberwiseClone(); }
    }

    public sealed class Edge
    {
        public Node Start, End;
        public int Kind, Ticks;
        public double Cost, Impact, Hazard;
        public int[][] Program; // {action, ticks}
        public string KindName { get { return EdgeKind.Names[Kind]; } }
    }

    public sealed class Planner
    {
        public readonly Grid Grid;
        public readonly BodyParams Body;
        public readonly NavSettings Settings;
        public int Expansions;
        readonly Dictionary<Node, List<Edge>> cache = new Dictionary<Node, List<Edge>>();
        const int SettleLimit = 150;
        static readonly double[][] Perturb = { new[] { 0.0, 0.0 }, new[] { -0.25, -2.0 }, new[] { 0.25, 2.0 } };
        static readonly Dictionary<int, List<KeyValuePair<int, int[][]>>> Macros = new Dictionary<int, List<KeyValuePair<int, int[][]>>>
        {
            { -1, BuildMacros(-1) }, { 1, BuildMacros(1) }
        };

        public Planner(Grid grid, BodyParams body, NavSettings settings)
        {
            Grid = grid; Body = body; Settings = settings ?? new NavSettings();
        }

        static int A(bool left = false, bool right = false, bool up = false, bool down = false, bool jump = false)
        {
            return Actions.Index(new Keys(left, right, up, down, jump));
        }

        static List<KeyValuePair<int, int[][]>> BuildMacros(int d)
        {
            int dJump = A(left: d < 0, right: d > 0, jump: true), dMove = A(left: d < 0, right: d > 0), jump = A(jump: true);
            var o = new List<KeyValuePair<int, int[][]>>();
            foreach (int k in new[] { 2, 4, 7, 11, 16, 24, 34 })
                o.Add(new KeyValuePair<int, int[][]>(EdgeKind.Jump, new[] { new[] { dJump, k }, new[] { jump, 30 }, new[] { 0, 0 } }));
            foreach (int j in new[] { 4, 9, 15 })
                foreach (int k in new[] { 4, 8, 14, 40 })
                    o.Add(new KeyValuePair<int, int[][]>(EdgeKind.Jump, new[] { new[] { jump, j }, new[] { dJump, k }, new[] { jump, 30 }, new[] { 0, 0 } }));
            foreach (int k in new[] { 6, 12, 20 })
                o.Add(new KeyValuePair<int, int[][]>(EdgeKind.Jump, new[] { new[] { dJump, 3 }, new[] { dMove, k }, new[] { 0, 0 } }));
            foreach (int k in new[] { 3, 6, 10, 16 })
                o.Add(new KeyValuePair<int, int[][]>(EdgeKind.Drop, new[] { new[] { dMove, k }, new[] { 0, 0 } }));
            return o;
        }

        // ------------------------------------------------------------ poses
        public bool BodyClear(int hx, double y, double height)
        {
            double x = hx * 0.5, hw = Body.Width * 0.5;
            return !Grid.BoxHits(x - hw, y, x + hw, y + height);
        }

        public const double SupportMargin = 0.4;

        /// Ground under the middle of the body, not just under its edge (see blocknav.py).
        public bool Supported(int hx, int y)
        {
            double x = hx * 0.5, hw = Math.Max(0.1, Body.Width * 0.5 - SupportMargin);
            return Grid.BoxHits(x - hw, y - 0.05, x + hw, y);
        }

        public double HazardOf(int hx, double y, double height)
        {
            double x = hx * 0.5, hw = Body.Width * 0.5;
            return Grid.BoxHazard(x - hw, y, x + hw, y + height);
        }

        public bool Valid(Node n)
        {
            if (n.Mode == Node.Climb)
                return Settings.AllowClimb && !double.IsNaN(Grid.ClimbColumn(n.Hx * 0.5, n.Y, n.Y + Body.Height))
                       && BodyClear(n.Hx, n.Y, Body.Height) && HazardOf(n.Hx, n.Y, Body.Height) <= Settings.MaxHazard;
            double h = n.Mode == Node.Stand ? Body.Height : Body.CrouchHeight;
            if (n.Mode == Node.Crouch && !Settings.AllowCrouch) return false;
            if (!(BodyClear(n.Hx, n.Y, h) && Supported(n.Hx, n.Y))) return false;
            if (n.Mode == Node.Crouch && BodyClear(n.Hx, n.Y, Body.Height)) return false;
            return HazardOf(n.Hx, n.Y, h) <= Settings.MaxHazard;
        }

        public Node? RestNode(double x, double y, bool climbing = false, bool crouched = false)
        {
            double yi = Math.Round(y);
            if (Math.Abs(y - yi) > 0.4) return null; // real surfaces can sit off the block grid
            if (climbing)
            {
                var c = new Node((int)Math.Floor(x) * 2 + 1, (int)yi, Node.Climb);
                return Valid(c) ? c : (Node?)null;
            }
            int b = (int)Math.Round(x * 2);
            var cands = new List<int> { b - 2, b - 1, b, b + 1, b + 2 }; // a body on a ledge lip snaps inwards
            cands.Sort((p, q) =>
            {
                int c = Math.Abs(p * 0.5 - x).CompareTo(Math.Abs(q * 0.5 - x));
                return c != 0 ? c : p.CompareTo(q);
            });
            int[] modes = crouched ? new[] { Node.Crouch, Node.Stand } : new[] { Node.Stand, Node.Crouch };
            foreach (int hx in cands)
                foreach (int m in modes)
                {
                    var n = new Node(hx, (int)yi, m);
                    if (Valid(n)) return n;
                }
            return null;
        }

        public Node? GoalNode(double x, double y, int radius = 6)
        {
            Node? best = null;
            double bd = 0, bdx = 0; int bdy = 0, bm = 0, bh = 0;
            int cx = (int)Math.Round(x * 2);
            int fy = (int)Math.Floor(y);
            for (int dy = -radius - 5; dy <= radius; dy++)
                for (int dx = -2 * radius; dx <= 2 * radius; dx++)
                {
                    int hh = cx + dx, yy = fy + dy;
                    for (int mode = 0; mode < 3; mode++)
                    {
                        if (mode == Node.Climb && hh % 2 == 0) continue;
                        var n = new Node(hh, yy, mode);
                        if (!Valid(n)) continue;
                        double h = mode != Node.Crouch ? Body.Height : Body.CrouchHeight;
                        double nx = hh * 0.5;
                        bool inside = yy - 0.01 <= y && y <= yy + h && Math.Abs(nx - x) <= 1.0;
                        double d = inside ? 0.0 : Hypot(nx - x, Math.Max(0.0, Math.Max(yy - y, y - (yy + h))));
                        d = Math.Round(d, 6);
                        double adx = Math.Round(Math.Abs(nx - x), 6);
                        int ady = Math.Abs(dy);
                        bool better = best == null || d < bd || (d == bd && (adx < bdx || (adx == bdx && (ady < bdy || (ady == bdy && (mode < bm || (mode == bm && hh < bh)))))));
                        if (better) { best = n; bd = d; bdx = adx; bdy = ady; bm = mode; bh = hh; }
                    }
                }
            return best;
        }

        static double Hypot(double a, double b) { return Math.Sqrt(a * a + b * b); }

        // ------------------------------------------------------------ edges
        public List<Edge> Edges(Node n)
        {
            List<Edge> e;
            if (!cache.TryGetValue(n, out e)) { e = MakeEdges(n); cache[n] = e; }
            return e;
        }

        Edge MakeEdge(Node s, Node t, int kind, int ticks, int[][] program, double impact = 0.0, double hazard = 0.0)
        {
            double cost = ticks * Body.Dt;
            if (kind == EdgeKind.Jump || kind == EdgeKind.Dismount) cost += Settings.JumpPenalty;
            cost += hazard * Settings.HazardWeight;
            cost += 0.02;
            return new Edge { Start = s, End = t, Kind = kind, Cost = cost, Ticks = ticks, Program = program, Impact = impact, Hazard = hazard };
        }

        List<Edge> MakeEdges(Node n)
        {
            var result = new List<Edge>();
            if (!Valid(n)) return result;
            var outd = new Dictionary<Node, Edge>();
            Action<Edge> add = e =>
            {
                if (e == null) return;
                Edge old;
                if (!outd.TryGetValue(e.End, out old) || e.Cost < old.Cost || (e.Cost == old.Cost && e.Kind < old.Kind)) outd[e.End] = e;
            };
            double speed = Math.Max(Body.RunSpeed, 1e-3);
            int walkTicks = Math.Max(1, (int)Math.Ceiling(0.5 / speed / Body.Dt));
            int hx = n.Hx, y = n.Y, mode = n.Mode;
            if (mode == Node.Stand || mode == Node.Crouch)
            {
                double h = mode == Node.Stand ? Body.Height : Body.CrouchHeight;
                foreach (int d in new[] { -1, 1 })
                {
                    foreach (int m in new[] { Node.Stand, Node.Crouch })
                    {
                        var t = new Node(hx + d, y, m);
                        if (Valid(t))
                        {
                            int kind = (mode == Node.Crouch || m == Node.Crouch) ? EdgeKind.Crawl : EdgeKind.Walk;
                            int k = walkTicks * (kind == EdgeKind.Crawl ? 2 : 1);
                            int act = A(left: d < 0, right: d > 0, down: kind == EdgeKind.Crawl);
                            add(MakeEdge(n, t, kind, k, new[] { new[] { act, k } }, 0.0, HazardOf(hx + d, y, h)));
                        }
                    }
                    foreach (int dy in new[] { 1, -1 })
                    {
                        var t = new Node(hx + 2 * d, y + dy, Node.Stand);
                        if (mode == Node.Stand && Valid(t) && BodyClear(hx + d, Math.Max(y, y + dy), Body.Height))
                        {
                            int k = walkTicks * 3;
                            int act = A(left: d < 0, right: d > 0);
                            add(MakeEdge(n, t, EdgeKind.Step, k, new[] { new[] { act, k } }));
                        }
                    }
                }
                if (mode == Node.Stand)
                {
                    if (Settings.AllowClimb)
                    {
                        double cx = Grid.ClimbColumn(hx * 0.5, y, y + Body.Height);
                        if (!double.IsNaN(cx))
                        {
                            var t = new Node((int)Math.Round(cx * 2), y, Node.Climb);
                            if (Valid(t)) add(MakeEdge(n, t, EdgeKind.Grab, 10, new[] { new[] { A(up: true), 10 } }));
                        }
                    }
                    foreach (int d in new[] { -1, 1 })
                        foreach (var mac in Macros[d])
                        {
                            if (mac.Key == EdgeKind.Jump && !(Settings.AllowJump && Body.CanJump)) continue;
                            if (mac.Key == EdgeKind.Drop && !Settings.AllowDrops) continue;
                            add(Simulate(n, mac.Value, -1));
                        }
                }
            }
            else
            {
                foreach (int dy in new[] { -1, 1 })
                {
                    var t = new Node(hx, y + dy, Node.Climb);
                    if (Valid(t))
                    {
                        int k = Math.Max(1, (int)Math.Ceiling(1.0 / (Body.ClimbSpeed * Body.LegMult) / Body.Dt));
                        add(MakeEdge(n, t, EdgeKind.ClimbMove, k, new[] { new[] { A(up: dy > 0, down: dy < 0), k } }));
                    }
                }
                foreach (int d in new[] { -1, 1 })
                {
                    foreach (int hxs in new[] { hx + d, hx + 3 * d })
                    {
                        var t = new Node(hxs, y, Node.Stand);
                        if (Valid(t)) add(Simulate(n, new[] { new[] { A(left: d < 0, right: d > 0), 8 }, new[] { 0, 0 } }, EdgeKind.Dismount));
                    }
                    if (Settings.AllowJump && Body.CanJump)
                        foreach (int k in new[] { 3, 8, 16 })
                            add(Simulate(n, new[] { new[] { A(left: d < 0, right: d > 0, jump: true), k }, new[] { A(jump: true), 30 }, new[] { 0, 0 } }, EdgeKind.Dismount));
                }
                add(Simulate(n, new[] { new[] { A(down: true), 60 }, new[] { 0, 0 } }, EdgeKind.Drop));
            }
            result.AddRange(outd.Values);
            result.Sort((a, b) => { int c = a.End.CompareTo(b.End); return c != 0 ? c : a.Kind.CompareTo(b.Kind); });
            return result;
        }

        public BodyState StartState(Node n)
        {
            var s = new BodyState(n.Hx * 0.5, n.Y);
            if (n.Mode == Node.Climb) { s.Climbing = true; s.ClimbX = n.Hx * 0.5; }
            if (n.Mode == Node.Crouch) s.Crouch = 1.0;
            return Physics.Settle(Grid, Body, s);
        }

        sealed class SimResult { public Node End; public int Ticks; public double Impact, Hazard; }

        public Edge Simulate(Node n, int[][] program, int kind)
        {
            SimResult nominal = null;
            for (int i = 0; i < Perturb.Length; i++)
            {
                if (n.Mode == Node.Climb && i > 0) break;
                var r = SimulateOnce(n, program, kind, Perturb[i][0], Perturb[i][1]);
                if (r == null) return null;
                if (nominal == null) nominal = r;
                else if (r.End.Y != nominal.End.Y || r.End.Mode != nominal.End.Mode || Math.Abs(r.End.Hx - nominal.End.Hx) > LandingSlack) return null;
                else { nominal.Impact = Math.Max(nominal.Impact, r.Impact); nominal.Hazard = Math.Max(nominal.Hazard, r.Hazard); }
            }
            int k = kind >= 0 ? kind : EdgeKind.Drop;
            if (kind < 0)
                foreach (var seg in program) if (Actions.All[seg[0]].Jump) { k = EdgeKind.Jump; break; }
            var prog = new List<int[]>();
            int used = 0;
            foreach (var seg in program) if (seg[1] > 0) { prog.Add(new[] { seg[0], seg[1] }); used += seg[1]; }
            int ticks = nominal.Ticks;
            if (ticks > used) prog.Add(new[] { 0, ticks - used });
            else
            {
                var outp = new List<int[]>();
                int left = ticks;
                foreach (var seg in prog)
                {
                    int take = Math.Min(seg[1], left);
                    outp.Add(new[] { seg[0], take });
                    left -= take;
                    if (left <= 0) break;
                }
                prog = outp;
            }
            return MakeEdge(n, nominal.End, k, ticks, prog.ToArray(), nominal.Impact, nominal.Hazard);
        }

        public const int LandingSlack = 3; // half-blocks

        SimResult SimulateOnce(Node n, int[][] program, int kind, double dx, double dvx)
        {
            var p = Body; var g = Grid;
            var s = StartState(n);
            if (dx != 0.0 || dvx != 0.0)
            {
                double hw = p.Width * 0.5;
                if (g.BoxHits(s.X + dx - hw, s.Y, s.X + dx + hw, s.Y + Physics.BodyHeight(p, s))) return null;
                s.X += dx;
                s.Vx = dvx;
                Physics.Settle(g, p, s);
                if (!s.Grounded && !s.Climbing) return null;
            }
            int ticks = 0;
            double impact = 0.0, hazard = 0.0;
            bool airborne = false;
            double limit = Math.Max(p.SafeImpact * Settings.ImpactMargin, p.JumpVelocity * 1.02);
            foreach (var seg in program)
            {
                var keys = Actions.All[seg[0]];
                int k = seg[1];
                int run = k > 0 ? k : SettleLimit;
                bool settled = false;
                for (int i = 0; i < run; i++)
                {
                    Physics.Step(g, p, s, keys);
                    ticks++;
                    if (s.Bumped) return null;
                    if (s.LandedSpeed > 0)
                    {
                        impact = Math.Max(impact, s.LandedSpeed);
                        if (impact > limit) return null;
                    }
                    hazard = Math.Max(hazard, s.HazardLevel);
                    if (hazard > Settings.MaxHazard) return null;
                    if (!s.Grounded && !s.Climbing) airborne = true;
                    if (k == 0 && (s.Grounded || s.Climbing) && Math.Abs(s.Vx) < 0.5 && Math.Abs(s.Vy) < 0.5) { settled = true; break; }
                }
                if (k == 0 && !settled) return null;
            }
            if (!airborne && kind < 0) return null;
            var end = RestNode(s.X, s.Y, s.Climbing, s.Crouch > 0.5);
            if (end == null || end.Value.Equals(n)) return null;
            if (Math.Abs(end.Value.Hx * 0.5 - s.X) > 0.75) return null;
            return new SimResult { End = end.Value, Ticks = ticks, Impact = impact, Hazard = hazard };
        }

        // ------------------------------------------------------------ search
        public double Heuristic(Node n, Node goal)
        {
            double dx = Math.Abs(n.Hx - goal.Hx) * 0.5;
            int dy = n.Y - goal.Y;
            double vmax = Math.Max(Math.Max(Body.RunSpeed, Body.ClimbSpeed), 1e-3);
            return dy >= 0 ? dx / vmax : Math.Max(dx / vmax, -dy / Math.Max(Body.ClimbSpeed * 2.0, 1e-3));
        }

        /// Cheapest route; empty list if already there; null if unreachable.
        public List<Edge> Plan(Node? startN, Node? goalN)
        {
            Expansions = 0;
            if (startN == null || goalN == null) return null;
            Node start = startN.Value, goal = goalN.Value;
            if (!Valid(start) || !Valid(goal)) return null;
            if (start.Equals(goal)) return new List<Edge>();
            var heap = new MinHeap();
            long order = 0;
            heap.Push(Heuristic(start, goal), order++, 0.0, start);
            var best = new Dictionary<Node, double> { { start, 0.0 } };
            var parent = new Dictionary<Node, Edge>();
            var closed = new HashSet<Node>();
            while (heap.Count > 0)
            {
                double g; Node n;
                heap.Pop(out g, out n);
                if (closed.Contains(n)) continue;
                closed.Add(n);
                if (n.Equals(goal))
                {
                    var route = new List<Edge>();
                    while (!n.Equals(start)) { var e = parent[n]; route.Add(e); n = e.Start; }
                    route.Reverse();
                    return route;
                }
                Expansions++;
                if (Expansions > Settings.MaxExpansions) return null;
                foreach (var e in Edges(n))
                {
                    double ng = g + e.Cost;
                    double old;
                    if (!best.TryGetValue(e.End, out old)) old = double.PositiveInfinity;
                    if (ng < old - 1e-12)
                    {
                        best[e.End] = ng;
                        parent[e.End] = e;
                        heap.Push(ng + Heuristic(e.End, goal), order++, ng, e.End);
                    }
                }
            }
            return null;
        }

        public Node? ReachableClosest(Node? startN, double tx, double ty, int limit = 4000)
        {
            if (startN == null || !Valid(startN.Value)) return null;
            var start = startN.Value;
            var seen = new HashSet<Node> { start };
            var q = new List<Node> { start };
            Node best = start; double bestd = double.PositiveInfinity;
            int i = 0;
            while (i < q.Count && q.Count < limit)
            {
                var n = q[i++];
                double d = Hypot(n.Hx * 0.5 - tx, n.Y - ty);
                if (d < bestd) { best = n; bestd = d; }
                foreach (var e in Edges(n)) if (seen.Add(e.End)) q.Add(e.End);
            }
            return best;
        }

        sealed class MinHeap
        {
            struct Item { public double F; public long O; public double G; public Node N; }
            readonly List<Item> a = new List<Item>();
            public int Count { get { return a.Count; } }
            static bool Less(Item x, Item y) { return x.F < y.F || (x.F == y.F && x.O < y.O); }
            public void Push(double f, long o, double g, Node n)
            {
                a.Add(new Item { F = f, O = o, G = g, N = n });
                int i = a.Count - 1;
                while (i > 0) { int p = (i - 1) / 2; if (!Less(a[i], a[p])) break; var t = a[i]; a[i] = a[p]; a[p] = t; i = p; }
            }
            public void Pop(out double g, out Node n)
            {
                var top = a[0]; g = top.G; n = top.N;
                var last = a[a.Count - 1]; a.RemoveAt(a.Count - 1);
                if (a.Count == 0) return;
                a[0] = last;
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < a.Count && Less(a[l], a[m])) m = l;
                    if (r < a.Count && Less(a[r], a[m])) m = r;
                    if (m == i) break;
                    var t = a[i]; a[i] = a[m]; a[m] = t; i = m;
                }
            }
        }
    }
}
