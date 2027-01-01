<p align="center"><img src="host/OpenGlass.svg" width="92" alt="OpenGlass attitude indicator"></p>

# OpenGlass

Put your aircraft’s own cockpit displays on extra monitors, a tablet or a phone. OpenGlass captures the instruments rendered by **Microsoft Flight Simulator 2024** and **X-Plane 12**. The Windows app is free and open source.

**[Download OpenGlass for Windows x64](https://github.com/tgcbraun/OpenGlass/releases/latest)** · [Quick start](QUICK-START.txt) · [Aircraft guide](AIRCRAFT.txt) · [Release notes](CHANGELOG.md)

## Set up your first panel

1. Download the **win-x64.zip** asset from Releases and extract the whole folder outside the simulator. The app includes the .NET runtime.
2. For a first installation, close your simulator and run **OpenGlass.exe**. Choose **MSFS setup** or **XP12 setup** and install the component for your simulator. Check the [MSFS module guide](docs/MSFS-MODULE.txt) if another add-on already uses `version.dll`.
3. Load a powered aircraft and select a source in OpenGlass. Check the instrument and seat in the full preview. Drag a rectangle around the instrument and move its window to another display.
4. If one image contains several instruments, use **Duplicate** and give each window its own crop. **Save as** keeps the layout. **Fly** hides the editor. Use **Ctrl+Alt+F9** to return to Edit with the default shortcut.

**Upgrading to 0.3.9?** Exit the previous app and extract the full ZIP to a new folder. Close X-Plane and choose **XP12 setup → Update plugin → Recheck** in the new app. Keep the 0.3.4 MSFS module. If upgrading from 0.3.3 or earlier, close MSFS and choose **MSFS setup → Update module → Recheck** to enable independent capture. Update the optional startup path if needed.

## What’s new in 0.3.9

- OpenGlass now supports magenta route capture across the Boeing 737 family in X-Plane 12, including the default 737-800, Zibo standard and 4K, and LevelUp 600, 700, 800, 900 and 900ER.
- With X-Plane closed, choose **XP12 setup → Update plugin → Recheck**. Keep using **3D panel · lit** and your existing crops. The MSFS module is unchanged.

[Check your 737 navigation displays](docs/X-PLANE.md#boeing-737-family)

### Included from 0.3.7

Bookmark the full tablet link once. OpenGlass remembers the LAN token and your verified display and touch choices by default. Next time, enable LAN and open your bookmark. A tablet opens the only shared display automatically. Supported desktop panels restored from profiles also start with touch enabled.

### Included from 0.3.6

MSFS setup can now find Xbox app and Microsoft Store installations when Windows registers the game on one drive and stores its files on another. If Steam is also installed, check which folder is selected. For Xbox, choose the game's **Content** folder or its parent, then click **Recheck**. Keep an existing matching module.

### Included from 0.3.5

Reduced desktop windows smooth fine text, ticks and diagonal lines. Choose **1:1** for native detail. MSFS setup improves Xbox app and Microsoft Store folder verification and shows manual steps when verification or installation fails. Never overwrite an existing DLL.

### Also included from 0.3.4

The updated MSFS module can capture two to four desktop sources independently, up to 1,048,576 pixels each. **Balanced** targets 16 FPS per eligible source. Larger sheets still share a limit. Change rates in **Settings** while flying. Try **Lower load** if you notice stutters. MSFS setup also accepts a folder or pasted path for Xbox app and Microsoft Store installations.

## Profiles and recovery

- **MSFS feed recovery.** Desktop panels keep their crops during temporary interruptions. If MSFS replaces a texture, OpenGlass checks for the same instrument before switching. The dashboard flags a held frame immediately and touch stops. The window shows **PAUSED** after more than three seconds without a fresh frame. If the instrument page has been replaced, select the source manually and check the seat.
- **Aircraft profiles.** Re-save an existing profile after assigning your displays. Hover over the profile name to check how many displays can be matched on this PC. OpenGlass can reconnect uniquely identified instruments and restore their crops in Edit. Verify every seat and select any remaining sources manually.
- **Profile replacement.** Choose an existing profile in **Save as** and confirm. **Profiles → Previous** recovers the prior save.

## Tablet viewing and touch

OpenGlass starts locally. On a trusted home network, enable LAN sharing and choose **Share source**. Scan the QR code in the app. The link gives access to the entire source, including areas outside the crop. Anyone with the link can operate supported instruments when touch is enabled. Turn off touch for viewing only. Keep the link and QR code private. Traffic uses plain HTTP.

Keep the PC address and port unchanged for bookmarks. For MSFS, open the matching desktop panel and wait for fresh, verified pixels. For X-Plane, use a unique named instrument on the same aircraft model. If the instrument cannot be verified, share it manually each session. One shared display can receive tablet input at a time.

**Stop sharing** forgets one display. **Disable LAN** disconnects viewers. **Regenerate token** revokes old links and clears all sharing permissions. Turn off **Remember shared displays** for manual approval every session or **Remember LAN token** for a fresh link each time.

## Help and development

- [Full guide and troubleshooting](START-HERE.txt) · [X-Plane installation and aircraft notes](docs/X-PLANE.md)
- [Report a problem](https://github.com/tgcbraun/OpenGlass/issues/new/choose) with the simulator version, aircraft, seat, display and camera view. Please omit session links, private paths and aircraft files.
- [Build and test on Windows](docs/BUILD.md). Run `pwsh -NoProfile -File .\Verify.ps1` for fixture assertions. Close MSFS and OpenGlass before running the full suite.

For flight simulation only. The native components are unsigned. Instrument availability, input and performance vary by aircraft. Test your setup while parked.

## License and credits

OpenGlass is an unofficial modification based on [Glass Cockpit DLSS Fix by IFreemz](https://github.com/IFreemz/msfs2024-glass-cockpit-dlss-fix). OpenGlass adds instrument capture, desktop panels, browser viewing, profiles, supported touch controls and X-Plane integration. Distributed under [GPL-3.0-only](LICENSE) with the additional terms in [NOTICE.md](NOTICE.md). See [third-party notices](THIRD_PARTY_NOTICES.md).
