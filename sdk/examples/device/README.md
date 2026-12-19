# Borrow the active runtime and graphics identity

In an x64 VS 2019 Native Tools prompt run `sdk\examples\device\run.cmd`.
The independent [C extension](client.c) needs only its own header and the
[public device companion](../../include/ugevr/device.h). Pose v1 is unchanged.

The cooperative frame owner explicitly supplies a session and a device ID,
plus runtime and graphics backend labels. The extension validates the API
and uses the current pose callback handle to acquire identity for that
exact generation and frame. Only the value copy survives callback return.
The API table stays resident. Never dereference IDs, release objects or
assume that equal IDs across generations denote the same resource.

The offline host switches from synthetic OpenXR/D3D11 to OpenVR/D3D12
labels, then reuses the first IDs under a new generation. The client must
reacquire each time. Checks cover stale delivery, expired handles, foreign
threads, replacement during dispatch, invalid inputs and stop. No runtime
or GPU is loaded. Real native pointer access and device operations are outside
this identity-only contract.
