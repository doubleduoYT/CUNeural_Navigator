// CUNeural Navigator: click-to-move accessibility mode for Casualties: Unknown (BepInEx 5).
// Original code by the CUNeural Navigator project; contains no game code or assets.
//
// How it moves the character: the game reads its movement keys with
// UnityEngine.Input inside PlayerCamera.HandleInput/HandleAttacks. Those two
// methods (and only those) are transpiled so that each Input.GetKey/GetKeyDown/
// GetKeyUp call returns "real key OR navigator key". The navigator therefore
// presses the same left/right/up/down/jump keys a player would; it never moves
// the body, changes velocities, physics or time scale, and never writes game state.
//
// Safety: any real movement key, the on-screen cancel button, loss of window
// focus, pause, menus/minigames, ragdoll, a missing player, or any exception
// stops navigation and releases every virtual key.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using CUNeural.Navigator.Core;
using Grid = CUNeural.Navigator.Core.Grid;
using Physics = CUNeural.Navigator.Core.Physics;

namespace CUNeural.Navigator
{
    [BepInPlugin(Guid, "CUNeural Navigator", Version)]
    [BepInDependency(AssistId, BepInDependency.DependencyFlags.SoftDependency)]
    public partial class NavigatorPlugin : BaseUnityPlugin
    {
        public const string Guid = "org.cuneural.navigator", Version = "0.1.0";
        internal const string AssistId = "cuneural.assist.officialpc";
        bool halted;
        int lastStopFrame = -1;
        Keys lastTrace;
        public static NavigatorPlugin Instance;
        /// Set only by an automated test harness (batch mode has no window focus).
        public static bool TestMode;

        // ---- configuration -------------------------------------------------
        ConfigEntry<bool> cfgShowPath, cfgAllowJump, cfgAllowClimb, cfgAllowCrouch, cfgAllowDrops, cfgLearned, cfgTrace;
        ConfigEntry<int> cfgRisk;
        ConfigEntry<float> cfgUiScale;
        ConfigEntry<string> cfgLanguage;

        // ---- state ---------------------------------------------------------
        internal GameAccess game;
        NavAgent agent;
        bool targeting, settingsOpen;
        Vector2 goalWorld;
        bool hasGoal;
        float lastFixedTime = -1f;
        float lastWorldSample;
        string message = "";
        float messageUntil;
        MlpPolicy learned;
        string learnedError;
        TrialLog trial;
        Harmony harmony;
        internal static Keys Virtual;
        /// Raw keys held by the trial runner while no navigation is active (test mode only).
        public static Keys? TestKeys;
        internal TrialLog Trials { get { return trial; } }
        internal static bool SuppressMouse0;

        void Awake()
        {
            if (typeof(PlayerCamera).Module.ModuleVersionId.ToString() != "fbc2c232-ba31-4bc7-8403-2bed0c9cf8de")
            {
                Logger.LogError("Unsupported game assembly, navigation disabled");
                enabled = false;
                return;
            }
            Instance = this;
            cfgShowPath = Config.Bind("Display", "ShowPath", true, "Draw the planned route.");
            cfgUiScale = Config.Bind("Display", "UiScale", 1f, "Size of the navigator button and text.");
            cfgLanguage = Config.Bind("Display", "Language", "auto", "auto, ko or en.");
            cfgAllowJump = Config.Bind("Movement", "AllowJump", true, "Use jumps.");
            cfgAllowClimb = Config.Bind("Movement", "AllowClimb", true, "Use ropes and ladders.");
            cfgAllowCrouch = Config.Bind("Movement", "AllowCrouch", true, "Crouch through low passages.");
            cfgAllowDrops = Config.Bind("Movement", "AllowDrops", true, "Step off ledges.");
            cfgRisk = Config.Bind("Movement", "Risk", 0, "0 = safe (no landing damage, avoid hazards), 1 = tolerant (allow harder landings).");
            cfgLearned = Config.Bind("Controller", "UseLearnedPolicy", false, "Use the learned local policy (policy.json) instead of the deterministic controller.");
            cfgTrace = Config.Bind("Diagnostics", "WriteTrials", true, "Append a line per navigation to CUNeuralNavigator_trials.csv in the BepInEx folder.");
            game = new GameAccess(Logger);
            try
            {
#if SHARED_RUNTIME
                Attach();
#else
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(AssistId))
                    throw new InvalidOperationException("Use the shared runtime build with Assist");
#endif
                harmony = new Harmony(Guid);
                int n = VirtualInput.Install(harmony, game);
                Logger.LogInfo("virtual input installed in " + n + " game input methods");
            }
            catch (Exception e) { Logger.LogError("could not install virtual input: " + e); harmony?.UnpatchSelf(); enabled = false; return; }
            LoadPolicy();
            trial = new TrialLog(Path.Combine(Paths.BepInExRootPath, "CUNeuralNavigator_trials.csv"));
            var trialDir = Environment.GetEnvironmentVariable("CUNAV_TRIALS");
            if (!string.IsNullOrEmpty(trialDir))
            {
                TestMode = true;
                gameObject.AddComponent<TrialRunner>().Init(this, trialDir, Logger);
                Logger.LogWarning("TEST MODE: automated real-game trials, output " + trialDir);
            }
        }

