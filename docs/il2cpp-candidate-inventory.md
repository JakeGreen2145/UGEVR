# Installed IL2CPP candidate inventory

Read-only inventory on 2026-12-19 for #41 M4. These are observations of four
specific installations. **Car Mechanic Simulator 2021** has the smallest
inspection inputs. **Disco Elysium** is the first candidate to investigate
for [Built-in renderer fit](il2cpp-renderer-candidates.md). All four have
x64 IL2CPP evidence and all four refuse generic launch. No game, launcher
or target library was started.

## Build observations

Each installation has one matching data directory, UnityPlayer, GameAssembly
and a global metadata file beginning with the IL2CPP magic `AF 1B B1 FA`.
The table uses the release string in the first 128 bytes of the indicated
asset header and the little-endian metadata version at offset four. An asset
tag is build evidence. The running Unity version remains unobserved.

| Title | Asset header | Unity tag | Metadata version | Metadata bytes | GameAssembly bytes |
| --- | --- | --- | ---: | ---: | ---: |
| PowerWash Simulator | `data.unity3d` (UnityFS) | 2020.3.48f1 | 27 | 15,018,816 | 78,226,944 |
| Car Mechanic Simulator 2021 | `globalgamemanagers` | 2020.3.49f1 | 27 | 10,152,724 | 44,421,632 |
| Ori and the Will of the Wisps | `globalgamemanagers` | 2018.4.24f1 | 24 | 20,949,544 | 77,572,608 |
| Disco Elysium | `globalgamemanagers` | 2020.3.12f1 | 27 | 12,380,944 | 48,712,704 |

## Stationary-copy inspection

The [admission inspector](il2cpp-admission.md) at `ef81d879` read a separate
local copy of each executable, UnityPlayer, GameAssembly and global metadata.
The installation inventory supplied the folder and plugin observations above
and below. No plugin or asset bundle was copied into the inspection set.
Each of the 16 file hashes matched the corresponding source during copying,
the inspector report and a post-inspection read of both copies. The temporary
binary copies were removed. The digest below is the report's
`offline_evidence.identity_sha256` for that input set, excluding asset tags,
XR plugins and unrelated installation content.

| Title | UnityPlayer fixed product version | Offline evidence SHA-256 |
| --- | --- | --- |
| PowerWash Simulator | 2020.3.48.1457 | `1f83cbf72b66c2626a618ae7ec9d40d326071a721dd6397e14169fe84f7017e4` |
| Car Mechanic Simulator 2021 | 2020.3.49.9373 | `02d81e8594331a1fcc66edb147ea7d8e828687e45d3f16860ae40a18b131b299` |
| Ori and the Will of the Wisps | 2018.4.24.47605 | `33dc6704a35f8436104da615bfaa69f387f603160d1e005759f7666883dedb4d` |
| Disco Elysium | 2020.3.12.45766 | `8efa6ea8e8b348a048c15a9fe6e0c90d4fae8c942d71c3d5e4afba8394b6d96d` |

Every report identified x64 images, a UnityMain export in UnityPlayer and
`il2cpp_domain_get`, `il2cpp_runtime_invoke` and `il2cpp_thread_attach`
in GameAssembly. The export pair and metadata header yielded
`il2cpp_content_candidate` without conflicting Mono evidence. Each route was
`il2cpp_host_unavailable`, with all eight selected loader files missing and
`launch_supported` false.

## Candidate selection

- **Disco Elysium** has both [shipped manifests](il2cpp-renderer-candidates.md).
  Neither lists the selected scriptable render pipeline or XR packages.
- **Car Mechanic Simulator 2021** is a compact input for offline inspection.
  Its two HDRP startup declarations warrant checking the configured pipeline
  before considering it for a Built-in renderer.
- **Ori and the Will of the Wisps** lacks both manifests. Metadata version
  24 alone cannot establish a match to the Unity 2019 hosted fixture.
- **PowerWash Simulator** ships `UnityOpenXR.dll`, `openxr_loader.dll` and
  a UnityOpenXR subsystem directory. Its manifests also list URP and OpenXR.

The first three lack those specific names in the inspected plugin and
subsystem directories.
Neither absence nor presence establishes active XR, graphics API or compatibility.

## Can Ori use the cooperative declaration reader?

**No current candidate has a qualified layout.** Ori shares metadata
version 24 with the cooperative camera, but its native product version
is `2018.4.24.47605`. The [declaration reader](il2cpp-admission.md)
requires `2019.4.31.23231`. The other three candidates have version 27.

The [offline CLI test](../tests/test_il2cpp_admission.py) pairs the
2018 native version with synthetic metadata that passes the 2019
positive control. Even with four matching hashes and a readable test
wrapper, the declaration result is `unsupported_layout` and the source
reader skips the generated files. This tests refusal without assuming
anything about the actual 2018 table offsets or stripped members.

To qualify a declaration comparison for Ori, first verify attributable
2018.4.24f1 metadata definitions against a cooperative build of that
revision with known type, field and method identities. Then require a
separately authorized stationary copy matching the retained four-file
identity above. Check the metadata digest before interpreting any rows.
The retained report alone cannot supply those bytes. A declaration match
would still leave wrapper availability, native callability, actual
rendering and launch eligibility as separate questions.

## Missing evidence

None of the four roots has BepInEx, its generated interop CoreModule, the
matching data directory's Managed folder or the expected Unity generated
C++ backup directory. No wrappers were generated. For every title, all 21
selected interop bodies were `unknown` and generated C++ was `not_supplied`.
The wrapper groups for render targets (20 requirements), object lifetime (2),
render scheduling (5) and scene callbacks (6) were all `unavailable`.
These groups overlap the selected methods.

Missing wrapper input leaves signature presence, throwing stubs, native
stripping, callability and callback delivery unresolved. The next useful
evidence would be existing, build-matched CoreModule wrappers and original
generated source with producer provenance. Do not reuse the controlled
fixture's wrappers or infer retention from a matching metadata version.

This inventory omits local paths, machine and account identifiers, complete
directory listings, target binaries and raw reports. It uses no saves or
profile data.
