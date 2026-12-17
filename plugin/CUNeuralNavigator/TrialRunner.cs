// Automated REAL-GAME trials (enabled only when the CUNAV_TRIALS environment variable
// names an output folder). Runs inside the actual game: the character moves only through
// the same virtual movement keys the navigator uses.
//  1. calibration: fixed key programs in the real game, each compared with the
//     navigator's simulator started from the same state on the sampled terrain;
//  2. navigation: destinations chosen from places the planner says are reachable
//     (by walking, jumping, dropping, climbing), set through the public API, and scored;
//  3. safety: cancel mid-route, pause mid-route, unreachable destination.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx.Logging;
using UnityEngine;
using CUNeural.Navigator.Core;
using Grid = CUNeural.Navigator.Core.Grid;
using Physics = CUNeural.Navigator.Core.Physics;

namespace CUNeural.Navigator
{
    internal sealed class TrialRunner : MonoBehaviour
    {
        NavigatorPlugin plugin;
        string dir;
        ManualLogSource log;
        StreamWriter results;
        readonly List<Vector2> fixedTrace = new List<Vector2>();
        bool recording;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public void Init(NavigatorPlugin p, string outDir, ManualLogSource l)
        {
            plugin = p; dir = outDir; log = l;
            Directory.CreateDirectory(dir);
            StartCoroutine(Run());
        }

        GameAccess G { get { return plugin.game; } }

        void FixedUpdate()
        {
            if (recording && G.Refresh()) { var o = G.ReadObs(); fixedTrace.Add(new Vector2((float)o.X, (float)o.Y)); }
        }

        void Emit(string json)
        {
            results.WriteLine(json); results.Flush();
            log.LogInfo("TRIAL " + json);
        }

        static string F(double v) { return v.ToString("0.###", Inv); }

        IEnumerator Run()
        {
            results = new StreamWriter(Path.Combine(dir, "results.jsonl"), true);
            float ts;
            if (float.TryParse(Environment.GetEnvironmentVariable("CUNAV_TIMESCALE") ?? "", NumberStyles.Float, Inv, out ts) && ts > 0) Time.timeScale = ts;
            // Wait for a controllable player.
            // A run spawns the player only after world generation: wait for a level that has
            // been loaded for a while and a player that has not moved for 2 s.
            float wait = 20f;
            float.TryParse(Environment.GetEnvironmentVariable("CUNAV_WAIT") ?? "", NumberStyles.Float, Inv, out wait);
            if (wait <= 0) wait = 20f;
            while (!G.Refresh() || Time.timeSinceLevelLoad < wait || G.BlockingReason(true) != null) yield return null;
            Vector2 last = G.FeetWorld(); float stillSince = Time.time;
            while (Time.time - stillSince < 2f)
            {
                yield return new WaitForFixedUpdate();
                if (!G.Refresh()) { stillSince = Time.time; continue; }
                var f = G.FeetWorld();
                if ((f - last).magnitude > 0.05f) stillSince = Time.time;
                last = f;
            }
            yield return Settle();
            G.ResetAlignment(); G.Refresh();
            var body = G.ReadBody();
            Emit(string.Format(Inv, "{{\"kind\":\"session\",\"scene\":\"{0}\",\"generated_world\":{1},\"origin\":[{2},{3}],\"body\":{{\"run_speed\":{4},\"jump_velocity\":{5},\"accel\":{6},\"can_jump\":{7},\"leg\":{8},\"height\":{9},\"width\":{10},\"gravity\":{11}}},\"feet\":[{12},{13}]}}",
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, (WorldGeneration.world != null && WorldGeneration.world.worldExists) ? "true" : "false",
                F(G.OriginX), F(G.OriginY), F(body.RunSpeed), F(body.JumpVelocity), F(body.Accel), body.CanJump ? "true" : "false", F(body.LegMult), F(body.Height), F(body.Width), F(body.Gravity),
                F(G.ReadObs().X), F(G.ReadObs().Y)));
            DumpGrid("grid_start.txt", WorldSampler.Sample(G, G.FeetWorld()));

            // Navigation first, from the spawn area; calibration moves the character around.
            var only = Environment.GetEnvironmentVariable("CUNAV_PHASES") ?? "nav,safety,calib";
            foreach (var phase in only.Split(','))
            {
                if (phase == "stop" && Application.isBatchMode) yield return StopTrial();
                if (phase == "nav") yield return Navigate();
                else if (phase == "safety") yield return Safety();
                else if (phase == "calib") yield return Calibrate();
            }
            Emit("{\"kind\":\"done\"}");
            results.Close();
            if (Environment.GetEnvironmentVariable("CUNAV_QUIT") == "1") Application.Quit();
        }

