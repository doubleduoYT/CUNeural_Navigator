// Runs the C# navigator core against tests/fixtures/parity.json (written by the
// Python reference) and against an exported policy, if given. Exit code 0 = pass.
//   mono NavCoreTests.exe tests/fixtures/parity.json [policy.json policy_check.json]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUNeural.Navigator.Core;

static class ParityTests
{
    static int failures, checks;

    static void Check(bool ok, string what)
    {
        checks++;
        if (!ok) { failures++; Console.WriteLine("FAIL: " + what); }
    }

    static bool Close(double a, double b, double tol = 1e-9) { return Math.Abs(a - b) <= tol * Math.Max(1.0, Math.Abs(b)); }
    static double D(object o) { return o is bool ? ((bool)o ? 1.0 : 0.0) : (double)o; }
    static List<object> L(object o) { return (List<object>)o; }
    static Dictionary<string, object> M(object o) { return (Dictionary<string, object>)o; }
    static Node N(object o) { var l = L(o); return new Node((int)D(l[0]), (int)D(l[1]), (int)D(l[2])); }

    static Grid GridOf(Dictionary<string, object> d)
    {
        var org = L(d["origin"]);
        var g = new Grid((int)D(d["width"]), (int)D(d["height"]), (int)D(org[0]), (int)D(org[1]));
        string solid = (string)d["solid"], climb = (string)d["climb"];
        var hz = L(d["hazard"]);
        for (int i = 0; i < solid.Length; i++)
        {
            g.Solid[i] = (byte)(solid[i] == '1' ? 1 : 0);
            g.Climb[i] = (byte)(climb[i] == '1' ? 1 : 0);
            g.Hazard[i] = (float)D(hz[i]);
        }
        return g;
    }

    static BodyParams BodyOf(Dictionary<string, object> d)
    {
        return new BodyParams
        {
            Gravity = D(d["gravity"]), JumpSpeed = D(d["jump_speed"]), LegMult = D(d["leg_mult"]), MaxSpeed = D(d["max_speed"]),
            RunSpeed = D(d["run_speed"]), MoveForce = D(d["move_force"]), Mass = D(d["mass"]), Slowdown = D(d["slowdown"]),
            Width = D(d["width"]), Height = D(d["height"]), Dt = D(d["dt"]), CanJump = (bool)d["can_jump"],
            Coyote = D(d["coyote"]), JumpCooldown = D(d["jump_cooldown"]), ClimbSpeed = D(d["climb_speed"]),
        };
    }

