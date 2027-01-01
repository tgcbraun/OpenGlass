# OpenGlass 0.3.8 · X-Plane 12 guide

Windows x64. Start with a parked, powered aircraft. The target environment is X-Plane 12.4.5 with Vulkan and its OpenGL bridge. Keep your usual Zink setting. An unsigned native plugin can affect frame times, hang or crash the simulator. No aircraft compatibility is certified.

## Upgrade to 0.3.8

Use the plugin included with this release. See AIRCRAFT.txt for observed compatibility.

Save your layout, exit the old desktop app from its tray and close X-Plane. Extract this ZIP into its own folder. Open **OpenGlass.exe → XP12 setup**. Check the location, especially with multiple simulators installed. Use **Browse** to pick the correct **X-Plane.exe**. Click **Update plugin** and then **Recheck**. The app compares the installed file with the exact packaged build. Restart X-Plane and reopen browser viewers with the new link.

Updates and removals save the previous plugin in **OpenGlass Backups** under the X-Plane installation, outside the active plugins directory. If the file is unrecognized, setup leaves it alone. Check its origin before manually moving it outside Resources/plugins. Keep a copy and avoid combining builds.

## Hot Start Challenger 650

1. Check for **OpenGlass 0.3.8** in Plugin Admin. Load the Hot Start Challenger 650 at a stand with its displays powered in the 3D cockpit. Check for **CL60** in OpenGlass. Leave the aircraft's pop-outs closed.
2. Select a panel or use **+ Add**. Choose **CL650 · Captain PFD** and **CL650 · Captain MFD**. Compare both first officer displays with the right seat. Change the MFD page in the aircraft to confirm that the correct view updates.
3. Check CDU 1, 2 and 3, the standby instrument and the clock. Each source shows the physical screen at its current power and brightness. Controls stay in the aircraft. Share only the intended displays.
4. The normal gauge pass can be black. The named sources use a later capture of the 4096-square panel. Each main display is 1534 × 2046. Open only the displays in use. More simultaneous views can reduce the update rate.
5. If the names never appear or the images differ, save the target list and report the aircraft build and display settings. Avoid restoring old crops until the instrument and seat match.

## Exterior views

Start in the powered 3D cockpit. Select your displays and share individual sources if desired. Switch to chase view for at least ten seconds. When X-Plane stops drawing a cockpit layer, each desktop or browser viewer keeps its last image with a **Paused** label. Treat those readings as frozen. Touch is suspended and the host stops requesting transfers for that layer. Other sources that keep delivering frames stay live. OpenGlass leaves the camera and rendering settings alone.

Return to the cockpit. The label should clear and the same panels should resume on new frames. Check a changing clock or ND range. Previously approved shares survive this camera change. A new viewer opened during a pause waits for fresh pixels. Revoking a share, losing the connection or reloading the aircraft still clears the affected views. Recheck all assignments after a reload.

## Capture rates

- Select named CL650, ToLiss, Q4XP, E-Jet or Rotate MD-11 sources. The plugin reads only the needed regions into one buffer. Duplicate viewers reuse a region. A browser or desktop viewer of the entire parent sheet requires full capture.
- For manual 3D panel crops such as LevelUp, set up the rectangles in Edit, then enter **Fly**. Crops transfer together if their combined area is smaller than the sheet and no full view is required. Return to Edit to restore the complete preview. Browser-only manual crops remain local to the browser.
- Native X-Plane capture targets 30 fps by default. Choose **Settings** on the dashboard or tray to save a plugin rate on this PC. The tray's **X-Plane panel rate** shortcut adjusts only the current session. Use `OpenGlass.exe --xp-fps 20` to set the startup target from 1 to 30. A global `--fps` also applies unless overridden. The plugin rate is independent of FlightFactor remote displays, window capture and MSFS Direct.
- Compare cockpit frame times while parked with OpenGlass closed, streaming and idle. Compare steady scenes and allow time for aircraft startup. **Save target list** includes the requested rate, whether the last transfer used regions and its byte count. Delivered frames can contain repeated pixels when the add-on updates slowly.