        IEnumerator Settle()
        {
            int still = 0;
            float t0 = Time.time;
            while (still < 15 && Time.time - t0 < 10f)
            {
                yield return new WaitForFixedUpdate();
                if (!G.Refresh()) { still = 0; continue; }
                var o = G.ReadObs();
                still = (o.Grounded || o.Climbing) && Math.Abs(o.Vx) < 0.2 && Math.Abs(o.Vy) < 0.2 ? still + 1 : 0;
            }
        }

        // ---------------------------------------------------------------- calibration
        static readonly KeyValuePair<string, int[][]>[] Programs =
        {
            P("walk_right", new[] { 2, 45 }, new[] { 0, 40 }),
            P("walk_left", new[] { 1, 45 }, new[] { 0, 40 }),
            P("jump_hold", new[] { 3, 30 }, new[] { 0, 40 }),
            P("jump_tap", new[] { 3, 4 }, new[] { 0, 60 }),
            P("run_jump_right", new[] { 2, 20 }, new[] { 5, 20 }, new[] { 2, 10 }, new[] { 0, 40 }),
            P("crouch_left", new[] { 8, 30 }, new[] { 0, 30 }),
        };

        static KeyValuePair<string, int[][]> P(string n, params int[][] prog) { return new KeyValuePair<string, int[][]>(n, prog); }

        IEnumerator Calibrate()
        {
            foreach (var prog in Programs)
            {
                yield return Settle();
                if (G.BlockingReason(true) != null) { Emit("{\"kind\":\"calib\",\"name\":\"" + prog.Key + "\",\"error\":\"" + G.BlockingReason(true) + "\"}"); continue; }
                var grid = WorldSampler.Sample(G, G.FeetWorld());
                var bp = G.ReadBody();
                var o0 = G.ReadObs();
                // Simulator prediction from the same state.
                var s = new BodyState(o0.X, o0.Y) { Grounded = o0.Grounded, Crouch = o0.Crouch, Vx = o0.Vx, Vy = o0.Vy };
                Physics.Settle(grid, bp, s);
                var sim = new List<Vector2>();
                var keys = new List<Keys>();
                foreach (var seg in prog.Value) for (int i = 0; i < seg[1]; i++) keys.Add(Actions.All[seg[0]]);
                foreach (var k in keys) { Physics.Step(grid, bp, s, k); sim.Add(new Vector2((float)s.X, (float)s.Y)); }
                // Real run.
                fixedTrace.Clear();
                yield return new WaitForFixedUpdate();
                recording = true;
                for (int i = 0; i < keys.Count; i++)
                {
                    NavigatorPlugin.TestKeys = keys[i];
                    yield return new WaitForFixedUpdate();
                }
                NavigatorPlugin.TestKeys = null;
                for (int i = 0; i < 3; i++) yield return new WaitForFixedUpdate();
                recording = false;
                var real = fixedTrace.Select(v => v - new Vector2((float)o0.X, (float)o0.Y)).ToList();
                var simRel = sim.Select(v => v - new Vector2((float)o0.X, (float)o0.Y)).ToList();
                // Best alignment lag (0..3 fixed steps) between the two traces.
                int bestLag = 0; double bestErr = double.MaxValue;
                for (int lag = 0; lag <= 3; lag++)
                {
                    double e = 0; int n = 0;
                    for (int i = 0; i < simRel.Count && i + lag < real.Count; i++) { e = Math.Max(e, (real[i + lag] - simRel[i]).magnitude); n++; }
                    if (n > simRel.Count / 2 && e < bestErr) { bestErr = e; bestLag = lag; }
                }
                float realApex = real.Count > 0 ? real.Max(v => v.y) : 0, simApex = simRel.Count > 0 ? simRel.Max(v => v.y) : 0;
                var realEnd = real.Count > 0 ? real[Math.Min(real.Count - 1, simRel.Count - 1 + bestLag)] : Vector2.zero;
                var simEnd = simRel.Count > 0 ? simRel[simRel.Count - 1] : Vector2.zero;
                Emit(string.Format(Inv, "{{\"kind\":\"calib\",\"name\":\"{0}\",\"ticks\":{1},\"lag\":{2},\"max_err\":{3},\"real_end\":[{4},{5}],\"sim_end\":[{6},{7}],\"real_apex\":{8},\"sim_apex\":{9},\"can_jump\":{10}}}",
                    prog.Key, keys.Count, bestLag, F(bestErr), F(realEnd.x), F(realEnd.y), F(simEnd.x), F(simEnd.y), F(realApex), F(simApex), bp.CanJump ? "true" : "false"));
                using (var w = new StreamWriter(Path.Combine(dir, "calib_" + prog.Key + ".csv")))
                {
                    w.WriteLine("tick,real_dx,real_dy,sim_dx,sim_dy");
                    for (int i = 0; i < Math.Max(real.Count, simRel.Count); i++)
                        w.WriteLine(string.Format(Inv, "{0},{1},{2},{3},{4}", i,
                            i < real.Count ? F(real[i].x) : "", i < real.Count ? F(real[i].y) : "",
                            i < simRel.Count ? F(simRel[i].x) : "", i < simRel.Count ? F(simRel[i].y) : ""));
                }
            }
        }

