# Managed desktop pose client

Reference UGEVR.Pose.csproj from a net35 or net10.0 client. The library consumes
the [v1 C ABI](../include/ugevr/pose.h) in the existing managed process. It loads
no host, starts no runtime and registers only when asked.

## Explicit registration

Supply two host bindings for the same publisher on its frame owner thread.
The [test client](../../tests/ManagedPoseSdk/Program.cs) shows cdecl P/Invoke
bindings for the [controlled host](../../tests/ManagedPoseSdk/host.cpp).
The public C header defines the descriptor and callback table. It does not
export start or stop functions.

```csharp
PoseClient client;
PoseStatus result = PoseClient.Start(Start, Stop, borrow => {
    HeadPose sample;
    if (borrow.TryRead(out sample) == PoseStatus.Ok)
        ConsumeCopy(sample);
}, out client);
```

Keep the successful client for shutdown. Call client.Stop() on the owner
thread and retry Busy after delivery returns. A successful stop is idempotent.
The adapter roots the client until successful stop or callback failure.
Dropping the last caller reference cannot stop the host and can leak the
registration. Never stop or replace it behind the adapter's back.

The host must synchronously copy the descriptor on successful start, retain
nothing on refusal or exception, and obey the [publisher lifetime](../README.md).
It must discard the registration on any nonzero callback result. The static
callback stays rooted for the application domain lifetime. The per-client
GCHandle is released on failure before returning to the publisher, which
must never call that user pointer again. Keep the module and domain loaded.

TryRead returns a value copy in tracking metres with XYZW rotation. The borrow
expires on callback exit, including exceptional exit. Other threads receive
WrongThread. Only retain the copy. A managed consumer exception becomes client
code CallbackFailed (-9) and the publisher reports failure without a native
exception. The adapter cannot isolate crashes or hung consumers.

## Offline x64 check

Use a Visual Studio 2019 x64 Native Tools prompt with .NET SDK 10, the .NET
Framework 3.5 Windows feature and cached Microsoft.NETFramework.ReferenceAssemblies
and Microsoft.NETFramework.ReferenceAssemblies.net35 packages (tested with
1.0.3). If needed, prime the cache once with
`dotnet restore tests\ManagedPoseSdk` while connected.

From the repository root run `tests\ManagedPoseSdk\run.cmd`. Restore uses only
a local source and the package cache. The script builds the real publisher
into a test DLL under build\ManagedPoseSdk and runs separate x64 processes
for each target. Expect two lines beginning with "Managed pose SDK x64 passed".
Coverage includes layout and values, explicit registration, forced GC, callback
and thread boundaries, generation changes, failure, replacement and teardown.
This is a controlled interop check only.
