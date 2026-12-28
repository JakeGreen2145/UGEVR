# Unity v5 stereo handoff to OpenXR

See the [Mono v5 setup](v5-mono.md) and [D3D12 session contract](openxr-d3d12-session.md)
for the producer and consumer requirements.
## Ownership and ordering

Use one serialized, non-reentrant owner and coordinate device notifications with handoff. Pin the DLL, original dispatch, instance and monotonic session counter through cleanup.

1. Resolve Producer from one module. Create binds its current generation and creates a private DIRECT queue on the supplied device. D3D12Session checks runtime graphics requirements and owns the session. Poll between frames for session events. Replace the owner after producer reset.
2. Predict takes the session generation, monotonic frame number and texture revision. Use the returned views and exact frame for Stage with the original revision and corresponding Unity inputs. Keep their backing objects, contents and residency leased. Deliver the returned callback once, ordered after both writes. Only the engine worker touches its queue.
3. Call Finish with the current revision. Scheduled and Pending leave the prediction open for a later owner tick. Impose a host deadline and call Stop on timeout. Calling Finish without a ticket ends an empty frame. A revision change cancels handoff. The single consumer owns the token through collection. Do not independently take or drain it.
4. Only V5Take returning Ready transfers one reference per committed output. The producer checks its captured fence against the actual ExecuteCommandList return value. The consumer attaches those references locally and passes the COPY_SOURCE pair through the existing frame protocol. The staged transfer requires flagless sources and normal render-target destinations. Ordinary transfers retain their original queue and render-target checks. No exported data layout changes.
5. Transfer retains both eyes before execution and restores resource states on the session queue. OpenXR image release is ordered on that queue. A successful projection does not free the eyes. Predict checks the private fence before another frame. Stop drains both obligations independently and returns false while either is unresolved. Only pass true for proven callback discard. Keep producer inputs leased through terminal producer collection.
6. If abandoned, cancel and drain the producer with V5Drain and collect the session with D3D12Session::Collect on the owner thread before instance teardown. Unknown or Uncertain gives no completion proof. Retain unresolved resources and module, including on timeout. Join callbacks independently before unloading.

## Runtime limits

Check Unity scheduling, frame-fence progress during prediction, callback
quiescence and private-queue acceptance on the target runtime.
