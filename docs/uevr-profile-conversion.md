# Convert a UEVR settings excerpt

Use the offline controller to review a flat UEVR `config.txt` excerpt and generate a build-pinned [UGEVR settings ZIP](profile-packages.md). The supported excerpt contains one explicit UEVR setting. Copy the line into a separate text file and keep the original profile for reference. A full UEVR config with additional keys requires manual selection of the supported line.

| UEVR key | UGEVR key | Conversion |
| --- | --- | --- |
| `OpenXR_ResolutionScale` | `Rendering.RenderScale` | Keep the dimension multiplier as an invariant decimal from 0.25 through 2. |

UEVR's OpenXR code multiplies the recommended eye dimensions by the scale and additional projection-dependent adjustment factors before truncating. UGEVR applies the same scale factor to its own runtime recommendation and rounds using its eye-target sizing rules. The transfer preserves the requested multiplier. Actual pixel sizes depend on the runtime recommendations and sizing rules. The UGEVR value takes effect on restart. [Pinned UEVR option and range](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/src/mods/vr/runtimes/OpenXR.hpp) · [Pinned UEVR sizing and config load/save](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/src/mods/vr/runtimes/OpenXR.cpp)

## Review, convert and import

Build the release controller with `dotnet build controller/UGEVR.Controller -c Release`. Use the actual SHA-256 of the target Unity executable and an explicit canonical lowercase profile GUID. Generate a GUID for a new shared profile. Reuse the installed shared profile's GUID for a replacement.

```powershell
$target = @('--game-id', 'steam:383870', '--build-sha256', $build)
$source = @('--uevr-config', 'C:\VR\excerpt.txt', '--profile-id', $profileId)
scripts/UGEVR.ps1 profile inspect-uevr @target @source
$conversionPlan = Read-Host 'Paste the conversion plan_sha256 after reviewing target_value'
scripts/UGEVR.ps1 profile convert-uevr @target @source --expected-plan $conversionPlan --archive C:\VR\converted.zip

$destination = @('--storage-root', 'C:\VR\player', '--archive', 'C:\VR\converted.zip')
scripts/UGEVR.ps1 profile inspect-package @target @destination
$importPlan = Read-Host 'Paste the import plan_sha256 after reviewing the shared-layer changes'
scripts/UGEVR.ps1 profile import @target @destination --expected-plan $importPlan
scripts/UGEVR.ps1 profile resolve @target --storage-root C:\VR\player
```

The conversion plan binds the exact source bytes, game, build, profile ID and canonical settings. Convert writes one new ZIP and refuses to overwrite an existing file. Inspect reads the source only. Both commands return flat YAML. A separate package review shows what import will replace, including shared settings absent from the excerpt. Check the resolved source because personal overrides take precedence. For replacements, keep the import receipt's rollback ID and use the existing [rollback command](profile-packages.md#replacement-and-recovery).

## Input and provenance

Use UTF-8 without a BOM, with LF or CRLF line endings. The converter accepts a single exact `key=value` entry with optional blank lines. Unsupported keys, duplicate keys, malformed lines and values outside the destination range cause refusal with no ZIP written. The converter reports the first offending line, and it does not echo unsupported values. Archives, sections, comments, personal calibration, camera presets, world scale, pitch behavior, input bindings, selectors, Unreal assets and executable components are outside this slice. The build hash is supplied by the author, and the converter performs no game-file writes, code execution, activation or compatibility validation.

The fixture in `tests/fixtures/uevr/openxr-resolution-scale.txt` is a hand-authored excerpt of the pinned serializer's output with an explicit 1.25 multiplier. UEVR saves `config.txt` using the pinned kananlib dependency's flat `key=value` writer and `std::to_string` for floating-point settings. The fixture contains no captured game or user profile data. [Audit pins](wayfinder/source-provenance.md) · [UEVR save path](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/src/Framework.cpp) · [Dependency pin](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/CMakeLists.txt) · [Pinned writer](https://github.com/cursey/kananlib/blob/49fdf2d3b1db350e370beacb607d5721bc2911ad/src/Config.cpp) · [Pinned arithmetic serialization](https://github.com/cursey/kananlib/blob/49fdf2d3b1db350e370beacb607d5721bc2911ad/include/utility/Config.hpp)

Run `python tests/test_uevr_profile_conversion.py` after building for the offline round trip and refusal checks.