## FlyJSim Q4XP

Use the 0.3.8 plugin with the 0.3.8 host.

1. Load a powered Q4XP and face the 3D cockpit. Run **OpenGlass.exe**. The five named sources follow the cockpit from left to right. Choose **Q4XP · Captain PFD** and **Q4XP · Captain MFD** first. Use **+ Add** for **Engine display**, **First officer MFD** and **First officer PFD**.
2. All five are view only. Change one MFD page in the cockpit and compare both sides. A display switch changes the contents of that position. Reselect after aircraft changes.
3. The five views share one transfer of the requested areas of the lit 4096 × 4096 panel. Detection uses the DH8D code, sheet size and a matching 430 × 240 native GNS 430 callback observed on v1.39.3. If the names are missing, inspect **3D panel · lit** under **All surfaces** and save a target list.
4. Share a named source to send only its 512 × 691 region. Sharing the raw panel exposes the entire sheet, including the aircraft tablet.
5. Compare the captain MFD map and lower strip against the cockpit. With the Q4 FMS loaded, **All surfaces** can show **Q4XP panel · late lit**. The named displays prefer this later point in the same frame and fall back to **3D panel · lit** if unavailable. Check the map itself even if the lower strip is visible.

## Rotate MD-11P and MD-11F

No aircraft modification or pop-out is required. The late panel read uses the same timing as RC 4.9.

1. Load a powered MD-11 in the 3D cockpit. Allow time for alignment and for the three MCDUs to finish starting. Choose **MD-11 · Captain PFD** and **MD-11 · Captain ND**. Use **+ Add** for EAD, SD, both first officer displays, three MCDUs and EFB. All ten are view only.
2. Verify each position against the cockpit. The names describe the normal layout. A display transfer can change the page shown. While parked change one ND range or SD page in the cockpit and check the matching viewer. Reselect sources after switching variants.
3. Use **LAN sharing** to share individual named instruments. **All surfaces** also lists **Rotate panel · late lit**. Sharing that source sends the full sheet including the tablet. The standard 3D panel can show a working tablet with dark flight displays. The two generic CDU 739 sources can show unrelated default pages.
4. If the names never appear, verify 0.3.8 in Plugin Admin, return to the powered cockpit and save the target list. Check the diagnostics table below. Older plugins still work for earlier aircraft.

## X-Crafts E-Jets Family

Choose the named sources for faster capture.

1. Load a powered aircraft and face the 3D cockpit. Choose **E-Jet · PFD** and **E-Jet · MFD**. Use **+ Add** for EICAS, CDU, EFB, Standby and Clock. Check orientation and the moving clock. Change the MFD page in the cockpit to verify it.
2. The seven named views share one transfer of selected regions from the lit 4096 × 4096 panel. There is one PFD region and one MFD region. Duplicating one shows the same image on both viewers. No seat-specific switching is inferred. The EFB view covers the X-Crafts tablet page. A separate AviTab overlay is outside that region.
3. For tablet viewing, share a named source under **LAN sharing**. OpenGlass extracts that region before sending it. A further manual crop is local to the viewer. Sharing **3D panel · lit** grants the full sheet, including the tablet.
4. If a region looks incorrect, enable **All surfaces** to inspect the full lit sheet and crop manually. The native CDU source also remains available. Profile positions and crops work as usual. Reselect sources after a reload.

Capture and MFD input support the E170, E175, E190, E195 and Lineage 1000 (E19L). Detection also requires a 4096-square lit layer and a 300 × 330 CDU. Parked tests covered the E175 and E190 in X-Crafts v2.1.0. Verify other models and versions before use.

### E-Jet MFD mouse and touch

After an aircraft change, reselect the new **E-Jet · MFD**, share it again for tablet use and check the new binding. The host checks that the aircraft reported by X-Plane still matches the displayed model before sending a command.

