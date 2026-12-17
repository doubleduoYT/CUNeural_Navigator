// CUNeural Navigator core: route following, stuck/loop detection, session state.
// C# port of navigator/follow.py.
using System;
using System.Collections.Generic;

namespace CUNeural.Navigator.Core
{
    public struct Obs
    {
        public double X, Y, Vx, Vy, Crouch;
        public double Cooldown; // jump cooldown remaining (learned policy feature only)
        public bool Grounded, Climbing;
        public static Obs Of(BodyState s)
        {
            return new Obs { X = s.X, Y = s.Y, Vx = s.Vx, Vy = s.Vy, Grounded = s.Grounded, Climbing = s.Climbing, Crouch = s.Crouch, Cooldown = s.Cooldown };
        }
    }

    public enum NavStatus { Idle, Planning, Moving, Arrived, Unreachable, Stuck, Cancelled, Error }

    public sealed class RouteFollower
    {
        const double AlignTol = 0.3, ArriveTol = 0.45;
        public BodyParams Body;
        public List<Edge> Route = new List<Edge>();
        public int I, ProgI, ProgT, Inputs;
        public string Phase = "align";
        public Keys Last;

        public RouteFollower(BodyParams body) { Body = body; }

        public void SetRoute(List<Edge> route)
        {
            Route = route != null ? new List<Edge>(route) : new List<Edge>();
            I = 0; Phase = "align"; ProgI = 0; ProgT = 0;
        }

        public Edge Current { get { return I < Route.Count ? Route[I] : null; } }
        public bool Done { get { return I >= Route.Count; } }

        void Advance() { I++; Phase = "align"; ProgI = 0; ProgT = 0; }

        public static double StopDistance(double v, BodyParams b)
        {
            double r = 1.0 - b.Slowdown * b.LegMult;
            if (r <= 0 || r >= 1) return 0.0;
            return Math.Abs(v) * b.Dt * r / (1.0 - r);
        }

        bool Continues(int d)
        {
            if (I + 1 >= Route.Count) return false;
            var n = Route[I + 1];
            return (n.Kind == EdgeKind.Walk || n.Kind == EdgeKind.Step || n.Kind == EdgeKind.Crawl) && (n.End.Hx - n.Start.Hx) * d > 0;
        }

        /// x where the current straight run of walk/step/crawl edges in direction d ends.
        double RunEnd(int d)
        {
            int j = I;
            while (j + 1 < Route.Count)
            {
                var n = Route[j + 1];
                if (!((n.Kind == EdgeKind.Walk || n.Kind == EdgeKind.Step || n.Kind == EdgeKind.Crawl) && (n.End.Hx - n.Start.Hx) * d > 0)) break;
                j++;
            }
            return Route[j].End.X;
        }

        Keys WalkKeys(Obs o, double tx, bool crouch, bool keepGoing = false)
        {
            double dx = tx - o.X;
            if (Math.Abs(dx) < 0.08 || (Math.Abs(dx) < 0.25 && Math.Abs(o.Vx) > 0.5 && o.Vx * dx < 0))
                return new Keys(false, false, false, crouch, false);
            int d = dx > 0 ? 1 : -1;
            // Coast early enough to stop at the end of the whole straight run.
            double bx = keepGoing ? RunEnd(d) : tx;
            if (o.Vx * d > 0 && StopDistance(o.Vx, Body) >= Math.Abs(bx - o.X) - 0.05)
                return new Keys(false, false, false, crouch, false);
            return new Keys(d < 0, d > 0, false, crouch, false);
        }

        public Keys Act(Obs o)
        {
            var k = ActInner(o);
            if (!k.Equals(Last) && k.Any) Inputs++;
            Last = k;
            return k;
        }

        public bool Deviated(Obs o)
        {
            var e = Current;
            if (e == null || Phase == "exec") return false;
            if (Phase == "lost") return true;
            if (!(o.Grounded || o.Climbing) || Math.Abs(o.Vx) > 1.0) return false;
            double sx = e.Start.X, sy = e.Start.Y, tx = e.End.X, ty = e.End.Y;
            bool onStart = Math.Abs(o.Y - sy) < 0.35 && Math.Abs(o.X - sx) < 1.6;
            bool onEnd = Math.Abs(o.Y - ty) < 0.35 && Math.Abs(o.X - tx) < 1.6;
            if (e.Kind == EdgeKind.Walk || e.Kind == EdgeKind.Step || e.Kind == EdgeKind.Crawl)
            {
                double lo = Math.Min(sx, tx) - 1.0, hi = Math.Max(sx, tx) + 1.0;
                return !(lo <= o.X && o.X <= hi && Math.Min(sy, ty) - 0.35 <= o.Y && o.Y <= Math.Max(sy, ty) + 0.35);
            }
            return !(onStart || onEnd);
        }

        static int LastDir(Edge e)
        {
            int last = -1;
            for (int j = 0; j < e.Program.Length; j++)
            {
                var k = Actions.All[e.Program[j][0]];
                if (k.Left || k.Right) last = j;
            }
            return last;
        }

