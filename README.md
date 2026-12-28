<p align="center"><img src="host/OpenGlass.svg" width="92" alt="OpenGlass attitude indicator"></p>

# OpenGlass

Put your aircraft’s own cockpit displays on extra monitors, a tablet or a phone. OpenGlass captures the instruments rendered by **Microsoft Flight Simulator 2024** and **X-Plane 12**. The Windows app is free and open source.

**[Download OpenGlass for Windows x64](https://github.com/tgcbraun/OpenGlass/releases/latest)** · [Quick start](QUICK-START.txt) · [Aircraft guide](AIRCRAFT.txt) · [Release notes](CHANGELOG.md)

## Set up your first panel

1. Download the **win-x64.zip** asset from Releases and extract the whole folder outside the simulator. The app includes the .NET runtime.
2. For a first installation, close your simulator and run **OpenGlass.exe**. Choose **MSFS setup** or **XP12 setup** and install the component for your simulator. Check the [MSFS module guide](docs/MSFS-MODULE.txt) if another add-on already uses `version.dll`.
3. Load a powered aircraft and select a source in OpenGlass. Check the instrument and seat in the full preview. Drag a rectangle around the instrument and move its window to another display.
4. If one image contains several instruments, use **Duplicate** and give each window its own crop. **Save as** keeps the layout. **Fly** hides the editor. Use **Ctrl+Alt+F9** to return to Edit with the default shortcut.

**Upgrading from 0.3.1 or 0.3.2?** Exit OpenGlass and run the new app from a fresh extraction. Keep the existing MSFS module or X-Plane plugin. No simulator restart is needed. If you moved the app and use optional MSFS startup, update its path later with MSFS closed.

## What’s new in 0.3.3

MSFS 2024 desktop panels now copy images more efficiently and refresh as frames arrive. For a higher shared capture limit, exit OpenGlass and run **Start-MSFS-16.cmd**. In a two-panel PMDG 777 test, that setting delivered about **50% more frames per second per panel** than the standard setting on the same build. Simulator FPS was not measured. If you notice stutters, restart with **OpenGlass.exe** for the standard limit.

## Profiles and recovery

- **MSFS feed recovery.** Desktop panels keep their crops during temporary interruptions. If MSFS replaces a texture, OpenGlass checks for the same instrument before switching. A frozen display is marked **PAUSED** and touch is disabled until fresh frames return. If the instrument page has been replaced, select the source manually and check the seat.
- **Aircraft profiles.** Open a preferred layout automatically for a detected aircraft. Select each source again to verify the seat. A matching image size restores the crop.
- **Profile replacement.** Choose an existing profile in **Save as** and confirm. **Profiles → Previous** recovers the prior save.

## Tablet viewing and touch

OpenGlass starts locally. On a trusted home network, enable LAN sharing and choose **Share source**. Scan the QR code in the app. The link gives access to the entire source, including areas outside the crop. Anyone with the link can operate supported instruments when touch is enabled. Turn off touch for viewing only. Keep the link and QR code private. Traffic uses plain HTTP.

## Help and development

- [Full guide and troubleshooting](START-HERE.txt) · [X-Plane installation and aircraft notes](docs/X-PLANE.md)
- [Report a problem](https://github.com/tgcbraun/OpenGlass/issues/new/choose) with the simulator version, aircraft, seat, display and camera view. Please omit session links, private paths and aircraft files.
- [Build and test on Windows](docs/BUILD.md). Run `pwsh -NoProfile -File .\Verify.ps1` for fixture assertions. Close MSFS and OpenGlass before running the full suite.

For flight simulation only. The native components are unsigned. Instrument availability, input and performance vary by aircraft. Test your setup while parked.

## License and credits

OpenGlass is an unofficial modification based on [Glass Cockpit DLSS Fix by IFreemz](https://github.com/IFreemz/msfs2024-glass-cockpit-dlss-fix). OpenGlass adds instrument capture, desktop panels, browser viewing, profiles, supported touch controls and X-Plane integration. Distributed under [GPL-3.0-only](LICENSE) with the additional terms in [NOTICE.md](NOTICE.md). See [third-party notices](THIRD_PARTY_NOTICES.md).
