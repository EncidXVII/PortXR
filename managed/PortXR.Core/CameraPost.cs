// Copyright (C) 2026 EncidXVII
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Linq;
using UnityEngine;
#if IL2CPP
using Il2CppInterop.Runtime;
#endif

namespace PortXR
{
    // Pipeline post-processing writes alpha 1 over the whole screen, so a hidden camera that still runs it turns the
    // see-through UI panel opaque. Off() switches it off on one camera (URP post and AA, the PPv2 layer's volumes and
    // AA) and returns the undo, or null when nothing was on. All are plain fields, cheap to flip back for the eyes'
    // settings copy. The PPv2 layer itself stays enabled: disabling it drops its effect bundles, which games query
    // through Camera.main (Risk of Rain 2's loading stopped at 99% on that). Members are reached by name: the plugin
    // never links pipeline assemblies. On IL2CPP the game's types are interop proxies, built around the component's pointer.
    internal static class CameraPost
    {
        static readonly string[] TypeNames =
        {
            "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData",
            "UnityEngine.Rendering.PostProcessing.PostProcessLayer",
            "UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData",
        };
        static readonly string[] LayerMembers = { "volumeLayer", "antialiasingMode" }, UrpMembers = { "renderPostProcessing", "antialiasing" };
        static Type[] types;
        static bool off;

        public static Action Off(Camera cam)
        {
            if (off) return null;
            Action undo = null;
            try
            {
                foreach (var type in Types())
                {
                    bool layer = type.Name == "PostProcessLayer";
#if IL2CPP
                    var c = cam.GetComponent(Il2CppType.From(type));
                    object target = c == null ? null : Activator.CreateInstance(type, c.Pointer);
#else
                    object target = cam.GetComponent(type);
                    if ((Component)target == null) target = null;
#endif
                    if (target == null) continue;
                    // The PPv2 layer draws no volumes and no AA; URP keeps its camera data and loses post and AA. HDRP draws
                    // its sky whatever the culling mask, so its camera clears to transparent colour instead (Color = 1).
                    if (type.Name == "HDAdditionalCameraData")
                    {
                        undo += Set(cam, type, target, "clearColorMode", t => Enum.ToObject(t, 1));
                        undo += Set(cam, type, target, "backgroundColorHDR", t => Color.clear);
                        continue;
                    }
                    foreach (var name in layer ? LayerMembers : UrpMembers)
                        undo += Set(cam, type, target, name, t => t == typeof(bool) ? false : t == typeof(LayerMask) ? (object)(LayerMask)0 : Enum.ToObject(t, 0));
                }
            }
            catch (Exception ex)
            {
                off = true;
                Plugin.Log.LogWarning($"Post-processing switch is unavailable in this game ({ex.Message}); the UI panel may be opaque.");
            }
            return undo;
        }

        static Type[] Types() => types = types ?? TypeNames.Select(n => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(n, false))
            .FirstOrDefault(t => t != null)).Where(t => t != null).ToArray();

        // Effects the eyes leave out (the EffectsOff setting): a blur tuned for the flat game's narrow shot smears a
        // wide headset view. PPv2 blends its volumes by priority, so one global volume above all the game's, holding
        // each named effect switched off, drops just those. It lies on a layer the eyes' volumes are taken from and is
        // only active while the eyes render: the game's own cameras read the same volumes.
        const string Ppv2 = "UnityEngine.Rendering.PostProcessing.";
        static GameObject offVolume;
        static string offNames;