        void LoadPolicy()
        {
            var path = Path.Combine(Path.GetDirectoryName(Info.Location), "policy.json");
            if (!File.Exists(path)) { learnedError = "policy.json not found"; return; }
            try { learned = new MlpPolicy(File.ReadAllText(path)); }
            catch (Exception e) { learnedError = e.Message; learned = null; }
            if (learned == null) Logger.LogWarning("learned policy not loaded: " + learnedError);
        }

        NavSettings Settings()
        {
            bool tolerant = cfgRisk.Value == 1;
            return new NavSettings
            {
                AllowJump = cfgAllowJump.Value, AllowClimb = cfgAllowClimb.Value, AllowCrouch = cfgAllowCrouch.Value,
                AllowDrops = cfgAllowDrops.Value, ImpactMargin = tolerant ? 1.25 : 0.85, MaxHazard = 0.0,
            };
        }

        // ---- public API (UI and test harness) -------------------------------
        public NavStatus Status { get { return agent == null ? NavStatus.Idle : agent.Status; } }
        public string Reason { get { return agent == null ? "" : agent.Reason; } }
        public NavAgent Agent { get { return agent; } }

        public void SetDestinationScreen(Vector2 screen)
        {
            var cam = Camera.main;
            if (cam == null) { CancelNavigation("no camera"); Flash("no camera"); return; }
            var w = cam.ScreenToWorldPoint(new Vector3(screen.x, screen.y, -cam.transform.position.z));
            if (cfgTrace.Value) Logger.LogInfo("pick screen=" + screen + " world=" + w);
            SetDestinationWorld(new Vector2(w.x, w.y));
        }

        public void SetDestinationWorld(Vector2 world)
        {
            if (halted) return;
            try
            {
                if (!game.Refresh()) { Stop(NavStatus.Error, "player not available"); return; }
                goalWorld = world;
                hasGoal = true;
                targeting = false;
                var grid = WorldSampler.Sample(game, world);
                var body = game.ReadBody();
                agent = new NavAgent(grid, body, Settings());
                if ((cfgLearned.Value || (TestMode && Environment.GetEnvironmentVariable("CUNAV_LEARNED") == "1")) && learned != null) agent.Policy = new LearnedPolicy(learned);
                var b = game.ToBlock(world);
                agent.SetGoal(b.x, b.y);
                lastWorldSample = Time.unscaledTime;
                trial.Begin(game, agent, world);
                if (agent.Status == NavStatus.Unreachable) Finish();
            }
            catch (Exception e) { Fail(e); }
        }

        public void CancelNavigation(string reason = "cancelled")
        {
            if (targeting && cfgTrace.Value) Logger.LogInfo("pick cancelled: " + reason);
            if (agent != null && agent.Active) { agent.Cancel(reason); Finish(); }
            targeting = false;
            Release();
        }

        void Stop(NavStatus s, string reason)
        {
            if (agent != null && agent.Active) { agent.Finish(s, reason); Finish(); }
            Release();
            Flash(reason);
        }

        void Fail(Exception e)
        {
            targeting = false;
            Logger.LogError("navigation error: " + e);
            if (agent != null) agent.Finish(NavStatus.Error, e.GetType().Name);
            Release();
            Finish();
        }

