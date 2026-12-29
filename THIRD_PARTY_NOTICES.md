# Third-party notices

## Microsoft .NET 10

The Windows distribution includes .NET, Windows Desktop and ASP.NET Core runtime components. See the Licenses directory in the archive for the runtime licenses and third-party notices.

## QRCoder 1.7.0

OpenGlass includes [QRCoder](https://github.com/Shane32/QRCoder/tree/2dc55ee03cb9abf66ffed7d683cbcce0a141b124) for offline QR generation under the MIT license.

Copyright © 2013-2025 Raffael Herrmann. Copyright © 2024-2025 Shane Krueger. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## Graphics components

Panel Relay Direct is an unofficial modification of **Glass Cockpit DLSS Fix by IFreemz** (https://github.com/IFreemz/msfs2024-glass-cockpit-dlss-fix). The following table describes upstream. This capture-only build uses the standalone path and includes MinHook under graphics/third_party/minhook. It does not use or distribute ReShade, ImGui or the aircraft add-ons. The original LICENSE and NOTICE.md accompany this package.

| Component | Use | License |
|---|---|---|
| [MinHook](https://github.com/TsudaKageyu/minhook) (git submodule) | Hooks the D3D12, DXGI and upscaler functions the fix follows; compiled into both versions | BSD 2-Clause, © Tsuda Kageyu |
| [ReShade](https://github.com/crosire/reshade) (git submodule, `include/` only) | Add-on API headers (ReShade add-on version) | BSD 3-Clause, © Patrick Mours |
| [Dear ImGui](https://github.com/ocornut/imgui) 1.92.5 (`third_party/imgui`, headers only) | Status tab in the ReShade menu, drawn through ReShade's own ImGui (ReShade add-on version) | MIT, © Omar Cornut |

The list of `dxgi.dll` exports the standalone version passes through (`src/dxgi_proxy.cpp`) is the one ReShade provides
when installed as `dxgi.dll`; no ReShade code is included in either version.

`src/ngx_interface.hpp` declares the small part of the NVIDIA NGX (DLSS) interface the fix calls through; no
NVIDIA code or binaries are included. Likewise `src/ffx_interface.hpp` declares the few AMD FidelityFX API structures
used to find FSR upscaling (following AMD's MIT-licensed FidelityFX SDK headers); no AMD code or binaries are included.
NVIDIA and DLSS are trademarks of NVIDIA Corporation; AMD, FidelityFX and FSR are trademarks of Advanced Micro Devices. Microsoft Flight
Simulator is a trademark of Microsoft Corporation.

OpenGlass 0.3.4-multi modifies the standalone capture DLL to support independent instrument readbacks. It distributes the module as `Module/OpenGlass.Capture.dll`. The installed filename is `version.dll`.
The separate OpenGlass.Windows.dll uses the Windows SDK and Windows Graphics Capture.
The MinHook license and authors list are under `Source/graphics/third_party/minhook` in the archive
and `graphics/third_party/minhook` in the checkout. The ReShade and ImGui entries above
describe upstream components excluded from this package.

The experimental OpenGlass.xpl is an independent plugin built against the [X-Plane SDK](https://github.com/X-Plane/xpsdk/releases/tag/xpsdk_4.4.0-r2). SDK binaries and headers are excluded. The build downloads the SDK separately. X-Plane is a trademark of Laminar Research.

Copyright (c) 2008, Sandy Barbour and Ben Supnik
All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do
so, subject to the following conditions:

    * Redistributions of source code must retain the above copyright notice,
      this list of conditions and the following disclaimer.
    * Neither the names of the authors nor that of X-Plane or Laminar Research
      may be used to endorse or promote products derived from this software
      without specific prior written permission from the authors or
      Laminar Research, respectively.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
