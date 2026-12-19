# Cooperative dial capture events

Run `sdk\examples\dial-events\run.cmd` from an x64 VS 2019 Native Tools
prompt with .NET 10. The disposable desktop fixture links the authored
[dial and lookup](../component-lookup/README.md) and models Unity objects.

`DialMethod.CaptureApproved` is an explicit after-success hook point.
Each host edit still requires its own scoped lookup and one-shot approval.
The observer cannot edit or invoke the dial through the event API. Direct
calls to the component bypass this wrapper. No method patching occurs.

The host opts in with `Subscribe(receive, true)`. A successful capture passes
a versioned 24-byte record to the native extension. It checks the subscription
and increasing call number, then synchronously reports the captured percentage
to the managed recipient. No callback or payload pointer survives that call.
An exception in the recipient fails the subscription without reversing the
approved edit. An in-flight unload is refused. Retry on the owner after return.

Successful `Unload` retires the native ticket and removes the managed listener.
The example invokes the authored method again and checks that both event
counts stay unchanged, even with a copied listener or replayed ticket.
Replacement requires a fresh object and explicit approval. Unload means
logical subscription removal. Both modules stay resident. No player runs.