        void Finish()
        {
            Release();
            if (Status != NavStatus.Unreachable) hasGoal = false;
            if (cfgTrace.Value) Logger.LogInfo("navigation end=" + Status + " reason=" + Reason + " keys=" + Virtual.Any);
            if (agent != null) trial.End(game, agent, cfgTrace.Value);
        }

        static void Release()
        {
            Virtual = Keys.None;
#if SHARED_RUNTIME
            if (Instance != null) Instance.resolved = Keys.None;
#endif
            VirtualInput.Release();
        }

        void CheckStop()
        {
#if SHARED_RUNTIME
            if (client != null) halted = runtime.EmergencyStop.Engaged;
            else
#endif
            if (lastStopFrame != Time.frameCount && Input.GetKeyDown(KeyCode.F10))
            {
                lastStopFrame = Time.frameCount;
                halted = !halted;
                Logger.LogInfo("safety F10=" + halted);
            }
            if (halted) CancelNavigation("emergency stop");
        }

        internal Keys ReadKeys()
        {
            CheckStop();
            if (halted || (!TestMode && !Application.isFocused)) return Keys.None;
            Keys keys;
#if SHARED_RUNTIME
            if (client != null)
            {
                if (resolvedFrame != Time.frameCount)
                {
                    CancelNavigation("shared host frame unavailable");
                    return Keys.None;
                }
                keys = resolved;
            }
            else
#endif
            {
                BeforeGameInput();
                keys = Virtual;
            }
            if (cfgTrace.Value && !keys.Equals(lastTrace))
                Logger.LogInfo("input movement=" + keys + " frame=" + Time.frameCount);
            lastTrace = keys;
            return keys;
        }

        void Flash(string s) { message = s; messageUntil = Time.unscaledTime + 3f; }

        // ---- control loop ----------------------------------------------------
        /// Called by the transpiled PlayerCamera.HandleInput right before the game reads input.
        internal void BeforeGameInput()
        {
            try
            {
                // Runs right before the game reads input, so a press on our buttons is
                // hidden from the game in the same frame (no attack on UI clicks).
                if (Input.GetMouseButton(0) && (targeting || OverOwnUi(Input.mousePosition))) SuppressMouse0 = true;
                if (agent == null || !agent.Active)
                {
                    // Calibration keys from the automated trial runner (test mode only).
                    Virtual = TestMode && TestKeys.HasValue && game.BlockingReason(true) == null ? TestKeys.Value : Keys.None;
                    return;
                }
                string why = game.BlockingReason(TestMode);
                if (why != null) { Stop(NavStatus.Cancelled, why); return; }
                if (VirtualInput.RealMovementInput()) { agent.Cancel("manual input"); Finish(); Flash(T("manual")); return; }
                if (Time.fixedTime == lastFixedTime) return; // keys hold until the next physics step
                int steps = lastFixedTime < 0 ? 1 : Mathf.Clamp(Mathf.RoundToInt((Time.fixedTime - lastFixedTime) / Time.fixedDeltaTime), 1, 5);
                lastFixedTime = Time.fixedTime;
                // Re-read the terrain every 2 s (mining, doors, moving objects) and when the body changes.
                var o = game.ReadObs();
                // (only while supported, so a replan never interrupts a jump in flight)
                if (Time.unscaledTime - lastWorldSample > 2f && (o.Grounded || o.Climbing))
                {
                    lastWorldSample = Time.unscaledTime;
                    var grid = WorldSampler.Sample(game, goalWorld);
                    var body = game.ReadBody();
                    if (!WorldSampler.SameTerrain(grid, agent.Grid) || !body.Close(agent.Body))
                    {
                        // World or ability changed: replan from here. This is not a failure,
                        // so it does not count toward the agent's replan limit.
                        agent.SetWorld(grid, body);
                        agent.Status = NavStatus.Planning;
                        agent.Replans = Math.Max(0, agent.Replans - 1);
                    }
                }
                Keys k = Keys.None;
                for (int i = 0; i < steps && agent.Active; i++) k = agent.Tick(o);
                Virtual = agent.Active ? k : Keys.None;
                trial.Tick(o, Virtual);
                if (!agent.Active) Finish();
            }
            catch (Exception e) { Fail(e); }
        }