On the named E-Jet MFD, leave **MFD input** enabled for that desktop viewer. Click **Map**, **Plan** or **Systems** across the top of the floating instrument. **Tap the active tab again to open its menu.** Wait for the cyan outline, then tap a label or its checkbox. Use the small **X** to dismiss the list. **Weather** at bottom center opens separately.

| Menu | Supported actions |
|---|---|
| Map and Plan | Toggle Navaids, Airports, WPT Ident, Progress and Vert Prof. Plan remains waypoint centered. |
| Map | Toggle Missed APPR and TCAS display. Select Weather, Terrain or Off. |
| Systems | Choose Status, Flight Ctrl, Hydraulics, Fuel, Electrical, ECS or Anti-Ice. |
| Weather | Select WX, GMAP, STBY or OFF. Toggle FSBY OVRD. WX and GMAP also support SECT, STAB OFF and VAR GAIN. With VAR GAIN checked, tap the left or right half of the gain value to decrease or increase it. ACT and TURB require WX. |

These settings affect the simulated aircraft. Grey maintenance items, TGT, RCT and the separate bottom TCAS button are inactive. Aircraft Centered is unavailable in the tested aircraft. Moving and right-drag cropping remain available in Edit. Click-through in Fly takes priority over desktop input. Changing sources clears the switch.

In the browser, touch starts enabled. For a tablet, enable LAN on a trusted network and share the named MFD. Leave **Include touch** checked for control, or uncheck it for viewing only. On the tablet select that MFD. Crop and fullscreen work with touch. Use **Exit** in fullscreen. The link carries permission for all holders over unencrypted HTTP. **Revoke touch** keeps viewing available. Stopping sharing, disabling LAN or losing the source removes the grant. A saved layout carries no permissions.

**If the tablet shows video but taps do nothing**

1. Select the shared MFD in the PC's LAN dialog. **Revoke touch** means permission is already granted. Leave that dialog open.
2. On the tablet, select **E-Jet · MFD**, wait for **Streaming**, then check for **Touch on**. If switched off, press **Enable touch**. Make a short stationary tap on **Plan**. A teal ring marks where the browser sent a tap.
3. Check the PC beside **Revoke touch**. **Waiting for tablet tap** means no tap has arrived for this grant. **Inactive control** means the tap arrived outside an active control. **Sent to X-Plane** means the simulator API accepted the request. The count covers everyone with the link and clears when the grant ends.
4. A pause in frames suspends touch until the same stream resumes. A reconnect discards pending taps. An explicit browser opt-out survives a reconnect on the same display. Revoking on the PC always blocks input.

Input uses X-Plane's [local Web API v2](https://developer.x-plane.com/article/x-plane-web-api/) on 127.0.0.1 port 8086. The display plugin can still work if this API is unavailable. Check the API and aircraft version if the PC reports **Check XP API** or **Check simulator**. Wait for a new frame between taps. The EFB and CDU are view only.

## FlightFactor 777F, 777-200ER and experimental 777-300ER

On a first installation with X-Plane closed, copy the packaged X-Plane/OpenGlass folder to Resources/plugins. Exit the old desktop host from its tray and launch **OpenGlass.exe**. No special launcher, browser tab or pop-out is required.

1. Load and power the 777. The OpenGlass plugin supplies the aircraft code and connection status. The desktop checks for the aircraft's local Remote Devices service every few seconds. The named sources take priority. **All surfaces** also shows generic layers, which can be blank on the 777.
2. Start with **777 · Captain outboard (PFD)** and **777 · Captain inboard (ND)**. These are physical display positions. Verify their current contents and seat against the cockpit. Use **+ Add** for upper center, lower center, first officer inboard and outboard, EFB 1 and EFB 2. EFBs are view only. Change pages in X-Plane.
3. Test a captain range change and reversal while parked. Move and resize both viewers. Verify the other seat stays independent. Try **Duplicate** for a second crop of one feed. Save a profile and reselect the named sources on load.
4. If only generic layers appear, check that the aircraft provides its remote instrument pages on this PC. The display port defaults to 18390 (base port plus three). If customized, run `OpenGlass.exe --ff-port 18390` with your actual display port. No firewall change or LAN mode is needed. After an aircraft change or service loss reselect any disconnected sources.

