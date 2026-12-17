// CUNeural Navigator core: synthetic body physics on a block grid.
// C# port of navigator/physics.py (same algorithm, same constants; parity is
// tested against fixtures written by the Python implementation).
// No Unity or game references: this file builds and runs on plain Mono/.NET.
using System;
using System.Collections.Generic;

namespace CUNeural.Navigator.Core
{
    public sealed class BodyParams
    {
        public double Gravity = 55.0, JumpSpeed = 26.0, LegMult = 0.955, MaxSpeed = 25.0, RunSpeed = 23.9;
        public double MoveForce = 4000.0, Mass = 49.28, Slowdown = 0.2, Width = 1.6, Height = 5.0, Dt = 0.02;
        public bool CanJump = true;
        public double Coyote = 0.11, JumpCooldown = 0.25, ClimbSpeed = 12.0;

        public double JumpVelocity { get { return LegMult * JumpSpeed; } }
        public double Accel { get { return MoveForce * LegMult / Mass; } }
        public double CrouchHeight { get { return Height * 0.5; } }
        public double SafeImpact { get { return JumpSpeed; } }
        public double RagdollImpact { get { return Math.Max(2.0 * JumpVelocity, 1.5 * JumpSpeed); } }

        public BodyParams Clone() { return (BodyParams)MemberwiseClone(); }

        public bool SameAs(BodyParams o)
        {
            return o != null && Gravity == o.Gravity && JumpSpeed == o.JumpSpeed && LegMult == o.LegMult &&
                   MaxSpeed == o.MaxSpeed && RunSpeed == o.RunSpeed && MoveForce == o.MoveForce && Mass == o.Mass &&
                   Slowdown == o.Slowdown && Width == o.Width && Height == o.Height && Dt == o.Dt && CanJump == o.CanJump;
        }

        /// Same movement ability within a relative tolerance (live values drift slowly with
        /// hunger, weight and temperature; replanning for a 1% change only wastes time).
        public bool Close(BodyParams o, double tol = 0.03)
        {
            return o != null && CanJump == o.CanJump && Rel(JumpVelocity, o.JumpVelocity, tol) && Rel(RunSpeed, o.RunSpeed, tol) &&
                   Rel(Accel, o.Accel, tol) && Rel(Gravity, o.Gravity, tol) && Rel(Height, o.Height, tol) && Rel(Width, o.Width, tol);
        }

        static bool Rel(double a, double b, double tol) { return Math.Abs(a - b) <= tol * Math.Max(1e-6, Math.Max(Math.Abs(a), Math.Abs(b))); }
    }

    public struct Keys : IEquatable<Keys>
    {
        public bool Left, Right, Up, Down, Jump;
        public Keys(bool left, bool right, bool up, bool down, bool jump) { Left = left; Right = right; Up = up; Down = down; Jump = jump; }
        public int Mx { get { return (Right ? 1 : 0) - (Left ? 1 : 0); } }
        public int My { get { return (Up ? 1 : 0) - (Down ? 1 : 0); } }
        public bool Any { get { return Left || Right || Up || Down || Jump; } }
        public bool Equals(Keys o) { return Left == o.Left && Right == o.Right && Up == o.Up && Down == o.Down && Jump == o.Jump; }
        public override bool Equals(object o) { return o is Keys && Equals((Keys)o); }
        public override int GetHashCode() { return (Left ? 1 : 0) | (Right ? 2 : 0) | (Up ? 4 : 0) | (Down ? 8 : 0) | (Jump ? 16 : 0); }
        public static readonly Keys None = new Keys();
        public override string ToString() { return Actions.Names[Actions.Index(this)]; }
    }

