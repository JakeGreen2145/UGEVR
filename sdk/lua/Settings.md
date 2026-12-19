# Per-profile Lua pose settings

Use [the independent injector adapter](Injector.md) with
[adjusted-height.lua](adjusted-height.lua). The ordinary TriggerTrusted path
has no settings access. To grant it, supply the previously reviewed source
bytes and pin, a profile label, the approved script basename and an existing
private local directory selected by the trusted consumer.

```csharp
// On an explicit operator command on the frame owner.
LuaPose selected;
string error;
var status = LuaPose.TriggerWithSettings(injector.PoseHost, "demo", "adjusted-height.lua",
    reviewedBytes, approvedSha256, settingsDirectory, out selected, out error);
if (status == PoseStatus.Ok)
{
    // Retain selected until Disable succeeds. Save only on an explicit edit.
    status = selected.SaveSettings(new LuaSettings(true, 150, 250), out error);
}
```

The example converts a 1.5 m input to -2 m after this save. The callback
receives a fresh second argument with three fields. Lua can change its copy.
Only the owner can commit values. No paths, streams or save functions cross
into Lua. Save between frames, outside publication. It performs synchronous
disk I/O. Read the current immutable values from selected.Settings.

| Field | Type | Allowed | Default |
| --- | --- | --- | --- |
| invert | boolean | true or false | false |
| gain_percent | integer | 0 through 400 | 100 |
| offset_mm | integer | -2000 through 2000 | 0 |

## Identity and lifetime

The filename is uppercase SHA-256 of the exact case-sensitive ASCII
`profile/basename` followed by `.yaml`. Labels are 1–64 ASCII letters, digits,
underscores, dots or hyphens without trailing dots. The source hash binds the
contents. For the repository LF example the entire canonical document is

```yaml
schema_version: 1
adaptation: "demo/adjusted-height.lua"
source_sha256: "0541358CC117CBC47FD36FC27EE0C6598AADC60570FE27671BDD7BF5670CB3C5"
invert: true
gain_percent: 150
offset_mm: 250
```

Missing files use defaults without writing. Only ordered ASCII YAML with LF
including the final newline, at most 512 bytes, is accepted. Unknown fields,
aliases, duplicate keys, noncanonical numbers, alternate versions and mismatched
identities fail activation before Lua runs. There is no automatic migration.
For a separately approved changed script choose a new basename or explicitly
archive the previous record while disabled.

ReloadTrusted releases the old grant and reads the committed record with the
same digest. Disable revokes the object's settings and callback access while
retaining the file. A saved record never grants approval. A Lua callback error
blocks further saves. The shipping host can close without a notification, so
the trusted owner must call Disable on teardown or withdrawal of consent.
Use a fresh explicit activation to resume.

## Storage and checks

Use a trusted, access-controlled, canonical absolute directory on a fixed
local Windows drive. Avoid trailing separators, short paths and linked
ancestors. The adapter rejects reparse points and multiply linked files.
Cooperating writers use an exclusive lock, compare the previous document and
commit by same-directory write-through rename. A failed replacement keeps
the original values in memory and on disk. Reload to resolve an external edit.
The directory must be protected against concurrent hostile namespace changes.
The format provides no authentication of settings against a local writer.

Run [the bridge checks](Injector.md#controlled-verification) on a local volume
supporting hard links. Both CLR targets exercise synthetic samples through the
shipping bridge, profile isolation, copied values, revocation, rejected records,
a real blocked replacement and an external edit. No live player, settings UI
or package integration is covered.