        void Update()
        {
            try
            {
                CheckStop();
                if (halted) { SuppressMouse0 = false; return; }
                // The attack button stays hidden while picking a destination and until the
                // button that clicked our UI or the destination is released.
                if (!TestMode && !Application.isFocused) { LoseFocus(); return; }
                if (targeting)
                {
                    SuppressMouse0 = true;
                    string blocked = game.BlockingReason(TestMode);
                    if (blocked != null) CancelNavigation(blocked);
                    else if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
                        CancelNavigation("selection dismissed");
                    else if (VirtualInput.RealMovementInput()) CancelNavigation("manual input");
                }
                // Destination click: left button outside our UI and outside the game's own UI.
                if (targeting && Input.GetMouseButtonDown(0) && !OverOwnUi(Input.mousePosition) && !game.PointerOverGameUi())
                {
                    SuppressMouse0 = true; // the game must not treat this click as an attack/use
                    SetDestinationScreen(Input.mousePosition);
                }
                if (SuppressMouse0 && !Input.GetMouseButton(0) && !targeting) SuppressMouse0 = false;
            }
            catch (Exception e) { Fail(e); }
        }

        void LoseFocus()
        {
            if (targeting || (agent != null && agent.Active)) CancelNavigation("window lost focus");
            SuppressMouse0 = false;
            settingsOpen = false;
        }

        void OnApplicationFocus(bool focused)
        {
            if (TestMode) return;
            if (!focused) LoseFocus();
            if (cfgTrace != null && cfgTrace.Value) Logger.LogInfo("focus=" + focused + " keys=" + Virtual.Any);
        }

        void OnDisable()
        {
            SuppressMouse0 = false;
            Release();
            CancelNavigation("plugin disabled");
        }

        void OnDestroy()
        {
            Release();
#if SHARED_RUNTIME
            Detach();
#endif
            if (Instance == this) Instance = null;
            if (harmony != null) harmony.UnpatchSelf();
        }

        // ---- UI ----------------------------------------------------------------
        Texture2D circle, dot, ring;
        GUIStyle label, small, buttonLabel;
        Rect btnRect, gearRect, statusRect, panelRect;

        float S { get { return Mathf.Clamp(cfgUiScale.Value, 0.5f, 3f) * Mathf.Max(1f, Screen.height / 1080f); } }

        bool OverOwnUi(Vector2 mouse)
        {
            var p = new Vector2(mouse.x, Screen.height - mouse.y);
            return btnRect.Contains(p) || gearRect.Contains(p) || (settingsOpen && panelRect.Contains(p)) || statusRect.Contains(p);
        }

        void EnsureUi()
        {
            if (circle != null) return;
            circle = MakeCircle(128, false); ring = MakeCircle(64, true); dot = MakeCircle(16, false);
            label = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            buttonLabel = new GUIStyle(label);
            small = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
        }

