# Rebuild OpenGlass 0.3.9

Run `dotnet run --project tests/PresenterTests.csproj -c Release -- --lan-only` for isolated LAN checks. They use a temporary settings file and loopback. The desktop protects the token and approved display keys together in `%LOCALAPPDATA%\OpenGlass\LanToken.dat` using Windows DPAPI for the current account. The headless and offline hosts ignore the desktop file. After publishing, `node tests/host-smoke.mjs` checks the embedded tablet viewer without a simulator.

This release keeps the 0.3.4 Direct module and updates the X-Plane plugin to 0.3.9. At 16 FPS and above, two to four desktop feeds of at most 1,048,576 pixels each use separate transfer buffers, fences and sequence numbers. Each has a 64 MiB/s nominal limit and one pending copy. Older peers, large sheets, browser-only sources and recovery probes use the original shared channel. Lower load returns to a shared 12 FPS. Insane (30) remains session-only.

PresenterTests accepts `--scaling` for synthetic crop comparisons at four scales and `--paint-rate` for four 768-square synthetic deliveries painted into 384-square windows at a requested 16 Hz. The former writes sample PNGs in the working directory. The latter includes fixture generation in CPU time. Neither measures capture or simulator performance. Use `--xp-crops` with the X-Plane test fixture to check packed regions and camera pauses separately.

The MSFS target defaults to 16. **Settings** offers 12, 16 and experimental 24. X-Plane defaults remain 30 for the plugin and 12 for windows and FlightFactor. Apply writes the two panel limits to `%LOCALAPPDATA%\OpenGlass\Capture.json`. Both capture channels pick up changes on their next poll. The offline test host ignores this file. Explicit `--fps` still applies across capture paths at launch unless overridden for the plugin by `--xp-fps`. A launch override alone never writes preferences.

The optional Direct counters report the current rate and the number of rate changes. Timings and counts span the session. Restart the host between benchmark runs to avoid mixing rates.

The Direct host copies the complete image into an owned bitmap and swaps RGBA channels during that copy. The sequence must remain stable through the copy. A successful multi-view delivery lets the next request go out before the normal polling delay. One pending UI notification wakes the desktop for new Direct pixels. The timer still handles expiry, disconnects and X-Plane.

With MSFS and OpenGlass closed, run the full suite below first. By default it tests the rebuilt native files. For the 0.3.9 release, add `-NativePackage <absolute-path-to-extracted-0.3.8-OpenGlass-folder>` to `Verify.ps1 -Full` in a scratch copy. This checks the two unchanged DLL hashes and reuses those files alongside the freshly built X-Plane plugin. To retain the exact 0.3.9 plugin tested in the simulator, also pass `-VerifiedPlugin <absolute-path-to-OpenGlass.xpl>`. The script verifies its SHA-256 before publishing. For an optional desktop benchmark, run the following command in the same directory as Verify.ps1.

~~~powershell
dotnet run --project tests/PresenterTests.csproj -c Release -- --direct-rate 12 60
~~~

Use --four-rate 24 15 for four independent 768-square instruments with a minimum 15 fresh paints per second per window on this test PC. The two-sheet test above uses the original shared capture path. Its final arguments specify aggregate FPS and duration in seconds. Use 12, 16, 12 for a diagnostic comparison. The WARP fixture draws two synthetic 2048-square RGBA sheets and presents on a hidden swap chain. Set `OPENGLASS_FIXTURE_QUEUE_ONLY=1` in the test shell to exercise the slower queue fallback instead. The controller paints the upper half of each in Edit. The JSON reports capture totals before and after the sample, window timings after three seconds of warm-up and CPU time for the test host. Subtract the before counters from the after counters. The cumulative capture timing distributions include warm-up. WARP cadence and CPU use cannot predict simulator FPS or frame pacing.