    public static class Actions
    {
        public static readonly Keys[] All =
        {
            new Keys(false, false, false, false, false), new Keys(true, false, false, false, false),
            new Keys(false, true, false, false, false), new Keys(false, false, false, false, true),
            new Keys(true, false, false, false, true), new Keys(false, true, false, false, true),
            new Keys(false, false, true, false, false), new Keys(false, false, false, true, false),
            new Keys(true, false, false, true, false), new Keys(false, true, false, true, false),
        };
        public static readonly string[] Names = { "idle", "left", "right", "jump", "left_jump", "right_jump", "up", "down", "crouch_left", "crouch_right" };
        public static int Index(Keys k)
        {
            for (int i = 0; i < All.Length; i++) if (All[i].Equals(k)) return i;
            throw new ArgumentException("keys not in action set");
        }
    }

    public sealed class Grid
    {
        public const double Eps = 1e-6;
        public readonly int Width, Height, Ox, Oy;
        public readonly byte[] Solid, Climb;
        public readonly float[] Hazard;

        public Grid(int width, int height, int ox = 0, int oy = 0)
        {
            Width = width; Height = height; Ox = ox; Oy = oy;
            Solid = new byte[width * height]; Climb = new byte[width * height]; Hazard = new float[width * height];
        }

        int I(int x, int y)
        {
            x -= Ox; y -= Oy;
            return (x >= 0 && x < Width && y >= 0 && y < Height) ? y * Width + x : -1;
        }

        public bool InBounds(int x, int y) { return I(x, y) >= 0; }
        public bool IsSolid(int x, int y) { int i = I(x, y); return i < 0 || Solid[i] != 0; }
        public bool IsClimbable(int x, int y) { int i = I(x, y); return i >= 0 && Climb[i] != 0; }
        public double HazardAt(int x, int y) { int i = I(x, y); return i < 0 ? 0.0 : Hazard[i]; }

        public void Set(int x, int y, bool? solid = null, bool? climb = null, double? hazard = null)
        {
            int i = I(x, y);
            if (i < 0) throw new IndexOutOfRangeException();
            if (solid.HasValue) Solid[i] = (byte)(solid.Value ? 1 : 0);
            if (climb.HasValue) Climb[i] = (byte)(climb.Value ? 1 : 0);
            if (hazard.HasValue) Hazard[i] = (float)hazard.Value;
        }

        public bool BoxHits(double x0, double y0, double x1, double y1)
        {
            int cy0 = (int)Math.Floor(y0 + Eps), cy1 = (int)Math.Floor(y1 - Eps);
            int cx0 = (int)Math.Floor(x0 + Eps), cx1 = (int)Math.Floor(x1 - Eps);
            for (int cy = cy0; cy <= cy1; cy++)
                for (int cx = cx0; cx <= cx1; cx++)
                    if (IsSolid(cx, cy)) return true;
            return false;
        }

        public double BoxHazard(double x0, double y0, double x1, double y1)
        {
            double h = 0.0;
            int cy0 = (int)Math.Floor(y0 + Eps), cy1 = (int)Math.Floor(y1 - Eps);
            int cx0 = (int)Math.Floor(x0 + Eps), cx1 = (int)Math.Floor(x1 - Eps);
            for (int cy = cy0; cy <= cy1; cy++)
                for (int cx = cx0; cx <= cx1; cx++)
                    h = Math.Max(h, HazardAt(cx, cy));
            return h;
        }

        /// Centre x of a climbable column within 1 block of x overlapping [y0, y1], or NaN.
        public double ClimbColumn(double x, double y0, double y1)
        {
            double best = double.NaN;
            int fx = (int)Math.Floor(x);
            int[] order = { fx, fx - 1, fx + 1 };
            int cy0 = (int)Math.Floor(y0 + Eps), cy1 = (int)Math.Floor(y1 - Eps);
            foreach (int cx in order)
                for (int cy = cy0; cy <= cy1; cy++)
                    if (IsClimbable(cx, cy))
                    {
                        double d = Math.Abs(cx + 0.5 - x);
                        if (d < 1.0 && (double.IsNaN(best) || d < Math.Abs(best - x))) best = cx + 0.5;
                    }
            return best;
        }
    }

