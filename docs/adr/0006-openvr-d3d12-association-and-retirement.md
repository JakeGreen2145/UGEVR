# OpenVR D3D12 association and retirement evidence

## Decision

Stock OpenVR has no broker selector at initialization and no public compositor-side per-resource release fence. Background initialization can connect to the machine's existing SteamVR runtime without starting a server. Authenticate the connected broker after initialization and record the missing release API as `notSupportedByStockOpenVR`. The qualification is for an owned, isolated simulator run with an exact runtime build. It does not establish broker isolation from other software on the machine. [OpenVR API](https://github.com/ValveSoftware/openvr/wiki/API-Documentation)

### Independent association

- Start with no running `vrserver.exe` or `vrcompositor.exe`. The supervisor generates a fresh 256-bit broker session nonce, writes its lowercase hex encoding to the private `driver_unityvrtest.brokerSessionNonce` setting, and retains the original owned broker process, its PID and creation FILETIME, and the runtime Job handle. Require the original broker throughout the run. A PID with a different creation time invalidates the run.
- The Scene and the distinct Background observer read HMD property 10401 as the nonce string and property 10402 as the broker PID through their own `IVRSystem` after initialization. Both must match the supervisor's expectations before Scene submission, observer arming, or mirror work. A mismatch fails the run. A client can shut down only its own positively identified Init. Refuse any success if Init or teardown custody is uncertain.
- The supervisor authenticates the original Scene and observer PID and creation FILETIME against held process handles and exact Job membership. A one-shot handoff binds a fresh handoff nonce, broker session, original submit digest, frame identity and adapter LUID to those two clients. A repeated handoff nonce, wrong PID, wrong broker nonce or wrong submit digest invalidates the attempt.
- The observer must see both eye-specific tags after the paired GPU copy completes, with the compositor focused on the original Scene and a stable present through the read. Full Scene HUD and geometry verification must join the exact present and original submit. Refuse stale or crossed eye tags or evidence of an intervening present.

### Copy retirement and compositor progress

- `appQueueCopyRetired` is a successful signal after both scored `Submit()` calls on the exact D3D12 DIRECT queue supplied to SteamVR, followed by completion of that same fence on that device. Keep the original textures alive through the completed fence and refuse missing signals, wrong queue or frame, device loss, or an incomplete value. Valve documents that SteamVR transfers the image on the supplied queue. [Valve D3D12 documentation](https://github.com/ValveSoftware/openvr/wiki/DirectX12)
- `compositorRingOverwrittenAndMirrored` is a separate operational observation. The investigated SteamVR build uses a three-slot internal copy ring. Require at least four distinct successful sentinel pairs after scored frame N on the same scene and runtime. The independent observer must join and read both tags from a later stable sentinel at N+4 or beyond. Then require clean client shutdown and original `vrcompositor.exe` exit 0. Pin the investigated runtime build when using the ring depth. This observation cannot establish a compositor-side per-resource fence.
- A future `matrixQualified=true` requires all three facts to replay from original evidence on Python 3.11. Refuse a missing sentinel advance or queue fence in addition to the association negatives. The current Scene diagnostic keeps all qualification flags false. The official inventory currently dispatches six D3D11 OpenVR routes under `simulatorOnlyQualified`.

### Draft implementation limits

The Scene emits original scored-submit, paired mirror and queue-copy records. The queue-copy record is emitted only after the native query matches both completed fence receipts to the exact scored frame, texture tokens and submission queue. The offline verifier requires these records and checks a supplied independently pinned observer and sentinel bundle. A replay pass documents receipt consistency and leaves every live claim false.

The CPU supervisor starts only the pinned inert observer executable in a private Job with an explicit inherited handle list. The executable accepts one packet followed by EOF and checks its own PID, creation FILETIME and Job membership before acknowledging. Its synthetic broker/compositor identities and submission digest exercise the transport. The real supervisor-to-Scene and Background host wiring, sentinel production and independent per-present capture still need live-capable implementations behind the existing launch hold.
