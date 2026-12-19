# Private IL2CPP dial and unload fixture

This follow-up to the [cooperative lookup example](../../sdk/examples/component-lookup/README.md)
adds a disposable Windows x64 player driver and a read-only log check.
It does not enable IL2CPP operations in the general authoring browser.
There are no player results in this directory.

## Offline checks

From Windows PowerShell with .NET 10, Python 3.11+, .NET Framework 4
and Unity 2019.4.31f1 reference assemblies, the offline entry point is
`powershell -NoProfile -File diagnostics/UnityIl2CppDial/Test.ps1`.
It stages sources, compiles the player and editor branches against
references, [checks the staged linker declarations and compiled dial
signatures](Prelink.cs) without loading Unity, runs the CLR model and exercises the log verifier with
synthetic inputs. It never launches Unity. Defining ENABLE_IL2CPP for
reference compilation does not run the AOT compiler.

## What the fixture checks

- [Stage.ps1](Stage.ps1) requires a new directory. It reuses the example
  sources and retention list unchanged, then adds a driver, the unload
  checks and an editor-only builder.
- [BuildDial.Build](BuildDial.cs) checks the disposable project marker,
  selects the 2019.4.31f1 Windows x64 IL2CPP backend, Low managed stripping
  and engine stripping. It makes one named driver scene. The standalone
  [driver](DialPlayer.cs) requires the explicit `-ugevrDialProbe` argument.
  Its success trace is compiled only into a non-editor IL2CPP player.
- [DialRetention](DialRetention.cs) checks public declared metadata for
  the dial's integer property and parameterless void method. The original
  component probe must demonstrate the actual edit, method effect,
  destruction, ambiguity refusal and cleanup. No arbitrary method invocation
  is exposed. This tests a deliberately retained type, not automatic recovery
  of stripped methods in another application.
- The driver then holds an unused approval through an additive scene
  unload. Exactly one callback for that scene and Unity destroyed-object
  semantics must precede the refused operation. A new scene with the same
  name and selector must reject the foreign handle. Its fresh approval
  must succeed exactly once and the replacement must unload.

## Evidence boundary

An editor build or player run requires separate authorization and an
isolated, freshly staged root. No launch or submission is part of these
checks. For any future authorized validation, retain the original staged
sources, editor and player logs, toolchain identity and both process exits.
Before the first player invocation, capture `verify.identities(root)`
for the executable, GameAssembly, UnityPlayer and global metadata.
Keep these hashes in the `before` field of a new result.json alongside
integer `buildExit` and `playerExit` from that run. Preserve player.log
unchanged. Use `python -B diagnostics/UnityIl2CppDial/verify.py <root>`
for read-only replay. This compares retained inputs and ordered events.
It cannot authenticate log provenance or prove execution from synthetic
files. Failure, timeout, missing records or incomplete cleanup cannot count
as a player pass.
