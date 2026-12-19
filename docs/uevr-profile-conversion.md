# Convert selected UEVR settings

Use the offline console frontend to review a full flat UEVR `config.txt` and generate a build-pinned [UGEVR settings ZIP](profile-packages.md). The frontend displays the available mapping, the output ZIP path, and the names and count of settings excluded from the ZIP. The source file stays in place.

| UEVR key | UGEVR key | Conversion |
| --- | --- | --- |
| `OpenXR_ResolutionScale` | `Rendering.RenderScale` | Keep the dimension multiplier as an invariant decimal from 0.25 through 2. |

UEVR's OpenXR code multiplies the recommended eye dimensions by the scale and additional projection-dependent adjustment factors before truncating. UGEVR applies the same scale factor to its own runtime recommendation and rounds using its eye-target sizing rules. The transfer preserves the requested multiplier. Actual pixel sizes depend on the runtime recommendations and sizing rules. The UGEVR value takes effect on restart. [Pinned UEVR option and range](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/src/mods/vr/runtimes/OpenXR.hpp) · [Pinned UEVR sizing and config load/save](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/src/mods/vr/runtimes/OpenXR.cpp)

## Review, convert and import

Build with `dotnet build frontend/UGEVR.Frontend -c Release`. Use the actual SHA-256 of the target Unity executable and an explicit canonical lowercase profile GUID. Generate a GUID for a new shared profile. Reuse the installed shared profile's GUID for a replacement.

```powershell
$target = @('--game-id', 'steam:383870', '--build-sha256', $build)
$source = @('--uevr-config', 'C:\VR\config.txt', '--profile-id', $profileId)
$frontend = 'frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.dll'
dotnet $frontend convert-uevr-profile @target @source --archive C:\VR\converted.zip
$destination = @('--storage-root', 'C:\VR\player', '--archive', 'C:\VR\converted.zip')
dotnet $frontend import-profile @target @destination
```

Type `CONVERT OpenXR_ResolutionScale` to select the setting and create the ZIP. Other input cancels. Confirmation binds the exact source bytes, selected setting, game, build, profile ID, canonical settings and ZIP destination. Conversion refuses to overwrite an existing file. The separate import review shows the shared-layer changes and requires its own confirmation. Personal overrides take precedence when settings resolve. For replacements, keep the import receipt's rollback ID and use the existing [rollback command](profile-packages.md#replacement-and-recovery).

For scripting, pass `--select-setting OpenXR_ResolutionScale --archive PATH.zip` to both `profile inspect-uevr` and `profile convert-uevr`. Review the flat YAML response and supply its `plan_sha256` as `--expected-plan` to conversion. Without `--select-setting`, the controller continues to accept only a strict single-setting excerpt and refuses additional keys.

## Input and provenance

Use a UTF-8 file up to 64 KiB without a BOM, with LF or CRLF line endings and flat `key=value` entries. Blank lines are allowed. Duplicate keys, malformed lines and selected values outside the destination range cause refusal before the ZIP is written. In selection mode, unsupported entries are reported by name and count, and their values stay private. Archives, sections, comments, personal calibration, camera presets, world scale, pitch behavior, input bindings, selectors, Unreal assets and executable components are outside this slice. The build hash is supplied by the author, and the converter performs no game-file writes, code execution, activation or compatibility validation.

The fixture in `tests/fixtures/uevr/openxr-resolution-scale.txt` is a hand-authored excerpt of the pinned serializer's output with an explicit 1.25 multiplier. UEVR saves `config.txt` using the pinned kananlib dependency's flat `key=value` writer and `std::to_string` for floating-point settings. The fixture contains no captured game or user profile data. [Audit pins](wayfinder/source-provenance.md) · [UEVR save path](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/src/Framework.cpp) · [Dependency pin](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/CMakeLists.txt) · [Pinned writer](https://github.com/cursey/kananlib/blob/49fdf2d3b1db350e370beacb607d5721bc2911ad/src/Config.cpp) · [Pinned arithmetic serialization](https://github.com/cursey/kananlib/blob/49fdf2d3b1db350e370beacb607d5721bc2911ad/include/utility/Config.hpp)

Run `python tests/test_uevr_profile_conversion.py` after building the release frontend for the offline round trip, confirmation and refusal checks.
