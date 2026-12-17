// Read-only access to the game state the navigator needs. Nothing here writes game state.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using CUNeural.Navigator.Core;
using Grid = CUNeural.Navigator.Core.Grid;
using Physics = CUNeural.Navigator.Core.Physics;

namespace CUNeural.Navigator
{
    /// Block space used by the planner: x = world.x - OriginX, y = world.y - OriginY.
    /// With a generated world the origin is (-halfWidth, -halfHeight), matching the
    /// game's WorldToBlockPos; the vertical fraction is then aligned to the ground surface
    /// under the player so that standing feet rest on integer rows.
    internal sealed class GameAccess
    {
        readonly ManualLogSource log;
        public PlayerCamera Cam;
        public Body Body;
        public float OriginX, OriginY;
        bool originSet;
        static readonly FieldInfo OrigColSizeF = AccessTools.Field(typeof(Body), "origColSize");
        static readonly FieldInfo JumpCooldownF = AccessTools.Field(typeof(Body), "jumpCooldown");
        static readonly FieldInfo MovingAllowedF = AccessTools.Field(typeof(Body), "movingAllowed");
        public static int GroundMask;

        public GameAccess(ManualLogSource log) { this.log = log; }

        public bool Refresh()
        {
            Cam = PlayerCamera.main;
            Body = Cam != null ? Cam.body : null;
            if (Body == null || Body.rb == null || Body.col == null) { originSet = false; return false; }
            if (GroundMask == 0) GroundMask = LayerMask.GetMask("Ground");
            if (!originSet) Align();
            return true;
        }

        public bool InRun() { return PlayerCamera.main != null && PlayerCamera.main.body != null; }

        void Align()
        {
            var w = WorldGeneration.world;
            bool gen = w != null && w.worldExists;
            OriginX = gen ? -(float)w.halfWidth : 0f;
            OriginY = gen ? -(float)w.halfHeight : 0f;
            // Ground surface under the player defines the vertical grid phase.
            var feet = FeetWorld();
            var hit = Physics2D.Raycast(new Vector2(feet.x, feet.y + 1f), Vector2.down, 6f, GroundMask);
            if (hit.collider != null)
            {
                float frac = Mathf.Repeat(hit.point.y - OriginY, 1f);
                if (frac > 0.02f && frac < 0.98f) OriginY += frac;
            }
            originSet = true;
            log.LogInfo(string.Format("navigator grid origin ({0:0.###}, {1:0.###}); generated world: {2}", OriginX, OriginY, gen));
        }

        public void ResetAlignment() { originSet = false; }

        /// Bottom-centre of the body collider in world space (bounds already include the
        /// facing flip, crouch offset and edge radius).
        public Vector2 FeetWorld()
        {
            var b = Body.col.bounds;
            return new Vector2(b.center.x, b.min.y);
        }

        public Vector2 ToBlock(Vector2 world) { return new Vector2(world.x - OriginX, world.y - OriginY); }
        public Vector2 FromBlock(double x, double y) { return new Vector2((float)x + OriginX, (float)y + OriginY); }

        public Obs ReadObs()
        {
            var f = ToBlock(FeetWorld());
            var v = Body.rb.velocity;
            return new Obs
            {
                X = f.x, Y = f.y, Vx = v.x, Vy = v.y, Crouch = Body.crouchAmount,
                Grounded = Body.grounded, Climbing = Body.currentClimbable != null,
                Cooldown = JumpCooldownF != null ? (float)JumpCooldownF.GetValue(Body) : 0f,
            };
        }

        /// Movement model parameters taken from the live body (injuries, encumbrance, walking).
        public BodyParams ReadBody()
        {
            var b = Body;
            Vector2 size = OrigColSizeF != null ? (Vector2)OrigColSizeF.GetValue(b) : b.col.size;
            bool moving = MovingAllowedF == null || (bool)MovingAllowedF.GetValue(b);
            float leg = Mathf.Max(0.05f, b.legSpeedMult);
            return new BodyParams
            {
                Gravity = -Physics2D.gravity.y * b.rb.gravityScale,
                JumpSpeed = b.jumpSpeed,
                LegMult = leg,
                MaxSpeed = b.maxSpeed,
                RunSpeed = Math.Max(1.0, b.actualMaxSpeed),
                MoveForce = b.actualMoveForce / leg,
                Mass = b.rb.mass,
                Slowdown = b.slowdownAmount,
                Width = size.x + 2f * b.col.edgeRadius,
                Height = size.y + 2f * b.col.edgeRadius,
                Dt = Time.fixedDeltaTime,
                CanJump = !b.forceWalk && moving && b.hasLegs,
            };
        }