### Electronic checklist

Open **CHKL** on **777 · Lower center** in the cockpit. Select that named source and use the floating panel or browser. **CHKL input** starts checked. Test **Normal Menu** first. Wait for each page change and check the result against the simulator. Keep **Click-through in Fly** off to use the desktop panel. The dashboard preview crops only.

When sharing this display, **Include touch** starts on. All LAN link holders can operate the checklist, including resets and overrides. Uncheck before sharing for video only, or select **Revoke touch** afterward. The tablet starts with **Touch on** when allowed. In the local browser switch touch off before sharing to share for viewing only.

OpenGlass checks for the three checklist header keys on the displayed image and the latest powered lower-center feed. A different page, modified graphics, unusual brightness or a different aircraft version may prevent recognition. If **Open CHKL** persists, check the page in the cockpit. Other displays and both EFBs remain view only. Input uses the local Remote Devices service. Never expose its port for tablet use.

The adapter checks for a 777 ICAO hint and all six display IDs. The 777F (B77L) has live checklist navigation evidence. The 200ER (B772) has live display evidence. The 300ER (B77W) requires a matching Remote Devices service and has only synthetic coverage. Connections use IPv4 loopback and require X-Plane as the server process. Browser sharing sends selected pixels through the existing OpenGlass controls. Protect EFB contents when sharing. The plugin transfer counter excludes these streams.

## ToLiss A330-900

1. Use the 0.3.8 plugin and 0.3.8 host with the ToLiss A330-900 v1.3 (A339). Leave native pop-outs closed. Let the powered cockpit finish loading and any window resizing finish before starting **OpenGlass.exe**.
2. Select an existing panel or **+ Add**. Choose **A330-900 · Captain PFD**, **Captain ND**, **First officer PFD**, **First officer ND**, **Upper ECAM** or **Lower ECAM**. These six displays are view only. Check both seats and the ND range against the cockpit before sharing. Recheck after aircraft changes.
3. The tested layout has six 750 × 750 images at normal display resolution. The host rejects other sizes. The order can change in other versions. The auxiliary sheet alone does not contain these instruments. The aircraft EFBs and MCDUs are outside this test.
4. If the names are missing, check for **OpenGlass 0.3.8** in Plugin Admin. Confirm the aircraft, return to the cockpit and wait a few seconds. For a local diagnostic, exit the desktop host and launch **Start-ToLiss.cmd**. Look for **OpenGlass A339 bridge** in X-Plane's Log.txt. The trace lists dimensions and formats. It does not record images.

**Stability note.** X-Plane exited unexpectedly during one startup with native instrument windows present. The log shows a metadata scan followed by window rebuilds. The cause remains unknown. Subsequent testing with the cockpit fully loaded and native pop-outs closed succeeded. If this recurs, keep the log, close X-Plane and restore the previous plugin from your backup.

For the HUD or AviTab, enable **All surfaces** and select **A330-900 · Auxiliary panel**. These native-pixel crops matched the tested 4096 × 4096 sheet. AviTab must be installed and active for its area to light up. Sharing the auxiliary sheet exposes the entire sheet, including any tablet content, regardless of the desktop crop.

| Area | X | Y | Width | Height |
|---|---:|---:|---:|---:|
| HUD | 1818 | 12 | 1248 | 1024 |
| AviTab | 142 | 3440 | 1024 | 640 |

## ToLiss A319 and A321 owner test

A319, A321ceo and A321neo detection is experimental. These aircraft have only been tested with simulated panel images. The starting crops use the A320 layout. Please verify them locally before sharing anything.

