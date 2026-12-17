// CUNeural Navigator core: observation features (nav-obs-v1) and MLP policy runtime.
// Mirrors navigator/features.py and navigator/export.py (JSON weights).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CUNeural.Navigator.Core
{
    public static class Features
    {
        public const string Spec = "nav-obs-v1";
        public const int WinLeft = 4, WinRight = 4, WinDown = 3, WinUp = 7;
        public const int WinW = WinLeft + WinRight + 1, WinH = WinDown + WinUp + 1;
        public static readonly int NKinds = EdgeKind.Names.Length, NActions = Actions.All.Length;
        public static readonly int Dim = 2 + 3 + 2 + 2 + 2 + 2 + NKinds + 3 + WinW * WinH + NActions;

        static double Clip(double v) { return v < -2.0 ? -2.0 : v > 2.0 ? 2.0 : v; }

        public static float[] Build(Grid grid, BodyParams body, Obs s, List<Edge> route, int idx, double gx, double gy, int prevAction, double cooldown)
        {
            var o = new List<double>(Dim)
            {
                Clip(s.Vx / 25.0), Clip(s.Vy / 30.0), s.Grounded ? 1.0 : 0.0, s.Climbing ? 1.0 : 0.0, s.Crouch
            };
            Edge e0 = route != null && idx < route.Count ? route[idx] : null;
            Edge e1 = route != null && idx + 1 < route.Count ? route[idx + 1] : null;
            foreach (var e in new[] { e0, e1 })
            {
                if (e == null) { o.Add(0.0); o.Add(0.0); }
                else { o.Add(Clip((e.End.Hx * 0.5 - s.X) / 8.0)); o.Add(Clip((e.End.Y - s.Y) / 8.0)); }
            }
            if (e0 == null) { o.Add(0.0); o.Add(0.0); }
            else { o.Add(Clip((e0.Start.Hx * 0.5 - s.X) / 4.0)); o.Add(Clip((e0.Start.Y - s.Y) / 4.0)); }
            o.Add(Clip((gx - s.X) / 32.0)); o.Add(Clip((gy - s.Y) / 32.0));
            for (int k = 0; k < NKinds; k++) o.Add(e0 != null && e0.Kind == k ? 1.0 : 0.0);
            o.Add(body.LegMult); o.Add(body.CanJump ? 1.0 : 0.0); o.Add(cooldown > 0 ? 1.0 : 0.0);
            int cx = (int)Math.Floor(s.X), cy = (int)Math.Floor(s.Y + 1e-6);
            for (int dy = -WinDown; dy <= WinUp; dy++)
                for (int dx = -WinLeft; dx <= WinRight; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    double v = grid.IsSolid(x, y) ? 1.0 : grid.HazardAt(x, y) > 0 ? -1.0 : grid.IsClimbable(x, y) ? 0.5 : 0.0;
                    o.Add(v);
                }
            for (int a = 0; a < NActions; a++) o.Add(a == prevAction ? 1.0 : 0.0);
            if (o.Count != Dim) throw new InvalidOperationException("feature size " + o.Count + " != " + Dim);
            var r = new float[Dim];
            for (int i = 0; i < Dim; i++) r[i] = (float)o[i];
            return r;
        }
    }

    /// Dense MLP (tanh hidden layers, linear logits) loaded from the JSON written by
    /// scripts/export_policy.py. Computes in float32 like the ONNX export.
    public sealed class MlpPolicy
    {
        public readonly string ObsSpec;
        readonly List<float[,]> w = new List<float[,]>();
        readonly List<float[]> b = new List<float[]>();
        readonly List<string> act = new List<string>();
        public int InputDim { get { return w[0].GetLength(1); } }
        public int OutputDim { get { return w[w.Count - 1].GetLength(0); } }

        public MlpPolicy(string json)
        {
            var root = (Dictionary<string, object>)MiniJson.Parse(json);
            ObsSpec = (string)root["obs_spec"];
            foreach (Dictionary<string, object> layer in (List<object>)root["layers"])
            {
                var W = (List<object>)layer["W"];
                int rows = W.Count, cols = ((List<object>)W[0]).Count;
                var m = new float[rows, cols];
                for (int i = 0; i < rows; i++)
                {
                    var row = (List<object>)W[i];
                    for (int j = 0; j < cols; j++) m[i, j] = (float)(double)row[j];
                }
                var B = (List<object>)layer["b"];
                var v = new float[B.Count];
                for (int i = 0; i < v.Length; i++) v[i] = (float)(double)B[i];
                w.Add(m); b.Add(v); act.Add((string)layer["act"]);
            }
            if (ObsSpec != Features.Spec || InputDim != Features.Dim || OutputDim != Features.NActions)
                throw new InvalidOperationException("policy is not compatible with " + Features.Spec);
        }

        public float[] Logits(float[] x)
        {
            float[] h = x;
            for (int l = 0; l < w.Count; l++)
            {
                var W = w[l]; var B = b[l];
                int rows = W.GetLength(0), cols = W.GetLength(1);
                var o = new float[rows];
                for (int i = 0; i < rows; i++)
                {
                    float s = B[i];
                    for (int j = 0; j < cols; j++) s += W[i, j] * h[j];
                    o[i] = act[l] == "tanh" ? (float)Math.Tanh(s) : s;
                }
                h = o;
            }
            return h;
        }

        public int Act(float[] x)
        {
            var z = Logits(x);
            int best = 0;
            for (int i = 1; i < z.Length; i++) if (z[i] > z[best]) best = i;
            return best;
        }
    }

    /// Learned local controller with the deterministic follower as a guard: the
    /// follower still owns route progress (edge advancement, replanning, stuck
    /// detection); the network chooses the keys.
    public sealed class LearnedPolicy : ILocalPolicy
    {
        readonly MlpPolicy net;
        List<Edge> route;
        int idx;
        public LearnedPolicy(MlpPolicy net) { this.net = net; }

        /// Route index as the training environment advances it (navigator/env.py advance_index).
        public static int Advance(List<Edge> route, int idx, Obs o)
        {
            while (idx < route.Count)
            {
                var e = route[idx];
                bool atRest = (o.Grounded || o.Climbing) && Math.Abs(o.Vy) < 0.5;
                if (atRest && Math.Abs(o.X - e.End.X) < 0.45 && Math.Abs(o.Y - e.End.Y) < 0.3) idx++;
                else break;
            }
            return idx;
        }

        public Keys Decide(NavAgent a, Obs o, Keys followerKeys)
        {
            if (!ReferenceEquals(route, a.Follower.Route)) { route = a.Follower.Route; idx = 0; }
            idx = Advance(route, idx, o);
            // Same goal convention as training: the goal pose, not the clicked point.
            double gx = a.Goal.HasValue ? a.Goal.Value.X : a.GoalX, gy = a.Goal.HasValue ? a.Goal.Value.Y : a.GoalY;
            var x = Features.Build(a.Grid, a.Body, o, route, idx, gx, gy, a.PrevAction, o.Cooldown);
            return Actions.All[net.Act(x)];
        }
    }

    /// Minimal JSON reader (objects, arrays, strings, numbers, true/false/null).
    public static class MiniJson
    {
        public static object Parse(string s) { int i = 0; var v = Value(s, ref i); return v; }

        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>(); i++;
                Ws(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i); var k = (string)Value(s, ref i); Ws(s, ref i); i++; // ':'
                    d[k] = Value(s, ref i); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    i++; return d;
                }
            }
            if (c == '[')
            {
                var l = new List<object>(); i++;
                Ws(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Value(s, ref i)); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    i++; return l;
                }
            }
            if (c == '"')
            {
                var sb = new StringBuilder(); i++;
                while (s[i] != '"')
                {
                    if (s[i] == '\\')
                    {
                        i++;
                        char e = s[i];
                        if (e == 'n') sb.Append('\n'); else if (e == 't') sb.Append('\t');
                        else if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; }
                        else sb.Append(e);
                        i++;
                    }
                    else sb.Append(s[i++]);
                }
                i++; return sb.ToString();
            }
            if (s.Substring(i).StartsWith("true")) { i += 4; return true; }
            if (s.Substring(i, Math.Min(5, s.Length - i)).StartsWith("false")) { i += 5; return false; }
            if (s.Substring(i, Math.Min(4, s.Length - i)).StartsWith("null")) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(st, i - st), CultureInfo.InvariantCulture);
        }
    }
}