        public static void EyeEffects(Camera eye)
        {
            string names = eye == null ? "" : Settings.EffectsOff.Value;
            if (names.Length == 0)
            {
                if (offVolume != null) offVolume.SetActive(false);
                return;
            }
            if (names == offNames && offVolume == null) return;  // could not be built
            try
            {
                var layerType = Types().FirstOrDefault(t => t.Name == "PostProcessLayer");
                object layer = layerType == null ? null : Component(eye.gameObject, layerType);
                if (layer == null) return;
                int mask = ((LayerMask)Member(layer, "volumeLayer")).value, bit = 0;
                if (mask == 0) return;
                while ((mask >> bit & 1) == 0) bit++;
                if (names != offNames)
                {
                    offNames = names;
                    if (offVolume != null) UnityEngine.Object.Destroy(offVolume);
                    var go = new GameObject("PortXR Effects Off");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    var volumeType = Find(Ppv2 + "PostProcessVolume");
#if IL2CPP
                    go.AddComponent(Il2CppType.From(volumeType));
#else
                    go.AddComponent(volumeType);
#endif
                    object volume = Component(go, volumeType);
                    Member(volume, "isGlobal", true);
                    Member(volume, "priority", float.MaxValue);
                    object profile = Member(volume, "profile");
                    var add = profile.GetType().GetMethods().First(m => m.Name == "AddSettings" && !m.IsGenericMethod && m.GetParameters()[0].ParameterType.Name == "Type");
                    var dropped = new System.Collections.Generic.List<string>();
                    foreach (var name in names.Split(';').Select(n => n.Trim()).Where(n => n.Length > 0))
                    {
                        var type = Find(Ppv2 + name);
                        if (type == null)
                        {
                            Plugin.Log.LogWarning($"EffectsOff: this game has no post-processing effect named {name}");
                            continue;
                        }
#if IL2CPP
                        object effect = add.Invoke(profile, new object[] { Il2CppType.From(type) });
#else
                        object effect = add.Invoke(profile, new object[] { type });
#endif
                        object enabled = Member(effect, "enabled");
                        Member(enabled, "overrideState", true);
                        Member(enabled, "value", false);
                        dropped.Add(name);
                    }
                    offVolume = go;
                    Plugin.Log.LogInfo("Eyes render without " + string.Join(", ", dropped.ToArray()));
                }
                if (offVolume.layer != bit) offVolume.layer = bit;
                offVolume.SetActive(true);
            }
            catch (Exception ex)
            {
                offNames = names;
                Plugin.Log.LogWarning($"EffectsOff is unavailable in this game ({ex.GetType().Name}: {ex.Message})");
            }
        }

        static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null);

        static object Component(GameObject go, Type type)
        {
#if IL2CPP
            var c = go.GetComponent(Il2CppType.From(type));
            return c == null ? null : Activator.CreateInstance(type, c.Pointer);
#else
            object c = go.GetComponent(type);
            return (Component)c == null ? null : c;
#endif
        }

        // Reads a property or field by name, or writes it when a value is given.
        static object Member(object target, string name, object value = null)
        {
            var p = target.GetType().GetProperty(name);
            var f = p == null ? target.GetType().GetField(name) : null;
            if (p == null && f == null) throw new MissingMemberException(target.GetType().Name, name);
            if (value == null) return p != null ? p.GetValue(target, null) : f.GetValue(target);
            if (p != null) p.SetValue(target, value, null);
            else f.SetValue(target, value);
            return null;
        }

        // A URP camera that draws overlay cameras in its stack (their output lands in its target, not on the screen).
        public static bool HasStack(Camera cam)
        {
            try
            {
                var type = Types().FirstOrDefault(t => t.Name == "UniversalAdditionalCameraData");
                if (type == null) return false;
#if IL2CPP
                var c = cam.GetComponent(Il2CppType.From(type));
                object target = c == null ? null : Activator.CreateInstance(type, c.Pointer);
#else
                object target = cam.GetComponent(type);
                if ((Component)target == null) target = null;
#endif
                var stack = target == null ? null : type.GetProperty("cameraStack")?.GetValue(target, null);
                var count = stack?.GetType().GetProperty("Count")?.GetValue(stack, null);
                return count is int n && n > 0;
            }
            catch (Exception)
            {
                return true;
            }
        }

        // Sets a property or field to `value(its type)`; returns the undo, or null when it already held that value.
        static Action Set(Camera cam, Type type, object target, string name, Func<Type, object> value)
        {
            var p = type.GetProperty(name);
            var f = p == null ? type.GetField(name) : null;
            if ((p == null || !p.CanWrite) && f == null) return null;
            var memberType = p != null ? p.PropertyType : f.FieldType;
            object was = p != null ? p.GetValue(target, null) : f.GetValue(target), want = value(memberType);
            if (Equals(was, want)) return null;
            Action<object> write = v =>
            {
                if (p != null) p.SetValue(target, v, null);
                else f.SetValue(target, v);
            };
            write(want);
            return () =>
            {
                if (cam != null) write(was);
            };
        }
    }
}