1. Install the 0.3.8 plugin and 0.3.8 host. Load a powered aircraft in the 3D cockpit with native pop-outs closed. Wait for the variant to finish loading. Check the aircraft code in OpenGlass. Expect **A319**, **A321** or **A21N**. The A321neo can initially report A321.
2. Select a panel or use **+ Add**. Choose **ToLiss · Captain PFD** and **ToLiss · Captain ND**. Check the full borders and compare the readings with the cockpit. Change only the captain ND range, confirm the first officer ND stays unchanged and restore the range.
3. Check both PFDs, both NDs, upper and lower ECAM and standby. Confirm a lower ECAM page change. If you use Display Resolution Fallback, repeat after the change. Reselect sources after a variant, aircraft or resolution change. Check the seat before granting LAN access again.
4. If a crop is off, enable **All surfaces**, choose **ToLiss panel · late lit** and crop that sheet manually. Keep the whole sheet local because it can contain other instruments and tablet information.
5. To report an issue, include the aircraft version, variant, X-Plane version, resolution setting and **Save target list** export. For missing sources, check the plugin version in Plugin Admin and try the optional timing diagnostic below. If only the crop is wrong, include the corrected X, Y, W and H from the full sheet. Keep aircraft files and private cockpit imagery on your PC.

## ToLiss A320 and experimental A340-600

1. Use the 0.3.8 plugin with the 0.3.8 host. Load the powered aircraft in the 3D cockpit with simulator pop-outs closed. Run **OpenGlass.exe**. No other capture app or aircraft modifications are required.
2. Choose **ToLiss · Captain PFD** and **ToLiss · Captain ND**. Use **+ Add** for upper and lower ECAM, first officer ND and PFD, and standby. The labels describe the normal cockpit positions. Transfers and power state can change the contents. These sources are view only.
3. While parked, change only the captain ND range. Verify the correct side updates, restore the range and check both ECAM pages. Move and resize a window. Try exterior view for five seconds and return. X-Plane may suspend drawing while outside.
4. Share a named instrument for a single display. **All surfaces** also lists **ToLiss panel · late lit**. Sharing that full sheet exposes other displays and may include private tablet content. Full panels transfer much more slowly. Earlier gauge layers may be blank.
5. The plugin checks the A20N or A320 code and ToLiss A320 systems signature, or A346 and the ToLiss Airbus systems signature. It requires a 4096-square panel. Reselect after aircraft reloads or changes to Display Resolution Fallback. Other aircraft layouts and versions need separate validation. The A330-900 uses separate devices as described above.

### Optional timing diagnostic

If named screens are blank, close OpenGlass from the tray and run **Start-ToLiss.cmd**. Leave all sources unselected until the check finishes. Use **Recheck** after power-up. A viewer pauses the diagnostic. With a matching plugin it checks the late lit texture alongside up to eight panel and gauge timings. It samples two frames per available layer and stops. A brightness count alone cannot verify seat, motion or power. Normal capture needs only **OpenGlass.exe**.

**Save target list** includes layer labels, frame counts (−1 for timeout) and six brightness counts in captain PFD, captain ND, first officer PFD, first officer ND, engine and system display order. The score uses the lower of two samples on a four-pixel grid. It can miss dim displays. No images are saved. The plugin logs up to 16 diagnostic lines with callback order, viewport and attachment type. Keep unrelated log content private.

## Zibo 737-800

Update the plugin as described above. Check **OpenGlass 0.3.8** in Plugin Admin. With the cockpit powered and a route active, select **3D panel · lit**. Keep your saved crops or duplicate the sheet and crop one navigation display per window. Compare the solid magenta legs and turns with the cockpit on each side.

A pilot confirmed the route line on Zibo 4.05.35 during development. OpenGlass waits for later drawing on the 2048 × 2048 sheet when available. If only labels and dashed marks appear, check the plugin version and the same route in the cockpit. Report the aircraft build and display settings. Other variants and graphics configurations may differ.

## LevelUp 737-800

Choose **3D panel · lit** and verify that the powered screens appear. Duplicate the panel and crop a different instrument from the same sheet in each window. Check both seats before saving. Recheck after a change of aircraft or resolution.