        /// Why automated control must not run right now (null when it may).
        public string BlockingReason(bool testMode)
        {
            if (!Refresh()) return "no player";
            var b = Body;
            if (!b.alive || !b.conscious) return "player incapacitated";
            if (!b.standing) return "ragdoll";
            if (b.reversedControls) return "reversed controls";
            if (b.forceNoMovement) return "movement locked";
            if (PauseHandler.paused || Time.timeScale <= 0f) return "paused";
            if (ConsoleScript.instance != null && ConsoleScript.instance.active) return "console open";
            if (MinigameBase.main != null && MinigameBase.main.currentMinigame != null) return "minigame";
            if (Cam.craftingPanel != null && Cam.craftingPanel.activeSelf) return "crafting";
            if (Cam.tradeMenu != null && Cam.tradeMenu.activeSelf) return "trading";
            if (Cam.woundView != null && Cam.woundView.activeSelf) return "wound view";
            if (Cam.isFreecam) return "free camera";
            if (!testMode && !Application.isFocused) return "window lost focus";
            return null;
        }

        public bool PointerOverGameUi()
        {
            try { return UIUtil.IsPointerOverUIElement(); } catch { return false; }
        }
    }

    /// Rasterises the game world around the player and the goal into the planner grid.
    internal static class WorldSampler
    {
        public const int MarginX = 24, MarginY = 16, MaxW = 320, MaxH = 160;
        static readonly Collider2D[] buf = new Collider2D[4];
        static readonly string[] HazardTypes =
        {
            "BearTrap", "BarbedFence", "CactusScript", "CeilingTurret", "DamagingCrate",
            "FanTrap", "LaserDroneScript", "SawbladeScript", "SpikeStabberScript",
        };
        static List<Type> hazardTypes;

        public static Grid Sample(GameAccess g, Vector2 goalWorld)
        {
            var p = g.ToBlock(g.FeetWorld());
            var q = g.ToBlock(goalWorld);
            int x0 = Mathf.FloorToInt(Mathf.Min(p.x, q.x)) - MarginX, x1 = Mathf.CeilToInt(Mathf.Max(p.x, q.x)) + MarginX;
            int y0 = Mathf.FloorToInt(Mathf.Min(p.y, q.y)) - MarginY, y1 = Mathf.CeilToInt(Mathf.Max(p.y, q.y)) + MarginY;
            if (x1 - x0 > MaxW) { int c = Mathf.RoundToInt(p.x); x0 = c - MaxW / 2; x1 = c + MaxW / 2; }
            if (y1 - y0 > MaxH) { int c = Mathf.RoundToInt(p.y); y0 = c - MaxH / 2; y1 = c + MaxH / 2; }
            var grid = new Grid(x1 - x0, y1 - y0, x0, y0);
            var filter = new ContactFilter2D { useTriggers = false, useLayerMask = true, layerMask = GameAccess.GroundMask };
            var size = new Vector2(0.8f, 0.8f);
            var world = WorldGeneration.world;
            bool gen = world != null && world.worldExists;
            var fluid = FluidManager.main != null ? FluidManager.main.fluid : null;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    var c = g.FromBlock(x + 0.5, y + 0.5);
                    bool solid = Physics2D.OverlapBox(c, size, 0f, filter, buf) > 0;
                    double hazard = 0;
                    if (gen)
                    {
                        var bp = world.WorldToBlockPos(c);
                        if (bp.x >= 0 && bp.y >= 0 && bp.x < world.width && bp.y < world.height)
                        {
                            ushort id = world.GetBlock(bp);
                            if (id != 0) solid = true;
                            if (id == 36 || id == 39) { hazard = 1; if (grid.InBounds(x, y + 1)) grid.Set(x, y + 1, hazard: 1.0); }
                            if (fluid != null && bp.x < fluid.GetLength(0) && bp.y < fluid.GetLength(1) && fluid[bp.x, bp.y] != 0) hazard = Math.Max(hazard, 0.5);
                        }
                    }
                    grid.Set(x, y, solid: solid, hazard: Math.Max(hazard, grid.HazardAt(x, y)));
                }
            if (Climbable.allClimbables != null)
                foreach (var cl in Climbable.allClimbables)
                {
                    if (cl == null || cl.points == null) continue;
                    for (int i = 0; i + 1 < cl.points.Count; i++)
                    {
                        Vector2 a = g.ToBlock(cl.points[i]), b = g.ToBlock(cl.points[i + 1]);
                        int n = Mathf.CeilToInt(Vector2.Distance(a, b) * 4f) + 1;
                        for (int k = 0; k <= n; k++)
                        {
                            var pt = Vector2.Lerp(a, b, k / (float)n);
                            int cx = Mathf.FloorToInt(pt.x), cy = Mathf.FloorToInt(pt.y);
                            if (grid.InBounds(cx, cy)) grid.Set(cx, cy, climb: true);
                        }
                    }
                }
            MarkHazardObjects(g, grid);
            return grid;
        }