        static Texture2D MakeCircle(int n, bool hollow)
        {
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            float r = n * 0.5f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Sqrt((x + 0.5f - r) * (x + 0.5f - r) + (y + 0.5f - r) * (y + 0.5f - r));
                    float a = Mathf.Clamp01(r - d);
                    if (hollow) a *= Mathf.Clamp01(d - (r - n * 0.12f));
                    t.SetPixel(x, y, new Color(1, 1, 1, a));
                }
            t.Apply();
            return t;
        }

        Color StateColor()
        {
            if (targeting) return new Color(0.25f, 0.55f, 1f, 0.9f);
            switch (Status)
            {
                case NavStatus.Planning: return new Color(1f, 0.8f, 0.2f, 0.9f);
                case NavStatus.Moving: return new Color(0.2f, 0.8f, 0.4f, 0.9f);
                case NavStatus.Arrived: return new Color(0.2f, 0.7f, 0.9f, 0.8f);
                case NavStatus.Unreachable: case NavStatus.Stuck: case NavStatus.Error: return new Color(0.9f, 0.3f, 0.25f, 0.9f);
                default: return new Color(0.15f, 0.15f, 0.15f, 0.75f);
            }
        }

        void OnGUI()
        {
            if (!game.InRun()) return;
            if (halted) { GUI.Label(new Rect(12, 12, 300, 32), "Navigator stopped (F10)"); return; }
            EnsureUi();
            float s = S, d = 56f * s, m = 14f * s;
            btnRect = new Rect(Screen.width - d - m, m, d, d);
            gearRect = new Rect(btnRect.x - 30f * s - 6f * s, m + (d - 30f * s) * 0.5f, 30f * s, 30f * s);
            label.fontSize = Mathf.RoundToInt(13 * s); small.fontSize = Mathf.RoundToInt(12 * s);
            bool active = agent != null && agent.Active;
            var old = GUI.color;
            // Route and marker (world space -> screen)
            if (hasGoal && (active || Status == NavStatus.Unreachable))
            {
                if (cfgShowPath.Value && active && agent.Follower.Route != null) DrawRoute();
                DrawMarker(goalWorld, StateColor());
            }
            // Main round button: start targeting / cancel.
            GUI.color = StateColor();
            GUI.DrawTexture(btnRect, circle);
            GUI.color = Color.white;
            buttonLabel.fontSize = Mathf.RoundToInt(24 * s);
            GUI.Label(btnRect, active ? "✕" : targeting ? "◎" : "➜", buttonLabel);
            if (GUI.Button(btnRect, GUIContent.none, GUIStyle.none))
            {
                if (active) { CancelNavigation("cancel button"); Flash(T("cancelled")); }
                else
                {
                    targeting = !targeting;
                    hasGoal = false;
                    if (cfgTrace.Value) Logger.LogInfo("targeting=" + targeting);
                }
                SuppressMouse0 = true;
            }
            GUI.color = new Color(0.15f, 0.15f, 0.15f, 0.75f);
            GUI.DrawTexture(gearRect, circle);
            GUI.color = Color.white;
            GUI.Label(gearRect, "⚙", label);
            if (GUI.Button(gearRect, GUIContent.none, GUIStyle.none)) { settingsOpen = !settingsOpen; SuppressMouse0 = true; }
            // Status pill
            string st = StatusText();
            if (!string.IsNullOrEmpty(st))
            {
                var size = small.CalcSize(new GUIContent(st));
                statusRect = new Rect(Screen.width - m - size.x - 16 * s, btnRect.yMax + 6 * s, size.x + 16 * s, 22 * s);
                GUI.color = new Color(0, 0, 0, 0.55f);
                GUI.DrawTexture(statusRect, Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(new Rect(statusRect.x + 8 * s, statusRect.y, statusRect.width, statusRect.height), st, small);
            }
            else statusRect = Rect.zero;
            if (settingsOpen) DrawSettings(s, m);
            GUI.color = old;
        }

        string StatusText()
        {
            if (Time.unscaledTime < messageUntil && !string.IsNullOrEmpty(message)) return message;
            if (targeting) return T("pick");
            switch (Status)
            {
                case NavStatus.Planning: return T("planning");
                case NavStatus.Moving: return T("moving");
                case NavStatus.Arrived: return T("arrived");
                case NavStatus.Unreachable: return T("unreachable");
                case NavStatus.Stuck: return T("stuck");
                case NavStatus.Error: return T("error");
                default: return "";
            }
        }

        void DrawSettings(float s, float m)
        {
            float w = 250 * s, h = 222 * s;
            panelRect = new Rect(Screen.width - m - w, statusRect.yMax + 30 * s > btnRect.yMax ? btnRect.yMax + 34 * s : btnRect.yMax + 8 * s, w, h);
            GUI.color = new Color(0, 0, 0, 0.75f);
            GUI.DrawTexture(panelRect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUILayout.BeginArea(new Rect(panelRect.x + 10 * s, panelRect.y + 8 * s, w - 20 * s, h - 16 * s));
            cfgShowPath.Value = GUILayout.Toggle(cfgShowPath.Value, " " + T("showpath"), small);
            cfgAllowJump.Value = GUILayout.Toggle(cfgAllowJump.Value, " " + T("jump"), small);
            cfgAllowClimb.Value = GUILayout.Toggle(cfgAllowClimb.Value, " " + T("climb"), small);
            cfgAllowCrouch.Value = GUILayout.Toggle(cfgAllowCrouch.Value, " " + T("crouch"), small);
            cfgAllowDrops.Value = GUILayout.Toggle(cfgAllowDrops.Value, " " + T("drops"), small);
            GUILayout.Label(T("risk"), small);
            cfgRisk.Value = GUILayout.Toolbar(cfgRisk.Value, new[] { T("safe"), T("tolerant") });
            GUI.enabled = learned != null;
            cfgLearned.Value = GUILayout.Toggle(cfgLearned.Value && learned != null, " " + T("learned") + (learned == null ? " (" + T("nopolicy") + ")" : ""), small);
            GUI.enabled = true;
            GUILayout.EndArea();
            if (Event.current.type == EventType.MouseDown && panelRect.Contains(Event.current.mousePosition)) SuppressMouse0 = true;
        }

        void DrawRoute()
        {
            var cam = Camera.main;
            if (cam == null) return;
            var r = agent.Follower.Route;
            float half = (float)(agent.Body.Height * 0.5);
            Vector2? prev = game.FromBlock(game.ReadObs().X, game.ReadObs().Y + half);
            GUI.color = new Color(1f, 1f, 1f, 0.55f);
            for (int i = agent.Follower.I; i < r.Count; i++)
            {
                var p = game.FromBlock(r[i].End.X, r[i].End.Y + half);
                if (prev.HasValue)
                    for (int k = 1; k <= 6; k++)
                    {
                        var q = Vector2.Lerp(prev.Value, p, k / 6f);
                        var sp = cam.WorldToScreenPoint(q);
                        if (sp.z < 0) continue;
                        float ds = 5f * S;
                        GUI.DrawTexture(new Rect(sp.x - ds * 0.5f, Screen.height - sp.y - ds * 0.5f, ds, ds), dot);
                    }
                prev = p;
            }
        }

        void DrawMarker(Vector2 world, Color c)
        {
            var cam = Camera.main;
            if (cam == null) return;
            var sp = cam.WorldToScreenPoint(world);
            if (sp.z < 0) return;
            float d = 26f * S;
            GUI.color = c;
            GUI.DrawTexture(new Rect(sp.x - d * 0.5f, Screen.height - sp.y - d * 0.5f, d, d), ring);
            GUI.DrawTexture(new Rect(sp.x - 3 * S, Screen.height - sp.y - 3 * S, 6 * S, 6 * S), dot);
        }

        // ---- text ----------------------------------------------------------------
        static readonly Dictionary<string, string[]> Text = new Dictionary<string, string[]>
        {
            { "pick", new[] { "목적지를 클릭하세요 (우클릭: 취소)", "Click a destination (right-click: cancel)" } },
            { "planning", new[] { "경로 탐색 중", "Finding a route" } },
            { "moving", new[] { "이동 중", "Moving" } },
            { "arrived", new[] { "도착", "Arrived" } },
            { "unreachable", new[] { "이동 불가: 안전한 경로 없음", "Unreachable: no safe route" } },
            { "stuck", new[] { "이동 불가: 막힘", "Stopped: stuck" } },
            { "error", new[] { "오류로 중단됨", "Stopped after an error" } },
            { "cancelled", new[] { "취소됨", "Cancelled" } },
            { "manual", new[] { "수동 조작으로 중단됨", "Stopped: manual input" } },
            { "focus", new[] { "창 포커스를 잃어 중단됨", "Stopped: window lost focus" } },
            { "showpath", new[] { "경로 표시", "Show route" } },
            { "jump", new[] { "점프 사용", "Use jumps" } },
            { "climb", new[] { "줄·사다리 사용", "Use ropes and ladders" } },
            { "crouch", new[] { "웅크려 통과", "Crouch through gaps" } },
            { "drops", new[] { "낙하 사용", "Step off ledges" } },
            { "risk", new[] { "위험 회피", "Risk" } },
            { "safe", new[] { "안전", "Safe" } },
            { "tolerant", new[] { "허용", "Tolerant" } },
            { "learned", new[] { "학습 정책 사용", "Learned policy" } },
            { "nopolicy", new[] { "없음", "missing" } },
        };

        internal string T(string key)
        {
            string[] v;
            if (!Text.TryGetValue(key, out v)) return key;
            string lang = cfgLanguage.Value;
            bool ko = lang == "ko" || (lang == "auto" && Application.systemLanguage == SystemLanguage.Korean);
            return ko ? v[0] : v[1];
        }
    }
}