    public sealed class BodyState
    {
        public double X, Y, Vx, Vy, SinceGrounded, Cooldown, Crouch, ClimbX, ClimbV, Time;
        public bool Grounded, EndedJump, WantsJump, PrevJump, Climbing;
        public double LandedSpeed, HazardLevel;
        public bool Jumped, Bumped;

        public BodyState(double x, double y) { X = x; Y = y; }
        public BodyState Copy() { return (BodyState)MemberwiseClone(); }
    }

    public static class Physics
    {
        const double Eps = Grid.Eps;

        public static double BodyHeight(BodyParams p, BodyState s) { return p.Height + (p.CrouchHeight - p.Height) * s.Crouch; }

        static bool Support(Grid g, BodyParams p, double x, double y)
        {
            double hw = p.Width * 0.5;
            return g.BoxHits(x - hw, y - 0.05, x + hw, y);
        }

        public static BodyState Settle(Grid g, BodyParams p, BodyState s) { s.Grounded = Support(g, p, s.X, s.Y); return s; }

        public static void Step(Grid g, BodyParams p, BodyState s, Keys keys)
        {
            double dt = p.Dt;
            s.Jumped = s.Bumped = false;
            s.LandedSpeed = 0.0;
            double hw = p.Width * 0.5;
            int mx = keys.Mx, my = keys.My;

            if (keys.Jump && !s.PrevJump) s.WantsJump = true;
            if (!keys.Jump && s.PrevJump) { s.WantsJump = false; s.EndedJump = true; }
            s.PrevJump = keys.Jump;
            bool crouching = keys.Down;
            double hNow = BodyHeight(p, s);
            if (!s.Climbing && g.BoxHits(s.X - 0.5, s.Y + p.Height * 0.5, s.X + 0.5, s.Y + p.Height)) crouching = true;
            if (s.WantsJump)
            {
                TryJump(g, p, s, mx);
                if (s.Jumped) s.EndedJump = false;
            }
            if (my > 0 && !s.Climbing && s.Cooldown <= 0)
            {
                double cx = g.ClimbColumn(s.X, s.Y, s.Y + hNow);
                if (!double.IsNaN(cx)) { s.Climbing = true; s.ClimbX = cx; s.ClimbV = s.Vy; s.Cooldown = 0.5; }
            }
            double target = (crouching && !s.Climbing) ? 1.0 : 0.0;
            double newCrouch = s.Crouch + (target - s.Crouch) * Math.Min(1.0, dt * 6.0);
            if (newCrouch < s.Crouch)
            {
                double nh = p.Height + (p.CrouchHeight - p.Height) * newCrouch;
                if (g.BoxHits(s.X - hw, s.Y + hNow, s.X + hw, s.Y + nh)) newCrouch = s.Crouch;
            }
            s.Crouch = newCrouch;
            double h = BodyHeight(p, s);
            double vmax = Math.Min(p.RunSpeed, p.MaxSpeed + (p.MaxSpeed * 0.5 - p.MaxSpeed) * s.Crouch);

            if (s.Climbing)
            {
                double cvTarget = my * p.ClimbSpeed * p.LegMult;
                s.ClimbV += (cvTarget - s.ClimbV) * Math.Min(1.0, dt * 7.0);
                s.Vx = 0.0; s.Vy = s.ClimbV;
                double nx = s.ClimbX, ny = s.Y + s.ClimbV * dt;
                if (double.IsNaN(g.ClimbColumn(nx, ny, ny + h)))
                {
                    if (s.ClimbV > 0) { ny = s.Y; s.ClimbV = 0.0; }
                    else s.Climbing = false;
                }
                if (!g.BoxHits(nx - hw, ny, nx + hw, ny + h)) { s.X = nx; s.Y = ny; }
                else s.ClimbV = 0.0;
                if (s.Climbing && Support(g, p, s.X, s.Y) && my < 0) s.Climbing = false;
                s.Grounded = s.Climbing ? false : Support(g, p, s.X, s.Y);
            }
            else
            {
                if (s.Grounded && s.Vy < 1.0) s.EndedJump = false;
                double gs = (s.Vy > 0 && s.EndedJump && my != 1 && s.Vy <= p.JumpSpeed) ? 2.5 : 1.0;
                if (s.Vx < vmax && mx > 0) s.Vx += p.Accel * dt;
                if (s.Vx > -vmax && mx < 0) s.Vx -= p.Accel * dt;
                if (s.Grounded) s.Vx = Math.Max(-vmax, Math.Min(vmax, s.Vx));
                if (mx == 0 || (mx > 0 && 0 > s.Vx) || (mx < 0 && 0 < s.Vx))
                    s.Vx *= 1.0 - p.Slowdown * p.LegMult * (s.Grounded ? 1.0 : 0.5);
                StepUp(g, p, s, mx, h);
                s.Vy -= p.Gravity * gs * dt;
                Move(g, p, s, h);
            }
            s.Cooldown -= dt;
            s.SinceGrounded = s.Grounded ? 0.0 : s.SinceGrounded + dt;
            s.HazardLevel = g.BoxHazard(s.X - hw, s.Y, s.X + hw, s.Y + h);
            s.Time += dt;
        }

