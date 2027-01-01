# Changelog

## OpenGlass 0.3.9

- OpenGlass now supports magenta route capture across the Boeing 737 family in X-Plane 12, including the default 737-800, Zibo standard and 4K, and LevelUp 600, 700, 800, 900 and 900ER.
- With X-Plane closed, choose **XP12 setup → Update plugin → Recheck**. Keep using **3D panel · lit** and your existing crops. The MSFS module is unchanged.

## OpenGlass 0.3.8

- Restored the solid magenta route on Zibo 737-800 navigation displays. The X-Plane plugin reads the lit panel after the aircraft draws the route. Keep using **3D panel · lit** and your existing crops.
- Close X-Plane and use **XP12 setup → Update plugin → Recheck** in OpenGlass 0.3.8. The MSFS module is unchanged.

## OpenGlass 0.3.7

- Bookmark the tablet link once. OpenGlass remembers the LAN token, approved displays it can verify and their touch permissions by default. LAN still starts off.
- Open a single shared display automatically on the tablet. Supported instruments restored from a desktop profile now start with local touch on.
- Use **Regenerate token** to disconnect viewers, revoke the old link and clear sharing permissions. Turn off either Remember option for more control over what carries over.
- No simulator component update required.

## OpenGlass 0.3.6

- Fix **Xbox folder mismatch** when the Microsoft Store registration points to a different drive from the Xbox game folder.
- Recognize the running Xbox edition when Steam is also installed. Keep protected folders and user-selected links blocked.
- Keep the MSFS module from 0.3.4 or 0.3.5 and the existing X-Plane 12 plugin.

## OpenGlass 0.3.5

- Smooth reduced desktop displays while keeping native detail at 1:1 and preserving crop and touch coordinates.
- Fix Xbox app and Microsoft Store installation path lookup on Windows. Explain verification failures and show manual installation steps when needed.
- Reduce distracting PAUSED flashes during brief MSFS interruptions. The panel warns after more than three seconds since the last fresh frame. Held frames remain unavailable for input.
- Keep the 0.3.4 MSFS module and the 0.3.1 X-Plane plugin. The tested app displays 0.3.5-dev.

## OpenGlass 0.3.4

- Capture two to four eligible MSFS desktop sources independently with the updated DLL. Use **MSFS setup → Update module** with MSFS closed.
- Adjust rates in **Settings** while flying. Balanced targets 16 FPS per eligible source. Lower load shares 12 FPS across sources. The X-Plane 12 plugin rate is independent and the plugin is unchanged.
- Reconnect uniquely identifiable displays when loading a saved profile on this PC. Save existing profiles again after assigning displays.
- Select the MSFS installation folder or paste its path, including Xbox app and Microsoft Store installations.

## OpenGlass 0.3.3

- Reduce the time spent copying and displaying MSFS 2024 instrument images. Request the next waiting source sooner.
- Add an optional higher shared capture limit via `Start-MSFS-16.cmd`. In a two-panel PMDG 777 test, each panel received about 50% more frames per second than at the standard setting. Simulator FPS was not measured.
- Keep the standard launch settings, MSFS capture DLL and X-Plane 12 plugin unchanged.

## OpenGlass 0.3.2

- Keep desktop crops and duplicate panels assigned through temporary MSFS catalog gaps. Follow a replacement texture only after a fresh match to the original instrument page.
- Keep the last desktop frame visibly paused during MSFS interruptions and block input until fresh pixels arrive. Keep local browser crops on same-source interruptions and require fresh approval for dropped LAN shares.
- Include desktop omission and recovery counts in the local target list. Keep the 0.3.1 MSFS module and X-Plane plugin.
- Restore the saved crop when a chosen image matches the native dimensions. Auto-load a preferred layout in Edit for the detected MSFS aircraft title or X-Plane model. Sources and sharing remain manual.
- Select an existing profile in Save as and confirm replacement. Previous recovers the prior save.
