# Plan: 3D screen and VR screen over another VR app

Status: proposed, not started. Date: 2026-11-28.

## Goal

Play a game through PortXR in **3D screen** (Parallax) or **VR screen** (Theater) mode while another VR app keeps the
headset: a social app such as VRChat, any other VR game, or SteamVR Home. For example a flat game on a big screen
inside VRChat with friends around it, or next to a slow-paced VR game.

Today this cannot work: a PortXR game opens a normal OpenXR session, the runtime shows one such app at a time, and
starting the game takes the headset from the VR app already running (or SteamVR closes one of them).

## Approach

SteamVR has a second kind of app, the overlay app (`VRApplication_Overlay`), which draws over whatever scene app is
running. WristXR, Desktop+ and XSOverlay work this way. In the new mode the game does not open an OpenXR session; it
starts OpenVR as an overlay app and shows the screen as an overlay.

- **3D screen:** Parallax already renders two fixed eye images (`windowTargets[2]` in `managed/PortXR.Core/Rig.cs`,
  submitted as the `window[2]` quads in `native/src/xr.cpp`), and the head does not steer the view. Pack the two
  images side by side into one texture and set `VROverlayFlags_SideBySide_Parallel`: left half to the left eye, right
  half to the right. The picture is the one PortXR draws today.
- **VR screen:** one mono overlay; `SetOverlayCurvature` gives the curve Theater has on Virtual Desktop and Meta.
- **Full VR:** not possible. The game would have to own the whole view and the head pose, and only the scene app does.

## Work

1. **Output path.** A second backend beside `xr.cpp` that starts OpenVR as an overlay app, creates the screen overlay
   and places it (in front of the user at start, then where they leave it). Keep `PrxFrame` as the interface so the
   managed side changes as little as possible.
2. **Textures.** Hand the packed eye texture to `SetOverlayTexture` from the existing `Gpu` layer
   (`gpu_create_d3d11` / `gpu_create_d3d12`): `TextureType_DirectX` for D3D11, `TextureType_DirectX12` with
   `D3D12TextureData_t` for D3D12. Godot games run on D3D12.
3. **Input.** The controllers belong to the scene app, so in this mode:
   - controller-as-keyboard/mouse and controller-as-gamepad are off; the player uses keyboard and mouse or a real
     gamepad;
   - the VR menu becomes its own overlay driven by SteamVR's laser (`VROverlayInputMethod_Mouse`, mouse events);
   - no head aim, no turning, no recenter on the game side.
4. **Setting.** "Show over another VR app" (name to settle) in the app's game page and the VR menu's View tab, offered
   only in 3D screen and VR screen and only when the active runtime is SteamVR. **Around the screen** is hidden: the
   other app's world is around the screen.
5. **Runtime lifecycle.** SteamVR starting late, quitting or restarting mid-game: the game stays flat and the overlay
   comes back, as the OpenXR path already does.
6. **Tests.** A harness case on the SteamVR null driver with a dummy scene app running: overlay created, SBS flag set,
   both halves non-empty, game window still flat on the desktop, Remove VR still byte-identical.

## Runtimes

| Runtime                            | Overlay apps from another process | This mode                    |
| ---------------------------------- | --------------------------------- | ---------------------------- |
| SteamVR (Windows, Linux)           | Yes, OpenVR overlays              | Yes                          |
| Virtual Desktop running SteamVR    | Yes, through SteamVR              | Yes                          |
| Virtual Desktop VDXR               | No                                | No                           |
| Meta runtime (Link, Air Link)      | No                                | No                           |
| Monado, WiVRn                      | `XR_EXTX_overlay`                 | Later, see below             |

## Later: Linux through `XR_EXTX_overlay`

WristXR already opens an overlay session with `XR_EXTX_overlay` on Monado (`crates/vr/src/xr.rs` in the WristXR repo).
The same OpenXR path in PortXR would keep the projection and quad layers it has now, adding only the overlay session
info. Worth doing after the SteamVR path ships.

## Prior code to borrow

WristXR's SteamVR overlay code: `crates/vr/src/ffi.rs` and `crates/vr/src/lib.rs` (Rust, Vulkan). It is a reference for
overlay creation, placement, SBS flags and laser input, not a drop-in: PortXR's native side is C++ on D3D11 and D3D12.

## Open questions

- Where `openvr_api.dll` comes from: shipped in the game folder (Remove VR must take it out again) or loaded from the
  SteamVR install.
- Frame pacing: an overlay is not tied to the runtime's frame loop. Check that the game's own frame rate gives a
  steady screen and that the VR app's frame times hold with both running. Test with VRChat and with a demanding VR
  game.
- Whether the screen should follow the play space or stay put when the scene app moves the player.
- GPU load: the scene app plus a game rendering two eyes. Measure on a mid-range card before deciding how to
  present it.
