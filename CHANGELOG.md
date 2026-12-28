# Changelog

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