For a parked desktop comparison, launch the extracted app with `--msfs-metrics --fps 12 --xp-fps 30`. **Save target list** includes Direct counters and per-window timings in milliseconds. Use a fresh launch for each run. Counters span the host session, window statistics start on assignment, and each percentile covers at most the latest 4,096 observations. Rates span first to last event. Read-to-draw begins when the host starts copying pixels and ends after the panel's DrawImage call. A new delivery can contain identical pixels. Redraws of one delivery and paused images do not count as fresh. GPU completion, physical display refresh and simulator frame times need independent measurement. Keep exports private.

Compare two exports over a steady interval using differences in `directMetrics.elapsedSeconds`, `published`, `accepted` and `bytes`. Each window reports `paints.fresh` independently, including duplicate crops. In `directFeeds`, `catalogTransitions` counts reported update increments while continuously bound, before the DLL's copy gates. It excludes jumps across omissions and replacements. `desktopOffers` counts shared images queued to that feed. A pending frame displaced before UI pickup contributes to `overwritten`. The counters are sampled independently and may differ by an in-flight delivery near the boundary. The export is local to the desktop.

DirectRecovery uses the same local VCockpit interface as touch, with separate marker positions. A matching frame associates a desktop feed with one document and its canvases. Recovery needs the same simulator process, page and in-memory token plus a fresh pixel challenge on a compatible surface. The original source can resume without the SDK. No candidate images are offered to a recovering window before verification. Browser crops can resume on the original ID within a connected session. A lost LAN grant cannot migrate to a new ID during the session. A new LAN activation can restore a saved approval after identity verification.

New or advancing textures get checked first. A mismatch advances the search within the same challenge. A missing texture or an expired desktop frame can keep only the previously displayed bitmap. The dashboard marks it stale immediately. The desktop panel shows PAUSED once that delivery is over three seconds old. It stays outside the live frame, input and export paths. A disconnect releases it.

For isolated checks while MSFS stays open, use `dotnet run --project tests/PresenterTests.csproj -c Release -- --direct-gaps`, `--windows-only` or `--lan-only`. After publishing, `node tests/xplane.mjs --xp-only` skips the WARP handover. The full suite still requires MSFS closed.

Build xplane/build.ps1 before publishing. The Windows resource identifies the XP12 plugin version. PanelRelay.csproj embeds the exact plugin and module hashes and copies both files outside the executable. XP12 setup manages only OpenGlass.xpl. MSFS startup manages a single launch block pointing at the current OpenGlass.exe with --msfs-startup. Both dialogs recheck the selected file and simulator state before changes. Run the setup checks with dotnet run --project tests/PresenterTests.csproj -c Release -- --setup-only after building both native components. Writes use temporary fixtures. Local discovery is read only.

The cursor path accepts mouse movement over live pixels in an interactive panel. The browser uses the same stream and touch authorization as a tap. Each viewer keeps one pending position and replaces it on faster moves. The host briefly reuses a verified connection for motion on the same viewer and source. A device change, page reload or expiry requires another match. Only a WASM instrument canvas receives these button-free mousemove events. Clicks preempt movement and always require independent proof.

