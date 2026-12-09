// Copyright (C) 2026 EncidXVII
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PortXR
{
    // Harness-only control surface; exists only when PORTXR_TEST_PORT is set.
    internal class TestChannel
    {
        readonly UdpClient udp;
        internal Controllers[] ControllerOverride;
        internal Vector2? PointerOverride;
        // Right controller at this offset from the play origin, aimed at the panel or at AimTarget (also from the origin).
        internal Vector3? AimOffset, AimTarget;
        // Left hand raised in front of the face with the back of the wrist turned to the eyes (the wrist glance).
        internal bool Wrist;
        internal string AimObject;  // or at this game object, wherever it is in the game world
        Vector3? headPos;
        float headYaw;
        int busyMs;  // simulated CPU-bound game: main-thread stall per frame

        TestChannel(int port) { udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)); }

        // Harness file next to the plugin: the UDP port, then optionally an OpenXR runtime manifest. Games that relaunch
        // themselves through Steam lose the harness's environment, so both can come from here instead.
        static string[] TestFile()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(TestChannel).Assembly.Location), "test-port.txt");
            return System.IO.File.Exists(path) ? System.IO.File.ReadAllLines(path) : new string[0];
        }

        public static void ApplyRuntimeOverride()
        {
            var lines = TestFile();
            if (lines.Length > 1 && lines[1].Trim().Length > 0) Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", lines[1].Trim());
        }

        public static TestChannel FromEnvironment()
        {
            string text = Environment.GetEnvironmentVariable("PORTXR_TEST_PORT");
            if (string.IsNullOrEmpty(text) && TestFile().Length > 0) text = TestFile()[0].Trim();
            if (!int.TryParse(text, out int port)) return null;
            try
            {
                var channel = new TestChannel(port);
                Plugin.Log.LogInfo("Test channel on UDP " + port);
                return channel;
            }
            catch (SocketException ex)
            {
                Plugin.Log.LogError($"Test channel port {port} unavailable ({ex.Message}); VR runs without it.");
                return null;
            }
        }

        public void Poll(Rig rig)
        {
            while (udp.Available > 0)
            {
                IPEndPoint from = null;
                var line = Encoding.UTF8.GetString(udp.Receive(ref from)).Trim();
                string reply;
                try { reply = Handle(rig, line); }
                catch (Exception ex) { reply = "error " + ex.Message; }
                var bytes = Encoding.UTF8.GetBytes(reply);
                udp.Send(bytes, bytes.Length, from);
            }
            if (busyMs > 0) System.Threading.Thread.Sleep(busyMs);
        }

        // Before the core's frame: what the test fakes this frame. Positions are in the play space (Unity's handedness,
        // from the recenter point as last frame's rig placed it); the core takes them mirrored.
        public void Apply(Rig rig)
        {
            Controllers[] fake = null;
            if (ControllerOverride != null || AimOffset != null || Wrist)
            {
                var c = ControllerOverride != null ? ControllerOverride[0] : new Controllers();
                var origin = rig.OriginPos;
                var yaw = rig.OriginYaw;
                if (AimOffset is Vector3 offset)
                {
                    var from = origin + yaw * offset;
                    var to = AimTarget is Vector3 t ? origin + yaw * t : rig.PictureCenter;
                    var target = AimObject != null ? GameObject.Find(AimObject) : null;
                    if (target != null) to = rig.ToTracking(target.transform.position);
                    c.aimR = Xr.ToPose(from, Quaternion.LookRotation(to - from));
                    c.aimValidR = 1;
                }
                // The left hand raised in front of the face, the back of the wrist toward the eyes.
                if (Wrist)
                {
                    var hand = origin + yaw * new Vector3(-0.05f, -0.22f, 0.33f);
                    var rot = yaw * Quaternion.Euler(-20, -90, 0);
                    c.aimL = Xr.ToPose(hand, rot);
                    c.aimValidL = 1;
                    // The right hand points at the watch: it lights only under the right hand's beam. The watch sits
                    // where the core's update_watch puts it, its offset with z flipped into Unity's space.
                    if (AimOffset == null)
                    {
                        var watch = hand + rot * new Vector3(-0.035f, 0.01f, -0.12f);
                        var from = origin + yaw * new Vector3(0.2f, -0.35f, 0.15f);
                        c.aimR = Xr.ToPose(from, Quaternion.LookRotation(watch - from));
                        c.aimValidR = 1;
                    }
                }
                fake = new[] { c };
            }
            var point = PointerOverride ?? new Vector2(-1, -1);
            float[] head = headPos is Vector3 h ? new[] { h.x, h.y, -h.z, headYaw } : null;
            Native.prx_bridge_test(fake, point.x, point.y, Wrist ? 1 : 0, head);
        }

        static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        string Handle(Rig rig, string line)
        {
            var a = line.Split(' ');
            switch (a[0])
            {
                case "head":
                    if (a[1] == "off") headPos = null;
                    else
                    {
                        headPos = new Vector3(F(a[1]), F(a[2]), F(a[3]));
                        headYaw = F(a[4]);
                    }
                    return "ok";
                case "ctrl":
                    if (a[1] == "off") ControllerOverride = null;
                    else
                        ControllerOverride = new[]
                        {
                            new Controllers
                            {
                                buttons = (Buttons)uint.Parse(a[1]),
                                lx = F(a[2]), ly = F(a[3]), rx = F(a[4]), ry = F(a[5]),
                                lTrigger = F(a[6]), rTrigger = F(a[7]), lGrip = F(a[8]), rGrip = F(a[9]),
                            },
                        };
                    return "ok";
                case "pointer":
                    if (a[1] == "off")
                    {
                        PointerOverride = null;
                        ControllerOverride = null;
                    }
                    else
                    {
                        PointerOverride = new Vector2(F(a[1]), F(a[2]));
                        ControllerOverride = ControllerOverride ?? new Controllers[1];
                        ControllerOverride[0].rTrigger = a[3] == "1" ? 1 : 0;
                    }
                    return "ok";
                case "aim":
                    AimOffset = a[1] == "off" ? (Vector3?)null : new Vector3(F(a[1]), F(a[2]), F(a[3]));
                    AimObject = a.Length > 4 && a[4].StartsWith("@") ? a[4].Substring(1) : null;
                    AimTarget = a.Length > 6 ? new Vector3(F(a[4]), F(a[5]), F(a[6])) : (Vector3?)null;
                    return "ok";
                case "hider":
                    if (a[1] == "1") rig.Hider.Start();
                    else if (a[1] == "show") rig.Hider.ShowAll();
                    else rig.Hider.Stop();
                    return "ok";
                case "viewmodel":
                    // A stand-in FPS weapon: a box hung under the game camera, low and to the right.
                    var old = GameObject.Find("TestViewmodel");
                    if (old != null) UnityEngine.Object.Destroy(old);
                    if (a[1] == "on" && rig.GameCam != null)
                    {
                        var gun = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        gun.name = "TestViewmodel";
                        gun.transform.SetParent(rig.GameCam.transform, false);
                        gun.transform.localPosition = new Vector3(0.2f, -0.2f, 0.4f);
                        gun.transform.localScale = new Vector3(0.06f, 0.08f, 0.3f);
                    }
                    return "ok";
                case "recenter":
                    rig.RequestRecenter();
                    return "ok";
                case "busy":
                    busyMs = int.Parse(a[1]);
                    return "ok";
                case "theater":
                    Settings.Display.Value = a[1] == "1" ? DisplayMode.Theater : DisplayMode.Stereo;
                    return "ok";
                case "wrist":
                    Wrist = a[1] == "1";
                    return "ok";
                case "menu":
                    if (rig.Menu.Open != (a[1] == "1")) rig.Menu.Toggle();
                    return "ok";
                case "unlock":
                    rig.Menu.ScreenUnlocked = a[1] == "1";
                    return "ok";
                case "tab":
                    rig.Menu.Show(int.Parse(a[1]));
                    return "ok";
                case "set":
                    Entry(a[1]).SetSerializedValue(a[2]);
                    return "ok";
                case "get":
                    return Entry(a[1]).GetSerializedValue();
                case "capture":
                    Native.prx_capture(line.Substring(8));
                    return "ok";
                case "stats":
                    return Stats(rig);
#if !IL2CPP
                case "videos":
                    var vp = Type.GetType("UnityEngine.Video.VideoPlayer, UnityEngine.VideoModule");
                    if (vp == null) return "no video module";
                    string Get(object o, string n) => vp.GetProperty(n)?.GetValue(o, null)?.ToString() ?? "null";
                    return string.Join("\n", UnityEngine.Object.FindObjectsOfType(vp).Select(o =>
                        $"{((Component)o).name} mode {Get(o, "renderMode")} cam {Get(o, "targetCamera")} rt {Get(o, "targetTexture")} " +
                        $"playing {Get(o, "isPlaying")} prepared {Get(o, "isPrepared")} frame {Get(o, "frame")} enabled {((Behaviour)o).isActiveAndEnabled}").ToArray());
#endif
                case "cams":
                    // Disabled cameras too (scene objects only): some games render theirs by hand.
                    return string.Join("\n", Resources.FindObjectsOfTypeAll<Camera>().Where(c => c.gameObject.scene.IsValid()).Select(c =>
                        $"{c.name} on {c.isActiveAndEnabled} depth {c.depth} mask {c.cullingMask:X} clear {c.clearFlags} bg {c.backgroundColor} ortho {c.orthographic} " +
                        $"rect {c.rect} rt {(c.targetTexture != null ? $"{c.targetTexture.width}x{c.targetTexture.height} {c.targetTexture.format}" : "-")} " +
                        $"pos {V(c.transform.position)} rot {V(c.transform.eulerAngles)} parent {(c.transform.parent != null ? c.transform.parent.name : "-")}").ToArray());
                case "canvases":
                    return string.Join("\n", UnityEngine.Object.FindObjectsOfType<Canvas>().Where(c => c.isRootCanvas).Select(c =>
                        $"{Path(c.transform)} mode {c.renderMode} cam {(c.worldCamera != null ? c.worldCamera.name : "-")} layer {c.gameObject.layer} " +
                        $"on {c.isActiveAndEnabled} order {c.sortingOrder} plane {c.planeDistance} pos {V(c.transform.position)} scale {V(c.transform.lossyScale)}").ToArray());
                case "near":
                    // Renderers within a metre of the head camera: the player's own body, hats, screen quads.
                    {
                        var head = rig.GameCam;
                        if (head == null) return "no camera";
                        var at = head.transform.position;
                        return string.Join("\n", UnityEngine.Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && r.bounds.SqrDistance(at) < 1f).Select(r =>
                            $"{Path(r.transform)} layer {r.gameObject.layer} shadows {r.shadowCastingMode} dist {Mathf.Sqrt(r.bounds.SqrDistance(at)):0.00} size {V(r.bounds.size)} " +
                            $"inMask {(head.cullingMask & (1 << r.gameObject.layer)) != 0} savedMask {(rig.SavedMask & (1 << r.gameObject.layer)) != 0}").ToArray());
                    }
                case "under":
                    // Renderers that move with the head camera (under its root): camera-locked backdrops and quads.
                    {
                        var head = rig.GameCam;
                        if (head == null) return "no camera";
                        var at = head.transform.position;
                        return string.Join("\n", head.transform.root.GetComponentsInChildren<Renderer>(false).Where(r => r.enabled).Take(25).Select(r =>
                            $"{Path(r.transform)} layer {r.gameObject.layer} dist {Mathf.Sqrt(r.bounds.SqrDistance(at)):0.00} " +
                            $"center {V(r.bounds.center - at)} size {V(r.bounds.size)} mat {(r.sharedMaterial != null ? r.sharedMaterial.name : "-")}").ToArray());
                    }
                case "scenes":
                    return string.Join("\n", Enumerable.Range(0, SceneManager.sceneCountInBuildSettings)
                        .Select(i => i + " " + SceneUtility.GetScenePathByBuildIndex(i)).ToArray()) + "\nactive " + SceneManager.GetActiveScene().name;
                case "load":
                    SceneManager.LoadScene(int.Parse(a[1]));
                    return "ok";
                case "quit":
                    Application.Quit();
                    return "ok";
            }
            return "error unknown command";
        }

        static string Path(Transform t) => t.parent == null ? t.name : Path(t.parent) + "/" + t.name;

        static BepInEx.Configuration.ConfigEntryBase Entry(string key) =>
            Settings.File[Settings.File.Keys.First(d => d.Key == key)];

        static string V(Vector3 v) => $"[{v.x:0.####},{v.y:0.####},{v.z:0.####}]";

        static string P(Pose p) => $"[{p.px:0.####},{p.py:0.####},{p.pz:0.####},{p.qx:0.####},{p.qy:0.####},{p.qz:0.####},{p.qw:0.####}]";

        // .NET 3.5 has no FormattableString, so the JSON is formatted under a temporarily invariant culture.
        static string Stats(Rig rig)
        {
            var thread = System.Threading.Thread.CurrentThread;
            var culture = thread.CurrentCulture;
            thread.CurrentCulture = CultureInfo.InvariantCulture;
            try { return StatsJson(rig); }
            finally { thread.CurrentCulture = culture; }
        }

        static string StatsJson(Rig rig)
        {
            var s = rig.GetStats();
            var f = rig.Fovs[0];
            var cam = rig.GameCam;
            return $$"""
                {"state":{{s.state}},"focused":{{s.focused}},"periodMs":{{s.periodMs:0.###}},"p95Ms":{{s.p95Ms:0.###}},
                "frames":{{s.frames}},"submitted":{{s.submitted}},"stereo":{{s.stereoSubmitted}},"quad":{{s.quadSubmitted}},"curved":{{s.curvedSubmitted}},"curvedSupported":{{s.curvedSupported}},
                "theater":{{(Settings.Display.Value == DisplayMode.Theater ? 1 : 0)}},"window":{{(rig.WindowShown ? 1 : 0)}},"handle":{{rig.Handle}},"adjust":{{rig.Grab}},"watch":{{(rig.WatchShown ? 1 : 0)}},"glance":{{(rig.Glancing ? 1 : 0)}},"screenPose":[{{rig.ScreenState.x:0.##}},{{rig.ScreenState.y:0.##}},{{rig.ScreenState.z:0.##}},{{rig.ScreenState.w:0.##}}],"focus":{{rig.Focus:0.##}},"vignette":{{rig.VignetteNow:0.###}},"menu":{{(rig.Menu.Open ? 1 : 0)}},"pointer":{{(rig.PointerActive ? 1 : 0)}},"hider":{{(rig.Hider.Active ? 1 : 0)}},"hideTarget":"{{(rig.Hider.Target != null ? rig.Hider.Target.name : "")}}","aimValid":{{rig.AimValid}},"scanned":{{rig.Hider.Scanned}},"aim":{{(rig.Aiming ? 1 : 0)}},"reticle":[{{rig.Reticle[0]:0.###}},{{rig.Reticle[1]:0.###}},{{rig.Reticle[2]:0.####}}],"patch":{{(rig.PatchShown ? 1 : 0)}},"held":{{rig.Held}},"smoothing":{{(rig.StepSmoothing ? 1 : 0)}},"orbit":{{rig.OrbitRadius:0.###}},"body":{{rig.BodyYaw:0.#}},
                "eyeL":{{V(rig.Eyes[0].transform.position)}},"eyeR":{{V(rig.Eyes[1].transform.position)}},
                "cam":"{{(cam != null ? cam.name : "")}}","camMask":{{(cam != null ? cam.cullingMask : 0)}},"camPos":{{(cam != null ? V(cam.transform.position) : "null")}},"eyeMask":{{rig.Eyes[0].cullingMask}},"draws":{{Rig.DrawsSeen}},
                "fov":[{{f.left:0.#####}},{{f.right:0.#####}},{{f.up:0.#####}},{{f.down:0.#####}}],
                "eyeSize":[{{rig.EyeSize.x}},{{rig.EyeSize.y}}],"screen":[{{Screen.width}},{{Screen.height}}],
                "viewL":{{P(rig.Views[0])}},"viewR":{{P(rig.Views[1])}}}
                """;
        }
    }
}