        static void TryJump(Grid g, BodyParams p, BodyState s, int mx)
        {
            if (!p.CanJump || s.Cooldown > 0) return;
            if (s.Grounded || s.Climbing || s.SinceGrounded <= p.Coyote)
            {
                s.Cooldown = p.JumpCooldown;
                if (s.Climbing) { s.Climbing = false; s.Vx = mx * p.RunSpeed * 0.5; }
                s.Vy = p.JumpVelocity;
                s.Grounded = false;
                s.Jumped = true;
                s.WantsJump = false;
            }
        }

        static void StepUp(Grid g, BodyParams p, BodyState s, int mx, double h)
        {
            if (mx == 0 || !s.Grounded) return;
            double hw = p.Width * 0.5;
            double probe = s.X + mx * (hw + 0.1);
            if (!g.BoxHits(Math.Min(s.X, probe), s.Y, Math.Max(s.X, probe), s.Y + 1.0)) return;
            double top = Math.Floor(s.Y + Eps) + 1.0;
            if (top - s.Y > 1.0 + Eps) return;
            double nx = s.X + mx * 0.25;
            if (!g.BoxHits(nx - hw, top, nx + hw, top + h)) { s.Y = top; s.X = nx; }
        }

        static void Move(Grid g, BodyParams p, BodyState s, double h)
        {
            double hw = p.Width * 0.5;
            double dx = s.Vx * p.Dt;
            if (dx != 0.0)
            {
                double nx = s.X + dx;
                if (g.BoxHits(nx - hw, s.Y, nx + hw, s.Y + h))
                {
                    if (dx > 0) nx = Math.Floor(nx + hw - Eps) - hw;
                    else nx = Math.Floor(nx - hw + Eps) + 1 + hw;
                    if (g.BoxHits(nx - hw, s.Y, nx + hw, s.Y + h)) nx = s.X;
                    s.Vx = 0.0;
                    s.Bumped = true;
                }
                s.X = nx;
            }
            double dy = s.Vy * p.Dt;
            bool wasGrounded = s.Grounded;
            if (dy != 0.0)
            {
                double ny = s.Y + dy;
                if (g.BoxHits(s.X - hw, ny, s.X + hw, ny + h))
                {
                    if (dy < 0)
                    {
                        ny = Math.Floor(ny + Eps) + 1.0;
                        if (!wasGrounded) s.LandedSpeed = -s.Vy;
                    }
                    else
                    {
                        ny = Math.Ceiling(ny + h - Eps) - 1.0 - h;
                        s.Bumped = true;
                    }
                    if (g.BoxHits(s.X - hw, ny, s.X + hw, ny + h)) ny = s.Y;
                    s.Vy = 0.0;
                }
                s.Y = ny;
            }
            s.Grounded = Support(g, p, s.X, s.Y);
            if (s.Grounded && s.Vy < 0) s.Vy = 0.0;
        }
    }
}
