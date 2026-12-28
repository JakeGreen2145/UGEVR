# OpenVR D3D12 queue and resource ownership

## Decision

Track completion on the same D3D12 DIRECT queue supplied to SteamVR.
Signal the queue after both eye submissions and retain the textures at least until
that fence completes. Keep the lease until runtime use has also ended. Reject an incomplete value, a device loss or a fence
from another queue. Valve describes the copy in its
[D3D12 integration guide](https://github.com/ValveSoftware/openvr/wiki/DirectX12).

## Limits

Application queue completion covers work ordered on that queue. Stock
OpenVR provides no public per-resource compositor release fence. A later
present or a mirror read cannot prove that the compositor has released a
particular texture. Follow the [submission contract](../openvr-d3d12-submission.md)
for ownership, refusal and teardown.