        // ---------------------------------------------------------------- navigation
        struct Cand { public Node N; public double Cost; public int Kinds; public int Depth; }

        List<Cand> Reachable(Planner pl, Node start, int limit)
        {
            var best = new Dictionary<Node, Cand>();
            var open = new SortedSet<Tuple<double, int, Node>>(Comparer<Tuple<double, int, Node>>.Create((a, b) =>
            {
                int c = a.Item1.CompareTo(b.Item1); if (c != 0) return c;
                c = a.Item2.CompareTo(b.Item2); return c;
            }));
            int seq = 0;
            best[start] = new Cand { N = start, Cost = 0 };
            open.Add(Tuple.Create(0.0, seq++, start));
            var done = new HashSet<Node>();
            while (open.Count > 0 && done.Count < limit)
            {
                var top = open.Min; open.Remove(top);
                var n = top.Item3;
                if (!done.Add(n)) continue;
                var cn = best[n];
                foreach (var e in pl.Edges(n))
                {
                    double c = cn.Cost + e.Cost;
                    Cand old;
                    if (best.TryGetValue(e.End, out old) && old.Cost <= c) continue;
                    best[e.End] = new Cand { N = e.End, Cost = c, Kinds = cn.Kinds | (1 << e.Kind), Depth = cn.Depth + 1 };
                    open.Add(Tuple.Create(c, seq++, e.End));
                }
            }
            return done.Select(n => best[n]).ToList();
        }