    static int Main(string[] args)
    {
        var frames = new InputFrames();
        frames.Sample(10, new Keys { Left = true, Jump = true });
        frames.Sample(10, Keys.None);
        Check(frames.Current.Jump && !frames.Previous.Any, "stable input edges");
        frames.Release(10);
        frames.Sample(10, new Keys { Right = true });
        Check(!frames.Current.Any && frames.Previous.Left, "same-frame cancellation");
        frames.Sample(11, Keys.None);
        Check(!frames.Current.Any && !frames.Previous.Any, "no stale input");
        frames.Sample(12, new Keys { Right = true });
        frames.Release(13);
        Check(!frames.Current.Any && frames.Previous.Right, "release before game read");
        var root = M(MiniJson.Parse(File.ReadAllText(args[0])));
        Check((string)root["spec"] == Features.Spec, "feature spec");
        int ci = 0;
        foreach (var co in L(root["cases"]))
        {
            var c = M(co);
            string tag = "case " + ci++ + " level " + D(c["level"]);
            var g = GridOf(M(c["grid"]));
            var body = BodyOf(M(c["body"]));
            var pl = new Planner(g, body, new NavSettings());
            // Planner queries
            foreach (var qo in L(c["queries"]))
            {
                var q = M(qo);
                var r = pl.Plan(N(q["start"]), N(q["goal"]));
                if (q["route"] == null) { Check(r == null, tag + " expected unreachable"); continue; }
                var exp = L(q["route"]);
                Check(r != null && r.Count == exp.Count, tag + " route length " + (r == null ? -1 : r.Count) + " vs " + exp.Count);
                if (r == null) continue;
                for (int i = 0; i < Math.Min(r.Count, exp.Count); i++)
                {
                    var e = M(exp[i]);
                    Check(r[i].Start.Equals(N(e["start"])) && r[i].End.Equals(N(e["end"])) && r[i].KindName == (string)e["kind"],
                          tag + " edge " + i + " " + r[i].KindName + r[i].Start + r[i].End + " vs " + e["kind"]);
                    Check(r[i].Ticks == (int)D(e["ticks"]) && Close(r[i].Cost, D(e["cost"]), 1e-5), tag + " edge cost " + i);
                    var prog = L(e["program"]);
                    Check(prog.Count == r[i].Program.Length && prog.Select((p, j) => (int)D(L(p)[0]) == r[i].Program[j][0] && (int)D(L(p)[1]) == r[i].Program[j][1]).All(b => b),
                          tag + " edge program " + i);
                }
                Check(pl.Expansions == (int)D(q["expansions"]), tag + " expansions " + pl.Expansions + " vs " + D(q["expansions"]));
            }
            // Physics trace
            var tr = M(c["trace"]);
            var st = Physics.Settle(g, body, pl.StartState(N(tr["start"])));
            var acts = L(tr["actions"]); var states = L(tr["states"]);
            bool traceOk = true;
            for (int i = 0; i < acts.Count; i++)
            {
                Physics.Step(g, body, st, Actions.All[(int)D(acts[i])]);
                var e = L(states[i]);
                if (!(Close(st.X, D(e[0])) && Close(st.Y, D(e[1])) && Close(st.Vx, D(e[2])) && Close(st.Vy, D(e[3])) &&
                      (st.Grounded ? 1 : 0) == (int)D(e[4]) && (st.Climbing ? 1 : 0) == (int)D(e[5]) && Close(st.Crouch, D(e[6]))))
                { traceOk = false; Check(false, tag + " physics tick " + i + string.Format(" got ({0},{1},{2},{3})", st.X, st.Y, st.Vx, st.Vy)); break; }
            }
            Check(traceOk, tag + " physics trace");
            // Agent run
            var ag = M(c["agent"]);
            var agent = new NavAgent(g, body, new NavSettings());
            st = Physics.Settle(g, body, pl.StartState(N(ag["start"])));
            var gxy = L(ag["goal_xy"]);
            agent.SetGoal(D(gxy[0]), D(gxy[1]));
            var keys = L(ag["keys"]);
            bool keysOk = true;
            float[] f20 = null;
            for (int t = 0; t < 1500; t++)
            {
                var k = agent.Tick(Obs.Of(st));
                if (t >= keys.Count || Actions.Index(k) != (int)D(keys[t])) { keysOk = false; Check(false, tag + " agent key at tick " + t); break; }
                if (!agent.Active) break;
                if (t == 20)
                    f20 = Features.Build(g, body, Obs.Of(st), agent.Follower.Route, agent.Follower.I, agent.GoalX, agent.GoalY, Actions.Index(k), st.Cooldown);
                Physics.Step(g, body, st, k);
            }
            Check(keysOk, tag + " agent keys");
            Check(agent.Status.ToString().ToLowerInvariant() == (string)ag["status"], tag + " agent status " + agent.Status + " vs " + ag["status"]);
            var fin = L(ag["final"]);
            Check(Close(st.X, D(fin[0])) && Close(st.Y, D(fin[1])), tag + " agent final position");
            if (ag["features_t20"] != null)
            {
                var ef = L(ag["features_t20"]);
                Check(f20 != null && f20.Length == ef.Count && ef.Select((v, i) => Math.Abs(f20[i] - D(v)) < 1e-5).All(b => b), tag + " features");
            }
            var gn = M(c["goal_node"]);
            var gl = L(gn["xy"]);
            var got = pl.GoalNode(D(gl[0]), D(gl[1]));
            Check(gn["node"] == null ? got == null : (got != null && got.Value.Equals(N(gn["node"]))), tag + " goal node " + got);
        }
        // Policy parity (optional)
        if (args.Length >= 3)
        {
            var pol = new MlpPolicy(File.ReadAllText(args[1]));
            var chk = M(MiniJson.Parse(File.ReadAllText(args[2])));
            var xs = L(chk["inputs"]); var ys = L(chk["logits"]);
            double maxErr = 0; int argmaxOk = 0;
            for (int i = 0; i < xs.Count; i++)
            {
                var x = L(xs[i]).Select(v => (float)D(v)).ToArray();
                var z = pol.Logits(x); var ez = L(ys[i]);
                for (int j = 0; j < z.Length; j++) maxErr = Math.Max(maxErr, Math.Abs(z[j] - D(ez[j])));
                int am = 0; for (int j = 1; j < ez.Count; j++) if (D(ez[j]) > D(ez[am])) am = j;
                if (pol.Act(x) == am) argmaxOk++;
            }
            Console.WriteLine("policy parity: max |logit diff| = " + maxErr.ToString("G4") + ", argmax agree " + argmaxOk + "/" + xs.Count);
            Check(maxErr < 1e-4, "policy logits");
            Check(argmaxOk == xs.Count, "policy argmax");
        }
        Console.WriteLine((failures == 0 ? "PASS" : "FAIL") + ": " + (checks - failures) + "/" + checks + " checks");
        return failures == 0 ? 0 : 1;
    }
}
