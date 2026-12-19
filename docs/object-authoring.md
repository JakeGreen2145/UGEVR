# Read-only Unity object authoring

This is the Mono browsing and selector portion of #50. The managed injector project includes the source automatically. No startup hook, UI, profile writer or background poller activates it.

## Host integration

Capture the actual Unity main Thread in a trusted Unity callback. After an explicit user opt-in, create one browser for the session. The host supplies the thread because this boundary cannot independently identify Unity's thread. Schedule synchronous calls there, outside temporary camera borrowing. Discard the browser on opt-out and create a new one for a new session.

```csharp
var browser = new AuthoringBrowser(unityMainThread, explicitlyEnabled: true);
AuthoringSelector[] rows;
if (browser.Browse(approvedRoots, out rows) == AuthoringStatus.Complete)
{
    // Present rows for selection. Never choose the first match automatically.
}
AuthoringHandle handle;
if (browser.Resolve(approvedRoots, savedSelector, out handle) == AuthoringStatus.Unique)
{
    // Recheck on each later use with the current approved scope.
    var status = browser.Validate(approvedRoots, handle);
}
```

Supply a stable array of approved GameObjects for each call, including every relevant root in the intended scope. Each root starts its own path. Descendants include inactive children. No parent, global registry or other scene is searched. Repeated roots can produce ambiguity. A GameObject row has a null ComponentType. Component rows identify cameras and game-specific player scripts by type. The host must supply player semantics. Reads use scene validity, load state and name, object name, transforms, attached components, Unity null checks and CLR type identity. No script property inspection, method invocation, value editing or tracing is provided.

## Saving and rediscovering a selection

Persist only the three selector fields in the host's declared configuration. A YAML example for an object follows.

```yaml
SceneName: Map
Path: [World, "A/B"]
ComponentType: null
```

Reconstruct with `new AuthoringSelector(sceneName, path, componentType)`. Path segments are literal names starting at the approved root. For components retain the exact assembly-qualified type string from Browse. Matching is case-sensitive and covers the entire tuple. Renames or assembly version changes can require reselection. The selector constructor rejects malformed or oversized input. No instance ID, runtime scene handle, address or sibling order is saved.

Resolve scans the entire supplied scope before issuing a handle. Missing and Ambiguous both return no handle. Validate checks the issuing browser, Unity destruction, current uniqueness, managed wrapper identity for root and target, and runtime scene identity. Stale covers moved, replaced and out-of-scope selections. Destroyed indicates an observed destroyed wrapper or null root. Supply newly approved roots after scene recreation or respawn and explicitly Resolve again. A handle cannot follow a replacement. If a pool repurposes the same live wrappers with identical metadata between observations, the host must retire the browser at that lifetime boundary. A structural selector alone cannot detect that change.

## Limits and evidence

Each call accepts 1?32 roots, at most 512 object visits, 32 path segments, 2,048 attached components total and 512 UTF-16 code units per name or type. Unity returns all components of one object in a single array. The processing limit applies after that allocation. Overflows discard the whole scan. Missing scripts, invalid or unloaded scenes, unavailable metadata and engine read exceptions refuse discovery with Unavailable. No stripped or IL2CPP/AOT support is assumed.

Run `dotnet run --project tests/Authoring -c Release` for controlled checks against the small Unity stand-in. The regular Release managed build against each game's Managed directory checks API availability. Neither check exercises a live player, verifies native allocations or qualifies hardware.