        Keys ActInner(Obs o)
        {
            while (true)
            {
                var e = Current;
                if (e == null) return Keys.None;
                double tx = e.End.X, ty = e.End.Y;
                bool crouch = e.End.Mode == Node.Crouch || e.Kind == EdgeKind.Crawl;
                if (e.Kind == EdgeKind.Walk || e.Kind == EdgeKind.Step || e.Kind == EdgeKind.Crawl)
                {
                    int d = tx > e.Start.X ? 1 : -1;
                    bool keep = Continues(d);
                    if (Math.Abs(o.X - tx) < (keep ? ArriveTol : 0.12) && Math.Abs(o.Y - ty) < 0.3 && (o.Grounded || keep)) { Advance(); continue; }
                    return WalkKeys(o, tx, crouch, keep);
                }
                if (e.Kind == EdgeKind.Grab)
                {
                    if (o.Climbing) { Advance(); continue; }
                    return new Keys(false, false, true, false, false);
                }
                if (e.Kind == EdgeKind.ClimbMove)
                {
                    if (!o.Climbing) return new Keys(false, false, true, false, false);
                    double dy = ty - o.Y;
                    if (Math.Abs(dy) < 0.15 && Math.Abs(o.Vy) < 2.0) { Advance(); continue; }
                    double lead = Math.Abs(o.Vy) * 0.08;
                    if (Math.Abs(dy) <= lead) return Keys.None;
                    return new Keys(false, false, dy > 0, dy < 0, false);
                }
                if (Phase == "align")
                {
                    double sx = e.Start.X;
                    if (e.Start.Mode == Node.Climb)
                    {
                        if (!o.Climbing) return new Keys(false, false, true, false, false);
                        if (Math.Abs(o.Y - e.Start.Y) > 0.2 || Math.Abs(o.Vy) > 1.5)
                        {
                            double dy = e.Start.Y - o.Y;
                            return Math.Abs(dy) > 0.1 ? new Keys(false, false, dy > 0, dy < 0, false) : Keys.None;
                        }
                    }
                    else if (Math.Abs(o.X - sx) > AlignTol || Math.Abs(o.Vx) > 2.0 || !o.Grounded)
                    {
                        if (!o.Grounded) return Keys.None;
                        if (Math.Abs(o.X - sx) <= AlignTol) return new Keys(false, false, false, e.Start.Mode == Node.Crouch, false);
                        return WalkKeys(o, sx, e.Start.Mode == Node.Crouch);
                    }
                    Phase = "exec"; ProgI = 0; ProgT = 0;
                }
                if (Phase == "exec")
                {
                    if (ProgI < e.Program.Length)
                    {
                        int a = e.Program[ProgI][0], n = e.Program[ProgI][1];
                        var keys = Actions.All[a];
                        ProgT++;
                        if (ProgT >= n) { ProgI++; ProgT = 0; }
                        if (!o.Grounded && !o.Climbing && !(keys.Left || keys.Right) && ProgI > LastDir(e))
                            return AirSteer(o, tx, ty, keys);
                        return keys;
                    }
                    Phase = "settle";
                }
                if (Phase == "settle")
                {
                    if ((o.Grounded || o.Climbing) && Math.Abs(o.Vy) < 0.5)
                    {
                        if (Math.Abs(o.X - tx) < 0.2 || (e.End.Mode == Node.Climb && o.Climbing)) { Advance(); continue; }
                        if (o.Grounded && Math.Abs(o.Y - ty) < 0.35 && Math.Abs(o.X - tx) < 3.0) return WalkKeys(o, tx, crouch);
                        Phase = "lost";
                        return Keys.None;
                    }
                    return AirSteer(o, tx, ty, Keys.None);
                }
                return Keys.None;
            }
        }

        Keys AirSteer(Obs o, double tx, double ty, Keys b)
        {
            if (o.Grounded || o.Climbing) return b;
            double dx = tx - o.X;
            double r = 1.0 - Body.Slowdown * Body.LegMult * 0.5;
            double drift = (0 < r && r < 1) ? o.Vx * Body.Dt * r / (1.0 - r) : 0.0;
            double err = dx - drift;
            if (Math.Abs(err) < 0.3) return new Keys(false, false, false, false, b.Jump);
            return new Keys(err < 0, err > 0, false, false, b.Jump);
        }
    }

    /// Per-tick decision source for the local controller (deterministic or learned).
    public interface ILocalPolicy
    {
        Keys Decide(NavAgent agent, Obs o, Keys followerKeys);
    }

    public sealed class NavAgent
    {
        public const int ReplanLimit = 6;
        public const double StallSeconds = 4.0;