        IEnumerator Navigate()
        {
            int count = 12;
            int.TryParse(Environment.GetEnvironmentVariable("CUNAV_NAV_TRIALS") ?? "12", out count);
            var rng = new System.Random(1234);
            int lastRun = 0;
            for (int t = 0; t < count; t++)
            {
                if (t - lastRun >= 8) { Emit("{\"kind\":\"nav\",\"trial\":" + t + ",\"error\":\"stopping: no testable destinations for 8 tries\"}"); yield break; }
                yield return Settle();
                if (G.BlockingReason(true) != null) { Emit("{\"kind\":\"nav\",\"trial\":" + t + ",\"error\":\"" + G.BlockingReason(true) + "\"}"); yield break; }
                var feet = G.FeetWorld();
                var probeGoal = feet + new Vector2(t % 2 == 0 ? 30f : -30f, 0f);
                var grid = WorldSampler.Sample(G, probeGoal);
                var pl = new Planner(grid, G.ReadBody(), new NavSettings());
                var o = G.ReadObs();
                var start = pl.RestNode(o.X, o.Y, o.Climbing, o.Crouch > 0.5);
                if (start == null)
                {
                    // Standing in liquid: enumerate destinations the way the agent escapes.
                    pl = new Planner(grid, G.ReadBody(), new NavSettings { MaxHazard = NavAgent.LiquidHazard });
                    start = pl.RestNode(o.X, o.Y, o.Climbing, o.Crouch > 0.5);
                }
                if (start == null)
                {
                    Emit(string.Format(Inv, "{{\"kind\":\"nav\",\"trial\":{0},\"error\":\"no start node\",\"obs\":[{1},{2},{3},{4}],\"grounded\":{5},\"climbing\":{6},\"crouch\":{7}}}",
                        t, F(o.X), F(o.Y), F(o.Vx), F(o.Vy), o.Grounded ? "true" : "false", o.Climbing ? "true" : "false", F(o.Crouch)));
                    DumpGrid("grid_nostart_" + t + ".txt", grid);
                    yield return Wander(); continue;
                }
                var safe = new Planner(grid, G.ReadBody(), new NavSettings());
                var cands = Reachable(pl, start.Value, 1500).Where(c => (Math.Abs(c.N.X - o.X) >= 3 || Math.Abs(c.N.Y - o.Y) >= 2) && safe.Valid(c.N)).ToList();
                if (cands.Count == 0)
                {
                    Emit(string.Format(Inv, "{{\"kind\":\"nav\",\"trial\":{0},\"error\":\"no reachable destinations\",\"start\":\"{1}\",\"reachable\":{2},\"obs\":[{3},{4}]}}",
                        t, start.Value, Reachable(pl, start.Value, 1500).Count, F(o.X), F(o.Y)));
                    DumpGrid("grid_nodest_" + t + ".txt", grid);
                    yield return Wander(); continue;
                }
                // Prefer destinations whose route uses a movement kind we have tested least.
                int want = new[] { EdgeKind.Jump, EdgeKind.Drop, EdgeKind.ClimbMove, EdgeKind.Step, EdgeKind.Walk, EdgeKind.Crawl }[t % 6];
                var pool = cands.Where(c => (c.Kinds & (1 << want)) != 0 && c.Depth >= 2).ToList();
                if (pool.Count == 0) pool = cands.Where(c => c.Depth >= 2).ToList();
                if (pool.Count == 0) pool = cands;
                pool = pool.OrderByDescending(c => c.Cost).Take(Math.Max(1, pool.Count / 2)).ToList();
                var goal = pool[rng.Next(pool.Count)];
                var gWorld = G.FromBlock(goal.N.X, goal.N.Y + (goal.N.Mode == Node.Crouch ? 1.0 : 2.0));
                yield return RunNav(t, gWorld, goal, want, grid);
                lastRun = t + 1;
            }
        }

        int wanders;

        IEnumerator Wander()
        {
            // Move somewhere else when the current spot offers nothing to test:
            // alternate directions, with and without jumping.
            int[] acts = { 2, 1, 5, 4, 6 };
            int a = acts[wanders++ % acts.Length];
            for (int i = 0; i < 45; i++) { NavigatorPlugin.TestKeys = Actions.All[a]; yield return new WaitForFixedUpdate(); }
            NavigatorPlugin.TestKeys = null;
        }