## Other capture options

### ToLiss A320 window fallback

Experimental only. Both viewers reportedly went dark during a move even with the originals open. The cause remains unresolved.

1. With the displays powered, open the captain's left and right displays yourself. Use ToLiss's pop-out control so each has a separate Windows title bar. An overlay inside the simulator has no independent window to capture.
2. Leave both originals open and unminimized. Enable **All surfaces**. In Panel 1 choose **ToLiss Captain Left DU · window**. In Panel 2 choose **ToLiss Captain Right DU · window**. Check them against the cockpit. The display switch can change what each DU shows. Check the ND range on one side and look for a matching change.
3. If both title bars say **X-Plane Personal Edition**, check **All surfaces**. Select each **X-Plane window · verify** candidate by size and verify the image before naming or sharing it. Numbers are temporary. The local browser lists candidates directly. Keep the main simulator window larger than both DUs. The filter requires a visible X-System window at least twice the candidate's area, a nearly square candidate and a maximum client dimension of 2048 pixels. The filter can include other X-Plane windows.
4. Place, duplicate, crop and save as usual. OpenGlass captures the centered square with a 10-pixel inset observed on this A320. Its resolution depends on the original window size. Size the original first. Closing, minimizing, retitling or resizing it can invalidate the selection and sharing grant. Choose it again after restoring. A saved layout cannot open a DU for you.

The host uses [Windows Graphics Capture](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow) on demand on Windows 10 version 2004 or later. Windows may outline the original while capturing. Use one X-Plane instance. Only specific X-Plane-owned titles qualify. The two captain windows were tested parked. Other titles, scaling and aircraft versions need checking. Browser and LAN viewers use the same source and permission rules. A LAN grant exposes the whole captured square even if the viewer crops it. The plugin frame counter excludes Windows captures.

### Optional native timing test

Exit the regular host from the tray and run **Start-XP-Timing.cmd** with the included plugin. Compare **Before gauges · lit** and **Before gauges · unlit** against **3D panel · lit** and **3D panel · unlit**. Watch for a changing instrument, since earlier pixels can be stale or blank. Save the target list and note which source responded. Exit the diagnostic host and use OpenGlass.exe for normal capture.

## Install once

1. Extract the complete ZIP outside either simulator. The Windows app includes its runtime. Save your profile and exit the old OpenGlass host from its tray menu.
2. With X-Plane closed, start OpenGlass.exe, select **XP12 setup** and check the folder. Choose **Install plugin**. For a manual installation copy the package's **X-Plane/OpenGlass** folder into **Resources/plugins** only if the destination does not exist. The final path is `Resources/plugins/OpenGlass/win_x64/OpenGlass.xpl`. Skip the MSFS module.
3. Start X-Plane and OpenGlass.exe in either order. The dashboard should change from **Waiting for simulator** to **X-Plane 12**. The aircraft code is a hint. For a known X-Plane process without a heartbeat check Plugin Admin and the OpenGlass line in Log.txt. A simulator restart is required after adding the plugin.
4. To uninstall, close X-Plane, open **XP12 setup** and choose **Remove plugin**. Other files stay in place. To roll back, copy your chosen backup into the original win_x64 folder as **OpenGlass.xpl** while X-Plane is closed, then use its matching desktop app. Keep the backup.

## First flight deck check

- In 3D cockpit view, try the named displays first if available. Otherwise choose **3D panel · lit**, then try **3D panel · unlit**. A layer may be dark or incomplete. **All surfaces** includes original layers, built-in devices and unnamed X-Plane window candidates.
- Look for live changes by adjusting the ND range on just one side or changing one CDU page. Verify orientation, both seats, colors, legibility and motion before saving. A blank layer with a frame counter is still a failed instrument check.
- Drag on the full preview to crop one display. Use **Duplicate** and crop another region. The two windows share one readback. Save a separate named profile for each aircraft and variant. Remove any unused slots before Fly. A LAN share exposes the entire selected layer, including all crops.
- Switch aircraft. The old images should clear and LAN sharing should reset. Choose the sources again. Verify the seat before restoring a saved group. Check day and night, cockpit and external views, and compare frame times with the host closed.
- Before changing aircraft, click **Save target list** after about ten seconds with a source selected, even if the image is blank. Keep the JSON with your test notes. Record the simulator and aircraft versions, camera, selected layer, expected instrument, what changed and whether simulator smoothness changed. Do not send session links or aircraft files.