The 0.3.9 host uses the [MSFS 2024 Coherent GT debugger](https://docs.flightsimulator.com/msfs2024/html/6_Programming_APIs/JavaScript/Coherent_GT_Debugger.htm) for experimental instrument input. The Direct producer also supports the original v2 mapping. The local development interface may be unavailable on another installation or change in a future update. The desktop and browser send the same source coordinates. No desktop screenshot, pointer movement, foreground switch or calibration is required.

On a tap, `GaugePage` checks that the IPv4 listener on port 19999 belongs to FlightSimulator2024. The host connects on loopback only, filters the page list to the stock VCockpit instrument document and runs the embedded `GaugeAgent.js` with numeric arguments. The browser has no access to the debugger, page IDs, URLs or script selection through OpenGlass. Keep the simulator debugger private. Offline fixtures exercise the matching and input logic without connecting to a running simulator.

An 8 × 2 pixel marker temporarily identifies each candidate page of the right size. The host checks four color samples on a fresh Direct frame before JPEG encoding. A previous match can narrow the search, but each tap needs a new marker and a unique match. The agent hides the marker before hit testing and removes it on completion or timeout. After hover the host checks authorization again and the agent verifies the target element before sending the button events. An uncertain response never triggers an automatic retry. An unavailable link or missing match leaves video independent of input.

The setup dialog checks Steam, registered Microsoft.Limitless package paths and Xbox library metadata. MSFS must be closed for installation or update. Install uses a non-overwriting move. Update requires the reviewed SHA-256 and recognized standalone product metadata, checks the package and staged copy, then uses File.Replace with a unique .bak file in the same folder. It verifies both files after replacement. Temporary-folder tests exercise both buttons, concurrent changes, locked files, conflicting modules and recovery. No update endpoint is exposed to viewers.

The 0.3.9 plugin uses the existing lit source for the 737 family without requiring an aircraft plugin signature. It checks the selected texture against the panel dimensions at the gauge and window phases of the same cycle. The two-seat fixture checks late pixels in manual crops, aircraft changes, the full preview and fallback if that callback is missed.

The Challenger requires CL60 and the hotstart.cl650 systems plugin. The producer uses source code 107 for a same-cycle late read of the primary 4096-square panel. The smaller region must never replace it. The host derives nine physical views from code 108 onward with transient IDs in 1,549,000,000–1,549,999,999. The isolated fixture tests the signature gate, extra viewport, view order, edges, pause and reload.

For A319, require `XP11.ToLiss.A319.systems`. For A321 or A21N, require `XP11.ToLiss.A321.systems`. Both reuse the A320 sheet layout provisionally. The fixture supplies known colors in the assumed rectangles. It can detect errors in extraction, orientation and source isolation, but real cockpit alignment needs a separate owner check. See the [parked test](X-PLANE.md#toliss-a319-and-a321-owner-test).

The ToLiss producer uses codes 78 and 79 for normal and reduced late lit sheets. The host derives named regions starting at code 80. The model, systems plugin signature, validated 4096-square attachment and same-cycle read are required. No third-party capture plugin is linked or packaged. The 1,539,000,000–1,539,999,999 range belongs to transient ToLiss views.

A339 requires the ToLiss Airbus systems plugin. The late auxiliary sheet uses code 87. The group at 89 is private and has no pixels of its own. Codes 90–106 carry transient display descriptors. Packed requests supply X=0, a slot number in Y and the full device dimensions. The plugin verifies the image dimensions, depth, sample count, compression and format again before a read. Size and format are heuristics, not aircraft device identifiers. This depends on driver behavior outside the XPLM contract. Only six 750-square descriptors in order are accepted by the host. The fixture uses six such images, detached before the window callback. Negative checks cover a missing systems plugin and resizing one device.

At offset 4032 the plugin publishes a 32-bit paused-panel mask under the catalog sequence. Bits 0–3 correspond to lit, unlit, late lit and late unlit. Bit 4 covers the A339 group. Named regions inherit the paused state from their parent sheet. A paused subscription retains the last painted image locally and never serves it as a new frame. Earlier producers without this flag leave these bytes zero. Q4XP late lit uses source code 77. The pixel buffer starts at 4096 as before.

Packed capture uses the spare v1 X-Plane mapping header space at bytes 3932–4031. The host publishes a sequence, source ID, count and up to ten top-left rectangles. The producer validates bounds, packs selected BGRA rows into one buffer and returns a negative frame ID, matching sequence and actual byte count. Positive IDs retain the complete-frame format. A pending layout change invalidates packed results from the old request.

The full suite runs `node tests/xplane-rate.mjs` with the isolated GPU fixture. It measures two and all named views per aircraft, checks the byte count and rejects starved streams. Rates depend on hardware and load. The presenter suite also checks manual 737 crops and restoration of the edit preview.

The archive contains the corresponding code under Source. Run commands from that folder or the repository root in PowerShell 7 on Windows x64. Keep the license, notices, START-HERE.txt and launchers in the enclosing folder if rebuilding the distributed archive.

The Windows distribution embeds the .NET runtime and statically links the native C++ runtime. Publish.ps1 collects runtime notices from the exact published packages. Use the .NET 10 or 11 SDK with the .NET 10 Windows Desktop and ASP.NET Core targeting packs, Visual Studio x64 C++ tools, a recent Windows SDK with dxc, and Node 26. The X-Plane build downloads the official XPSDK 4.4.0-r2 archive into xplane/build on first use and verifies its SHA-256. For offline builds place XPSDK440-r2.zip there first. The icon is checked in. To regenerate it from its SVG use `pwsh -STA -NoProfile -File host/BuildIcon.ps1`.

The host restores QRCoder 1.7.0 from NuGet. Cache it before an offline build. LAN tests use a second loopback address, 127.0.0.2, on the fixture port.

With MSFS and any OpenGlass hosts closed, run the full suite from an interactive Windows desktop.

The Q4XP fixture draws five colored regions in the last 691 rows of the 4K panel and checks left-to-right identity, bottom edge, source isolation and reload. The offline 777 tests use synthetic device metadata and JPEGs. For a separate parked check with all eight FlightFactor 777 displays powered on the default port, run `dotnet run --project tests/PresenterTests.csproj -c Release -- --live-777`. This receives local images for 12 seconds, reports frame counts and gaps, then checks the adapter's reset and discovery behavior. It never writes pictures or commands the aircraft.

~~~powershell
pwsh -NoProfile -File .\Verify.ps1 -Full
~~~

This builds the standalone capture DLL and the separate X-Plane plugin, publishes the host, runs browser and Windows checks and writes a versioned ZIP plus SHA-256. The WARP test uses port 19845 and creates a test producer called FlightSimulator2024.exe only under graphics/build/standalone-test. Never copy that executable into a simulator folder. The X-Plane test uses a hidden WGL window with an independent test mapping. It needs a Windows graphics driver with framebuffer, pixel buffer and fence support. The MD-11 fixture also requires OpenGL direct state access for texture size queries and readback. It paints ten different colors after the normal gauge pass and checks the crops, orientation, sharing and invalidation on aircraft reload. Never install Fixture.exe. No verification step installs a module.

The X-Plane build also compiles the desktop helper OpenGlass.Windows.dll using the Windows SDK C++/WinRT headers. Build it before publishing. The normal verification suite uses synthetic data. The `node tests/xplane.mjs --toliss` case uses a nested sequence with a bright panel exit and black gauge frames. For the separate window fallback with both captain DU windows already open, run `dotnet run --project tests/PresenterTests.csproj -c Release -- --live-toliss`. This optional live check counts nonblank pixels and tests sharing in memory. It uses no simulator mapping and stores no images.

For a build without the simulator fixture, start in a clean shell without PANEL_TEST set.

~~~powershell
pwsh -NoProfile -File .\graphics\scripts\build.ps1
pwsh -NoProfile -File ./xplane/build.ps1
pwsh -NoProfile -File ./Publish.ps1
node tests/host-smoke.mjs
dotnet run --project tests/PresenterTests.csproj -c Release -- --windows-only
pwsh -NoProfile -File .\Package.ps1
~~~

Build graphics before publishing the host. MSBuild pins the SHA-256 of graphics/build/dxgi.dll in the host and publishes a separate Module/OpenGlass.Capture.dll. A host built without graphics cannot install the module. Package.ps1 checks the published copy against the graphics build and puts the module guide beside it as Module/README.txt. The desktop installer writes the same bytes as version.dll on one local click of **Install module**. The WARP fixture continues to use version.dll in its own test folder.

The presenter tests use a temporary simulator directory for writes. The optional --msfs-setup-only test also reports the status of the detected local installation without changing it. Only use the installation filename described in START-HERE.txt. SourceFiles.txt is the explicit list of build sources and test inputs. See the enclosing LICENSE and NOTICE.md.

Unofficial modification based on [Glass Cockpit DLSS Fix by IFreemz](https://github.com/IFreemz/msfs2024-glass-cockpit-dlss-fix).