        IEnumerator RunNav(int t, Vector2 goalWorld, Cand goal, int want, Grid grid)
        {
            var traceName = "nav_" + t + ".csv";
            var trace = new StreamWriter(Path.Combine(dir, traceName));
            trace.WriteLine("t,x,y,vx,vy,grounded,climbing,action");
            plugin.Trials.Trace = trace;
            var o0 = G.ReadObs();
            float t0 = Time.time;
            plugin.SetDestinationWorld(goalWorld);
            var agent = plugin.Agent;
            int plannedTicks = 0, jumpsPlanned = 0;
            float timeout = 60f;
            while (agent.Active && Time.time - t0 < timeout)
            {
                if (plannedTicks == 0 && agent.Route != null) { plannedTicks = agent.Route.Sum(e => e.Ticks); jumpsPlanned = agent.Route.Count(e => e.Kind == EdgeKind.Jump || e.Kind == EdgeKind.Dismount); }
                yield return new WaitForFixedUpdate();
            }
            if (agent.Active) plugin.CancelNavigation("trial timeout");
            plugin.Trials.Trace = null;
            trace.Close();
            yield return Settle();
            var o = G.ReadObs();
            double ex = o.X - goal.N.X, ey = o.Y - goal.N.Y;
            Emit(string.Format(Inv, "{{\"kind\":\"nav\",\"trial\":{0},\"focus_kind\":\"{1}\",\"status\":\"{2}\",\"reason\":\"{3}\",\"seconds\":{4},\"planned_seconds\":{5},\"start\":[{6},{7}],\"goal\":[{8},{9}],\"end\":[{10},{11}],\"err_x\":{12},\"err_y\":{13},\"route_kinds\":\"{14}\",\"replans\":{15},\"planned_jumps\":{16},\"trace\":\"{17}\",\"controller\":\"{18}\"}}",
                t, EdgeKind.Names[want], agent.Status, agent.Reason, F(Time.time - t0), F(plannedTicks * 0.02), F(o0.X), F(o0.Y), F(goal.N.X), F(goal.N.Y), F(o.X), F(o.Y), F(ex), F(ey),
                string.Join("+", Enumerable.Range(0, EdgeKind.Names.Length).Where(k => (goal.Kinds & (1 << k)) != 0).Select(k => EdgeKind.Names[k]).ToArray()),
                agent.Replans, jumpsPlanned, traceName, agent.Policy == null ? "deterministic" : "learned"));
            DumpGrid("grid_nav_" + t + ".txt", grid);
        }

        // ---------------------------------------------------------------- safety
        // Run last in an isolated batch profile. Never auto-clear a latched stop.
        IEnumerator StopTrial()
        {
            yield return Settle();
            var target = FarTarget();
            if (!target.HasValue) { Emit(@"{""kind"":""safety"",""test"":""stop"",""error"":""no target""}"); yield break; }
            plugin.SetDestinationWorld(target.Value);
            float start = Time.unscaledTime;
            while (!NavigatorPlugin.Virtual.Any && Time.unscaledTime - start < 3) yield return null;
            bool moving = NavigatorPlugin.Virtual.Any;
            var runtime = CUNeural.Runtime.Input.ArbitrationRuntime.Shared;
            runtime.EmergencyStop.Engage(Time.unscaledTime, "batch stop trial");
            yield return null;
            yield return null;
            bool pass = moving && runtime.EmergencyStop.Engaged && !NavigatorPlugin.Virtual.Any &&
                plugin.Status == NavStatus.Cancelled;
            Emit(@"{""kind"":""safety"",""test"":""stop"",""pass"":" + (pass ? "true" : "false") + "}");
        }

