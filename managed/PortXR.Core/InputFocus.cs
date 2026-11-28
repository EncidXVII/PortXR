// Copyright (C) 2026 EncidXVII
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace PortXR
{
    // In VR the game window is often not in front (the app it was started from, a desktop view or a streaming app
    // took the focus), and input libraries drop all input then: Rewired by default (ignoreInputWhenAppNotInFocus), the
    // Input System for every device that is not marked as running in the background. The controllers' pad and a real
    // pad went dead together (Megabonk, a tester's). Both are told to read input whatever has the focus; checked every
    // few seconds, since Rewired applies its configuration again when it starts or a scene sets it up anew.
    // Reflection only: neither library is linked, and either may be missing.
    internal static class InputFocus
    {
        static float nextCheck;
        static bool rewiredGone, inputSystemGone;
        static PropertyInfo reReady, reConfig;
        static PropertyInfo isSettings;

        public static void Update()
        {
            if (Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + 3f;
            if (!rewiredGone) Rewired();
            if (!inputSystemGone) InputSystem();
        }

        static Type FindType(string name) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null);

        static void Rewired()
        {
            try
            {
                if (reConfig == null)
                {
                    var type = FindType("Rewired.ReInput");
                    if (type == null) { rewiredGone = true; return; }
                    reReady = type.GetProperty("isReady", BindingFlags.Public | BindingFlags.Static);
                    reConfig = type.GetProperty("configuration", BindingFlags.Public | BindingFlags.Static);
                    if (reConfig == null) { rewiredGone = true; return; }
                }
                if (reReady != null && !(bool)reReady.GetValue(null, null)) return;
                var config = reConfig.GetValue(null, null);
                var ignore = config?.GetType().GetProperty("ignoreInputWhenAppNotInFocus");
                if (ignore == null) { rewiredGone = true; return; }
                if (!(bool)ignore.GetValue(config, null)) return;
                ignore.SetValue(config, false, null);
                Plugin.Log.LogInfo("Rewired reads input while the game window is not in front");
            }
            catch (Exception ex)
            {
                rewiredGone = true;
                Plugin.Log.LogWarning("Rewired focus setting unavailable: " + (ex.InnerException ?? ex).Message);
            }
        }

        static void InputSystem()
        {
            try
            {
                if (isSettings == null)
                {
                    var type = FindType("UnityEngine.InputSystem.InputSystem");
                    isSettings = type?.GetProperty("settings", BindingFlags.Public | BindingFlags.Static);
                    if (isSettings == null) { inputSystemGone = true; return; }
                }
                var settings = isSettings.GetValue(null, null);
                // Input System 1.1+; older versions have no background behaviour and keep devices on anyway.
                var behaviour = settings?.GetType().GetProperty("backgroundBehavior");
                if (behaviour == null) { inputSystemGone = true; return; }
                var ignoreFocus = Enum.Parse(behaviour.PropertyType, "IgnoreFocus");
                if (Equals(behaviour.GetValue(settings, null), ignoreFocus)) return;
                behaviour.SetValue(settings, ignoreFocus, null);
                Plugin.Log.LogInfo("Input System reads input while the game window is not in front");
            }
            catch (Exception ex)
            {
                inputSystemGone = true;
                Plugin.Log.LogWarning("Input System focus setting unavailable: " + (ex.InnerException ?? ex).Message);
            }
        }
    }
}
