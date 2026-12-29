# UGEVR license and third-party notices

## UGEVR

SPDX-License-Identifier: MIT

The following license applies to original UGEVR material. Third-party components retain their respective terms.

```text
MIT License

Copyright (c) 2026 Jake Green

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
```

## OpenXR

The three headers restored by [the SDK installer](scripts/Restore-VrSdk.ps1) come from [Khronos OpenXR-SDK release 1.1.46](https://github.com/KhronosGroup/OpenXR-SDK/tree/7f9285bce1ce8b69bb75554bf788666579d0c35e/include/openxr). Copyright 2017â€“2025 The Khronos Group Inc. Used under the [Apache License 2.0](vendor/openxr/LICENSE). No loader binary is included.

## OpenVR

The OpenVR headers, C# bindings, x64 and Win32 import libraries and runtime DLLs come from [ValveSoftware/openvr](https://github.com/ValveSoftware/openvr), commit `0924064316de3effbcd1acf1e309182a2deb1c05`.

The upstream license is retained in [vendor/Valve-OpenVR-LICENSE](vendor/Valve-OpenVR-LICENSE).

## BepInEx

The dependency-fetch script downloads the official [BepInEx 5.4.23.5 Windows x64 release](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5). The downloaded package is excluded from Git. Its upstream license is retained in [vendor/BepInEx-LICENSE](vendor/BepInEx-LICENSE). Bundled dependency licenses remain governed by their upstream projects.

## Lua

The production Lua bridge embeds the restricted core from Lua 5.4.8.

```text
Copyright (C) 1994-2025 Lua.org, PUC-Rio.

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Unity Native Plugin API

The D3D12 plugin uses Native Plugin API headers. Copyright ? 2015 Unity Technologies ApS. The headers are licensed under the [Unity Companion License](https://unity.com/legal/licenses/unity-companion-license).

## Research references

UUVR, UnityVRMod and VRGIN were inspected as research references. Their source trees, game files and machine-specific analysis artifacts are excluded from this repository.