See **AIRCRAFT.txt** for tested aircraft and experimental variants. Add-ons can use their own rendering paths. A panel file on disk does not guarantee a readable live image.

## Capture and diagnostics

The host follows the first active module. MSFS wins a simultaneous first poll. A running process is only a hint until a module reports in. A dropped heartbeat, aircraft reload or producer change clears subscriptions. The X-Plane plugin listens for 3D gauge passes and built-in device callbacks when the host is present. Standard capture reads the current nonzero XPLM framebuffer. For supported ToLiss aircraft, MD11 with the Rotate core plugin or DH8D with the Q4 FMS, OpenGlass identifies the 2048- or 4096-square color texture attached to that framebuffer and reads it later in the same draw cycle, before window drawing. It checks the context, size, cycle and active request again. For the A339 only, with the ToLiss signature and a valid lit sheet, the plugin checks metadata for up to 256 graphics names per draw, up to 9,216 names per sweep. Sweeps are separated by at least three seconds. It checks for groups of six nearby images with matching dimensions and formats. It rechecks each requested image before copying. The bridge can expose images from other plugins and the match can be wrong. Always inspect the image locally before sharing. Custom devices owned by other plugins may have no accessible pixels. See [Laminar drawing guidance](https://developer.x-plane.com/article/plugin-guidance-for-opengl-drawing/) and [built-in avionics callbacks](https://developer.x-plane.com/sdk/XPLMRegisterAvionicsCallbacksEx/).

The 4K limit is 16,777,216 pixels. One asynchronous readback can be in flight. A 4096-square source costs 64 MiB per sample. Complete sheets retain the 192 MiB/s budget, about 3 samples/s at 4K or 12 at 2K. Selected regions have a 320 MiB/s budget shared by the batch. All five Q4XP displays need 6.75 MiB per sample. All seven E-Jet views together are limited to roughly 24 fps. Late capture falls back to full capture if the driver lacks texture subimage readback. Actual delivery depends on the simulator, graphics driver, system and other sources. Test performance locally.

**Save target list** includes the simulator, sanitized ICAO hint, observed sources, recent history and three plugin counters. `frames` counts completed transfers for the aircraft. `passes` is a bit mask with bit 0 for lit, 1 for unlit and 2 + XPLMDeviceID for built-in avionics. Bits 29 and 30 indicate panel entry and exit, respectively, in either lighting mode. `diagnostics` combines observed conditions since aircraft load. A zero value does not guarantee meaningful pixels.

| Value | Meaning |
|---|---|
| 1 | No bridge framebuffer provided |
| 2 | Read buffer unavailable, different or multisampled |
| 4 | Unsupported viewport size or origin |
| 8 | OpenGL context or asynchronous functions unavailable |
| 16 | Readback allocation, fence or mapping failure |
| 32 | Gauge callback registration unavailable |
| 64 | Optional before-gauges callback registration unavailable |
| 128 | Optional panel entry callback registration unavailable |
| 256 | Optional panel exit callback registration unavailable |
| 512 | Rotate, Q4XP or ToLiss late callback unavailable |
| 1024 | Rotate, Q4XP or ToLiss panel texture or direct read functions unavailable |
| 2048 | Rotate, Q4XP or ToLiss attachment, graphics context or draw cycle changed before the read |

OpenGlass is an unofficial modification based on [Glass Cockpit DLSS Fix by IFreemz](https://github.com/IFreemz/msfs2024-glass-cockpit-dlss-fix). The X-Plane plugin is an independent addition.
