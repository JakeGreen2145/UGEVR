# Explicit component lookup in a cooperating Unity build

This private P34 example targets a player built with the supplied source.
[DialLookup](DialLookup.cs) uses the existing [authoring browser](../../../src/AuthoringBrowser.cs)
and its session-local handles. The browser resolves one component by
assembly-qualified type on one approved leaf GameObject. The scope also
requires the exact [ProbeDial](ProbeDial.cs) reference supplied by the
owner. No scene search, integer ID lookup or fallback to a different
component is permitted.

The player supplies its Unity main thread and the dial directly. Lookup
is off by default. Passing `enabled: true` allows reads only. A separate
`approvedLevel` in 0 through 100 permits one attempt to set that exact
level and invoke the dial's parameterless `Capture()` method. The host
chooses both permissions when creating the scope. Give the extension
only the scope. The [shared scenario](DialScenario.cs) shows this boundary.
No member name, method address or arbitrary argument crosses it.

Before returning a scope, `Open` checks public instance metadata declared
on the supplied dial type. Reading requires the non-indexed integer
`Level` property and its getter. An edit additionally requires the setter
and a non-generic, parameterless `void Capture()`. Missing required metadata
returns `Unavailable` with no scope, before reading the baseline or
changing the dial. A separate read-only request can still succeed when
only the setter or method is missing. Metadata checks never dispatch a call.

Validation checks the live Unity wrapper, root, scene identity and literal
selector before access. Loss or ambiguity retires the scope. Handle reuse,
a changed baseline or an unconfirmed effect cannot authorize a second
attempt. A failure after a setter can leave a partial effect. Revoke does
not restore values. The fixture owns and destroys its temporary dial.
Revoke before changing scene, withdrawing approval or replacing the target.

## Source and offline checks

From the repository root in Windows PowerShell, the offline command is

```powershell
powershell -NoProfile -File sdk/examples/component-lookup/Test.ps1
```

It requires .NET 10, .NET Framework 4 and the Unity 2019.4.31f1 reference
assemblies. Override `-UnityManaged` with their directory. [Stage.ps1](Stage.ps1)
creates a fresh source folder, omits only the leading nullable analysis
directive from the selector for Unity 2019, and includes the explicit
[retention list](link.xml) for Assembly-CSharp. The reference compile
excludes engine stand-ins. [Offline.cs](Offline.cs) uses the existing
[authoring model](../../../tests/Authoring/Surface.cs) separately for
fault checks including ID reuse, scene replacement, invalid components,
off-thread calls and destroyed Unity objects.

The same command builds five [offline variants](MetadataControls.cs) with
a field instead of a property, a nonpublic getter, a nonpublic setter,
a nonpublic method or an optional method parameter. Each still permits
the direct C# calls in the assembly. Each must refuse edit approval,
leave the level at 11 and record zero captures. These controls model loss
of public metadata. They do not run a Unity linker or establish which
members a particular player retained.

## Cooperative player boundary

For a separately authorized disposable Mono or IL2CPP build, use the
staged files in a fresh project's Assets folder in Assembly-CSharp.
An explicit driver must call the [probe](ComponentProbe.cs) coroutine
`RunOnce(log)` on a dedicated active object in a named loaded scene.
There is no automatic activation. It creates its own leaf, passes the
dial to the extension, checks one edit and capture, destroys only that
component and waits a frame. It then requires destroyed-handle refusal,
fresh approval for a replacement on the same object, ambiguity refusal
and deferred root cleanup.

The AOT path requires retained component enumeration, type names and
Unity lifetime APIs. It uses direct property and method calls. A missing
or unresolvable type must fail lookup. This example does not enable the
Mono operation gate on IL2CPP or establish AOT stripping behavior, player
execution, existing-player attachment or general reflection support.