        IEnumerator Safety()
        {
            // a) cancel button mid-route releases every key and stops the character
            yield return Settle();
            var target = FarTarget();
            if (target.HasValue)
            {
                plugin.SetDestinationWorld(target.Value);
                float t0 = Time.time;
                while (plugin.Agent.Status != NavStatus.Moving && Time.time - t0 < 3f) yield return new WaitForFixedUpdate();
                for (int i = 0; i < 25; i++) yield return new WaitForFixedUpdate();
                plugin.CancelNavigation("cancel button");
                yield return new WaitForFixedUpdate();
                var keys = NavigatorPlugin.Virtual;
                for (int i = 0; i < 60; i++) yield return new WaitForFixedUpdate();
                var o = G.ReadObs();
                Emit(string.Format(Inv, "{{\"kind\":\"safety\",\"test\":\"cancel\",\"status\":\"{0}\",\"keys_after\":\"{1}\",\"vx_after_1_2s\":{2},\"pass\":{3}}}",
                    plugin.Status, keys, F(o.Vx), (plugin.Status == NavStatus.Cancelled && !keys.Any && Math.Abs(o.Vx) < 0.5) ? "true" : "false"));
            }
            else Emit("{\"kind\":\"safety\",\"test\":\"cancel\",\"error\":\"no target\"}");

            // b) pausing the game mid-route stops navigation and releases keys
            yield return Settle();
            target = FarTarget();
            if (target.HasValue)
            {
                plugin.SetDestinationWorld(target.Value);
                for (int i = 0; i < 25; i++) yield return new WaitForFixedUpdate();
                bool paused = false;
                try { PauseHandler.TogglePause(); paused = PauseHandler.paused; } catch (Exception e) { log.LogWarning("pause toggle failed: " + e.Message); }
                for (int i = 0; i < 10; i++) yield return null;
                var st = plugin.Status; var reason = plugin.Reason; var keys = NavigatorPlugin.Virtual;
                if (PauseHandler.paused) { try { PauseHandler.TogglePause(); } catch { } }
                for (int i = 0; i < 10; i++) yield return null;
                Emit(string.Format(Inv, "{{\"kind\":\"safety\",\"test\":\"pause\",\"paused\":{0},\"status\":\"{1}\",\"reason\":\"{2}\",\"keys_after\":\"{3}\",\"pass\":{4}}}",
                    paused ? "true" : "false", st, reason, keys, (paused && st == NavStatus.Cancelled && !keys.Any) ? "true" : "false"));
            }

            // c) a destination inside solid ground far away: reported unreachable, no input
            yield return Settle();
            var feet = G.FeetWorld();
            var deep = feet + new Vector2(6f, -40f);
            plugin.SetDestinationWorld(deep);
            float t1 = Time.time;
            bool anyKey = false;
            while (plugin.Agent.Active && Time.time - t1 < 5f) { anyKey |= NavigatorPlugin.Virtual.Any; yield return new WaitForFixedUpdate(); }
            Emit(string.Format(Inv, "{{\"kind\":\"safety\",\"test\":\"unreachable\",\"status\":\"{0}\",\"reason\":\"{1}\",\"pressed_keys\":{2},\"pass\":{3}}}",
                plugin.Status, plugin.Reason, anyKey ? "true" : "false", (plugin.Status == NavStatus.Unreachable && !anyKey) ? "true" : "false"));
            if (plugin.Agent.Active) plugin.CancelNavigation();
        }

        Vector2? FarTarget()
        {
            var grid = WorldSampler.Sample(G, G.FeetWorld());
            var pl = new Planner(grid, G.ReadBody(), new NavSettings());
            var o = G.ReadObs();
            var s = pl.RestNode(o.X, o.Y, o.Climbing, o.Crouch > 0.5);
            if (s == null) return null;
            var c = Reachable(pl, s.Value, 1500).Where(x => x.N.Mode == Node.Stand).OrderByDescending(x => Math.Abs(x.N.X - o.X)).FirstOrDefault();
            if (Math.Abs(c.N.X - o.X) < 6) return null;
            return G.FromBlock(c.N.X, c.N.Y + 2.0);
        }

        void DumpGrid(string name, Grid g)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Format(Inv, "# ox={0} oy={1} w={2} h={3} origin=({4},{5}) rows top->bottom; #=solid H=climb ^=hazard ~=liquid", g.Ox, g.Oy, g.Width, g.Height, F(G.OriginX), F(G.OriginY)));
            for (int y = g.Oy + g.Height - 1; y >= g.Oy; y--)
            {
                for (int x = g.Ox; x < g.Ox + g.Width; x++)
                    sb.Append(g.IsSolid(x, y) ? '#' : g.HazardAt(x, y) >= 1 ? '^' : g.HazardAt(x, y) > 0 ? '~' : g.IsClimbable(x, y) ? 'H' : '.');
                sb.AppendLine();
            }
            File.WriteAllText(Path.Combine(dir, name), sb.ToString());
        }
    }
}
