# Third-Party Notices

Monocle is licensed under the [GNU General Public License v3.0 (GPL-3.0)](LICENSE). It incorporates or depends on the following third-party software components, each governed by its respective license.

---

## Runtime & Bundled Dependencies

### 1. Valve OpenVR SDK
- **Files in repository**: `vendor/openvr/openvr_api.dll`, `vendor/openvr/openvr_api.cs`, `vendor/openvr/LICENSE`, `driver/Monocle.Driver/include/openvr_driver.h`
- **Upstream commit**: `0924064316de3effbcd1acf1e309182a2deb1c05` (see `vendor/openvr/VERSION`)
- **Copyright**: Copyright (c) 2015, Valve Corporation
- **License**: BSD-3-Clause License (full text in [`vendor/openvr/LICENSE`](vendor/openvr/LICENSE))

```text
Copyright (c) 2015, Valve Corporation
All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
this list of conditions and the following disclaimer in the documentation and/or
other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its contributors
may be used to endorse or promote products derived from this software without
specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

---

### 2. SDL3 & SDL3-CS
- **Packages**: `SDL3-CS` (`3.4.20`), `SDL3-CS.Windows` (`3.4.20`, redistributes native `SDL3.dll`)
- **Project**: <https://github.com/edwardgushchin/SDL3-CS> / <https://libsdl.org/>
- **Copyright**:
  - SDL3-CS: Copyright (C) 2024-2026 Eduard Gushchin
  - Simple DirectMedia Layer (SDL3): Copyright (C) 1997-2026 Sam Lantinga
- **License**: zlib License

```text
This software is provided 'as-is', without any express or implied
warranty.  In no event will the authors be held liable for any damages
arising from the use of this software.

Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:

1. The origin of this software must not be misrepresented; you must not
   claim that you wrote the original software. If you use this software
   in a product, an acknowledgment in the product documentation would be
   appreciated but is not required.
2. Altered source versions must be plainly marked as such, and must not be
   misrepresented as being the original software.
3. This notice may not be removed or altered from any source distribution.
```

---

### 3. Vortice.Windows
- **Packages**: `Vortice.Direct3D11` (`3.8.3`), `Vortice.DXGI` (`3.8.3`), `Vortice.Direct2D1` (`3.8.3`), `Vortice.DirectX` (`3.8.3`), `Vortice.Mathematics` (`2.1.0`)
- **Project**: <https://github.com/amerkoleci/Vortice.Windows>
- **Copyright**: Copyright (c) Amer Koleci and Contributors
- **License**: MIT License

---

### 4. SharpGen.Runtime
- **Packages**: `SharpGen.Runtime` (`2.4.2-beta`), `SharpGen.Runtime.COM` (`2.4.2-beta`) — transitive dependencies of Vortice.Windows
- **Project**: <https://github.com/SharpGenTools/SharpGenTools>
- **Copyright**: Copyright (c) 2010-2017 Alexandre Mutel, 2017-2023 Jeremy Koritzinsky, 2023-2024 Amer Koleci
- **License**: MIT License

---

## Development & Test Dependencies

The following packages are referenced exclusively by `tests/KLab.Monocle.Tests` and are not redistributed with `Monocle.exe`:

| Package | Version | Copyright | License |
| --- | --- | --- | --- |
| `xunit` | `2.9.3` | Copyright (C) .NET Foundation | Apache-2.0 |
| `xunit.runner.visualstudio` | `3.1.4` | Copyright (C) .NET Foundation | Apache-2.0 |
| `Microsoft.NET.Test.Sdk` | `17.14.1` | Copyright (c) Microsoft Corporation | MIT |