        static void MarkHazardObjects(GameAccess g, Grid grid)
        {
            if (hazardTypes == null)
            {
                hazardTypes = new List<Type>();
                foreach (var n in HazardTypes) { var t = AccessTools.TypeByName(n); if (t != null) hazardTypes.Add(t); }
            }
            foreach (var t in hazardTypes)
                foreach (var o in UnityEngine.Object.FindObjectsOfType(t))
                {
                    var comp = o as Component;
                    if (comp == null) continue;
                    Bounds bounds;
                    var col = comp.GetComponentInChildren<Collider2D>();
                    if (col != null) bounds = col.bounds;
                    else { var r = comp.GetComponentInChildren<Renderer>(); if (r == null) continue; bounds = r.bounds; }
                    Vector2 a = g.ToBlock(bounds.min), b = g.ToBlock(bounds.max);
                    for (int y = Mathf.FloorToInt(a.y - 0.5f); y <= Mathf.FloorToInt(b.y + 0.5f); y++)
                        for (int x = Mathf.FloorToInt(a.x - 0.5f); x <= Mathf.FloorToInt(b.x + 0.5f); x++)
                            if (grid.InBounds(x, y)) grid.Set(x, y, hazard: 1.0);
                }
        }

        public static bool SameTerrain(Grid a, Grid b)
        {
            if (a == null || b == null || a.Width != b.Width || a.Height != b.Height || a.Ox != b.Ox || a.Oy != b.Oy) return false;
            for (int i = 0; i < a.Solid.Length; i++)
                if (a.Solid[i] != b.Solid[i] || a.Climb[i] != b.Climb[i] || a.Hazard[i] != b.Hazard[i]) return false;
            return true;
        }
    }

    /// Scoped input redirection: inside PlayerCamera.HandleInput (which also calls
    /// HandleAttacks) every Input.GetKey/GetKeyDown/GetKeyUp(KeyCode) is replaced by the
    /// methods below, which return the real key state OR the navigator's virtual key for the
    /// five movement binds, pass every other key through unchanged, and hide the left mouse
    /// button while it is being used for navigator UI / destination clicks.
    internal static class VirtualInput
    {
        static readonly InputFrames frames = new InputFrames();
        public static void Release() { frames.Release(Time.frameCount); }

        public static int Install(Harmony h, GameAccess game)
        {
            int n = 0;
            var tr = new HarmonyMethod(typeof(VirtualInput).GetMethod("Transpiler", BindingFlags.Static | BindingFlags.NonPublic));
            // Wrap key reads before Assist rewrites them. Its mouse hook remains independent.
            tr.before = new[] { NavigatorPlugin.AssistId };
            foreach (var name in new[] { "HandleInput", "HandleAttacks" })
            {
                var m = AccessTools.Method(typeof(PlayerCamera), name);
                if (m == null) throw new MissingMethodException("PlayerCamera." + name);
                h.Patch(m, transpiler: tr);
                n++;
            }
            h.Patch(AccessTools.Method(typeof(PlayerCamera), "HandleInput"),
                prefix: new HarmonyMethod(typeof(VirtualInput).GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic)));
            return n;
        }

        static void Prefix()
        {
            var plugin = NavigatorPlugin.Instance;
            try
            {
                frames.Sample(Time.frameCount, plugin != null && plugin.isActiveAndEnabled ? plugin.ReadKeys() : Keys.None);
            }
            catch (Exception e)
            {
                Release();
                if (plugin != null) plugin.CancelNavigation("input fault");
                Debug.LogException(e);
            }
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var key = AccessTools.Method(typeof(Input), "GetKey", new[] { typeof(KeyCode) });
            var down = AccessTools.Method(typeof(Input), "GetKeyDown", new[] { typeof(KeyCode) });
            var up = AccessTools.Method(typeof(Input), "GetKeyUp", new[] { typeof(KeyCode) });
            foreach (var ins in code)
            {
                if (ins.Calls(key)) ins.operand = AccessTools.Method(typeof(VirtualInput), "GetKey");
                else if (ins.Calls(down)) ins.operand = AccessTools.Method(typeof(VirtualInput), "GetKeyDown");
                else if (ins.Calls(up)) ins.operand = AccessTools.Method(typeof(VirtualInput), "GetKeyUp");
                yield return ins;
            }
        }

        static bool Virt(Keys k, KeyCode c)
        {
            if (!k.Any) return false;
            if (c == KeyBinds.GetBind("left")) return k.Left;
            if (c == KeyBinds.GetBind("right")) return k.Right;
            if (c == KeyBinds.GetBind("up")) return k.Up;
            if (c == KeyBinds.GetBind("down")) return k.Down;
            if (c == KeyBinds.GetBind("jump")) return k.Jump;
            return false;
        }

        static bool Hidden(KeyCode c) { return NavigatorPlugin.SuppressMouse0 && c == KeyCode.Mouse0; }

        public static bool GetKey(KeyCode c) { return !Hidden(c) && (Input.GetKey(c) || Virt(frames.Current, c)); }
        public static bool GetKeyDown(KeyCode c) { return !Hidden(c) && (Input.GetKeyDown(c) || (Virt(frames.Current, c) && !Virt(frames.Previous, c))); }
        public static bool GetKeyUp(KeyCode c) { return !Hidden(c) && (Input.GetKeyUp(c) || (!Virt(frames.Current, c) && Virt(frames.Previous, c) && !Input.GetKey(c))); }

        static readonly string[] MovementBinds = { "left", "right", "up", "down", "jump" };

        /// A real movement key held by the player: navigation yields immediately.
        public static bool RealMovementInput()
        {
            foreach (var b in MovementBinds)
                if (Input.GetKey(KeyBinds.GetBind(b))) return true;
            return false;
        }
    }

    /// One CSV line per navigation request plus an optional per-tick trace (test mode).
    internal sealed class TrialLog
    {
        readonly string path;
        float t0;
        Vector2 start, goal;
        int jumps, inputs;
        Keys last;
        float minVy;
        public StreamWriter Trace; // set by a test harness

        public TrialLog(string path) { this.path = path; }

        public void Begin(GameAccess g, NavAgent a, Vector2 goalWorld)
        {
            t0 = Time.time; start = g.FeetWorld(); goal = goalWorld; jumps = 0; inputs = 0; last = Keys.None; minVy = 0f;
        }

        public void Tick(Obs o, Keys k)
        {
            if (k.Jump && !last.Jump) jumps++;
            if (!k.Equals(last)) inputs++;
            last = k;
            if ((float)o.Vy < minVy) minVy = (float)o.Vy;
            if (Trace != null)
                Trace.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0:0.000},{1:0.000},{2:0.000},{3:0.00},{4:0.00},{5},{6},{7}", Time.time, o.X, o.Y, o.Vx, o.Vy, o.Grounded ? 1 : 0, o.Climbing ? 1 : 0, Actions.Index(k)));
        }

        public void End(GameAccess g, NavAgent a, bool write)
        {
            if (!write) return;
            try
            {
                bool header = !File.Exists(path);
                using (var w = new StreamWriter(path, true))
                {
                    if (header) w.WriteLine("utc,scene,status,reason,seconds,start_x,start_y,goal_x,goal_y,end_x,end_y,route_edges,replans,jumps,input_changes,min_vy,controller");
                    var e = g.Body != null ? g.FeetWorld() : Vector2.zero;
                    w.WriteLine(string.Join(",", new[]
                    {
                        DateTime.UtcNow.ToString("o"), UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, a.Status.ToString(),
                        (a.Reason ?? "").Replace(',', ';'), F(Time.time - t0), F(start.x), F(start.y), F(goal.x), F(goal.y), F(e.x), F(e.y),
                        (a.Route != null ? a.Route.Count : 0).ToString(), a.Replans.ToString(), jumps.ToString(), inputs.ToString(), F(minVy),
                        a.Policy == null ? "deterministic" : "learned",
                    }));
                }
            }
            catch { }
        }

        static string F(float v) { return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }
    }
}