        public Grid Grid;
        public BodyParams Body;
        public NavSettings Settings;
        public Planner Planner;
        public RouteFollower Follower;
        public NavStatus Status = NavStatus.Idle;
        public Node? Goal;
        public double GoalX, GoalY;
        public List<Edge> Route;
        public int Replans, Ticks, SinceProgress, PlanWait;
        public double BestRemaining = double.PositiveInfinity;
        public string Reason = "";
        public ILocalPolicy Policy; // null: deterministic follower
        public int PrevAction;

        public NavAgent(Grid grid, BodyParams body, NavSettings settings)
        {
            Grid = grid; Body = body; Settings = settings ?? new NavSettings();
            Planner = new Planner(grid, body, Settings);
            Follower = new RouteFollower(body);
        }

        public bool Active { get { return Status == NavStatus.Planning || Status == NavStatus.Moving; } }

        public NavStatus SetGoal(double x, double y)
        {
            GoalX = x; GoalY = y;
            Goal = Planner.GoalNode(x, y);
            Replans = 0; Ticks = 0; BestRemaining = double.PositiveInfinity; SinceProgress = 0; PlanWait = 0;
            if (Goal == null) return Finish(NavStatus.Unreachable, "no standing place near the target");
            Status = NavStatus.Planning;
            return Status;
        }

        public NavStatus Cancel(string reason = "cancelled") { return Finish(NavStatus.Cancelled, reason); }

        public NavStatus Finish(NavStatus s, string reason = "")
        {
            Status = s; Reason = reason;
            Follower.SetRoute(null);
            return s;
        }

        /// Replace the terrain (keeps the goal); the next tick replans.
        public void SetWorld(Grid grid, BodyParams body)
        {
            Grid = grid;
            if (body != null) { Body = body; Follower.Body = body; }
            Planner = new Planner(Grid, Body, Settings);
            if (Goal != null && Active) Goal = Planner.GoalNode(GoalX, GoalY);
        }

        public double Remaining()
        {
            var r = Follower.Route;
            double s = 0;
            for (int i = Follower.I; i < r.Count; i++) s += r[i].Cost;
            return s;
        }

        public const double LiquidHazard = 0.5; // hazard level the game adapter gives liquid cells

        bool Replan(Obs o)
        {
            if (!(o.Grounded || o.Climbing)) return false; // plan only from a supported pose
            var planner = Planner;
            var start = planner.RestNode(o.X, o.Y, o.Climbing, o.Crouch > 0.5);
            if (start == null)
            {
                // Already standing in liquid: plan a way out that may cross liquid but never
                // a damaging hazard. The goal itself stays a fully safe pose.
                var s = Settings.Clone();
                s.MaxHazard = Math.Max(s.MaxHazard, LiquidHazard);
                planner = new Planner(Grid, Body, s);
                start = planner.RestNode(o.X, o.Y, o.Climbing, o.Crouch > 0.5);
            }
            if (start == null) return false;
            if (Goal == null) { Finish(NavStatus.Unreachable, "no standing place near the target"); return true; }
            var route = planner.Plan(start, Goal);
            Replans++;
            if (route == null) { Finish(NavStatus.Unreachable, "no safe route"); return true; }
            Route = route;
            Follower.SetRoute(route);
            if (route.Count == 0) { Finish(NavStatus.Arrived); return true; }
            Status = NavStatus.Moving;
            return true;
        }

        public Keys Tick(Obs o, bool manualInput = false)
        {
            if (manualInput && Active) { Cancel("manual input"); return Keys.None; }
            if (!Active) return Keys.None;
            Ticks++;
            if (Status == NavStatus.Planning)
            {
                if (!Replan(o))
                {
                    // No valid start pose (airborne, or resting somewhere the model has no
                    // pose for): wait, but never forever.
                    if (++PlanWait * Body.Dt > StallSeconds) Finish(NavStatus.Stuck, "no valid standing pose here");
                    return Keys.None;
                }
                PlanWait = 0;
                if (Status != NavStatus.Moving) return Keys.None;
            }
            var f = Follower;
            if (f.Done)
            {
                if ((o.Grounded || o.Climbing) && Math.Abs(o.Vx) < 1.0) { Finish(NavStatus.Arrived); return Keys.None; }
            }
            else if (f.Deviated(o))
            {
                if (Replans >= ReplanLimit) { Finish(NavStatus.Stuck, "repeated deviation"); return Keys.None; }
                Status = NavStatus.Planning;
                return Tick(o);
            }
            double rem = Remaining();
            if (rem < BestRemaining - 1e-6) { BestRemaining = rem; SinceProgress = 0; }
            else SinceProgress++;
            if (SinceProgress * Body.Dt > StallSeconds)
            {
                if (Replans >= ReplanLimit) { Finish(NavStatus.Stuck, "no progress"); return Keys.None; }
                SinceProgress = 0;
                Status = NavStatus.Planning;
                return Keys.None;
            }
            var keys = f.Act(o);
            if (Policy != null) keys = Policy.Decide(this, o, keys);
            PrevAction = Actions.Index(keys);
            return keys;
        }
    }
}
