# Preserve Unity APIs for a Mono source build

Use [UnityLinker](../scripts/UnityLinker/Program.cs) when you own or maintain the
Unity project and can rebuild a modular Mono player. Unity strips unused APIs
before a runtime injector loads. Adding `link.xml` to an installed game cannot
restore removed methods.

## Generate the rules

1. Install the .NET 10 SDK and run `scripts/Fetch-Dependencies.ps1` from the
   repository root. This restores the pinned BepInEx package and Mono.Cecil.
2. Make a reference player with managed stripping disabled or minimized.
   Match the Unity version, platform, packages and scripting backend of your
   intended build. Use the actual `UnityVRInjector.dll` and BepInEx 5 core
   directory that you intend to distribute. For a local injector build, run
   `dotnet build src/UnityVRInjector.csproj -c Release`.
3. Generate a new file outside the player. The tool refuses to overwrite a file.

```powershell
$reference = 'Reference/Game_Data/Managed'
$injector = 'src/bin/Release/net35/UnityVRInjector.dll'
$loader = 'vendor/BepInEx/BepInEx/core'
dotnet build scripts/UnityLinker -c Release
$tool = 'scripts/UnityLinker/bin/Release/net10.0/UnityLinker.dll'
dotnet $tool generate $reference $injector $loader ./link.xml
```

The tool reads metadata without loading the player or running its code. It
checks Unity type and member references in the injector, `BepInEx.dll`,
`BepInEx.Preloader.dll` and `0Harmony.dll`. It follows type forwarders to the
defining assembly. Generation requires the modular injector's camera render,
copy, projection and target setters, native texture access and targeted OpenVR
plugin event references. Missing definitions in the reference player block
generation. Check the package list and API versions, or rebuild the reference
player with less stripping.

The generated file uses [Unity's linker XML format](https://docs.unity3d.com/6000.0/Documentation/Manual/managed-code-stripping-xml-formatting.html).
It preserves all members of each referenced Unity type, including accessors and
overloads that may be selected by reflection. This can increase player size.
Review the rules and put the file under the Unity project's `Assets` directory,
for example `Assets/UGEVR/link.xml`. Keep existing project rules intact.

## Check the rebuilt player

Rebuild with the intended stripping settings. Check the resulting player
against the same payload and loader.

```powershell
dotnet $tool check 'Release/Game_Data/Managed' $injector $loader
```

| Exit code | Meaning |
| --- | --- |
| 0 | All checked Unity metadata references resolved. |
| 1 | Invalid input, an incompatible payload or a file error. See standard error. |
| 2 | The JSON `missing` list identifies unresolved or inaccessible references. |

The JSON also reports reference counts by input assembly and the number of
distinct resolved Unity types. One stripped type can account for several
missing references. The check covers direct references across optional paths,
so a gap alone cannot establish which features a player could run.

Regenerate the rules after changing Unity, the payload, the loader or packages.
Types used only by name, third-party plugins and native engine implementations
remain outside this check. Verify your project's additional reflection rules,
then [inspect the rebuilt player](installed-player-inspection.md) and validate
stereo rendering, frame submission and shutdown on the target hardware.
The tool never changes launcher eligibility.

Run the synthetic coverage tests with
`python -B -m unittest tests.test_unity_linker`.
