<!-- Copyright (c) 2026 Jianbin Liu. -->

# Unity-Safe Profile

ros2cs remains the broad generated-message backend used by ROS2 For Unity.

The Unity-safe profile is a compatibility boundary, not a replacement runtime.
It describes APIs and validation patterns that must remain consumable by Unity
and downstream R2FU packages.

## Preserved Guarantees

- Generated message namespaces and public contracts remain stable.
- `ros2cs_common` and `ros2cs_core` stay Unity-compatible.
- R2FU asset packaging remains the downstream runtime target.
- New APIs are additive unless a dedicated migration plan says otherwise.
- Default node, graph, generated message, and artifact behavior remain
  equivalent unless an explicit migration plan changes them.

## Avoid In Unity-Facing APIs

- `ValueTask`
- `IAsyncEnumerable`
- `IAsyncDisposable`
- `ManualResetValueTaskSource`
- net8-only runtime dependencies
- direct dependency on `Rcl.NET.dll` or `Rosidl.Runtime.dll`

## Borrowed Rcl.NET Lessons

- Keep Unity-facing surfaces small.
- Prefer explicit runtime artifact closure.
- Validate with Unity Player smoke, not build-only evidence.
- Add graph convenience APIs without changing existing message behavior.
- Keep lightweight runtime behavior opt-in.

## Validation Status

Unity Player smoke and external ROS 2 echo validation are the target evidence for
Unity-facing runtime claims. Build-only evidence is not enough for those claims.

Recorded local R2FU Player or RViz2 acceptance evidence counts as runtime
validation when it is tied to the same ros2cs commit and runtime artifact. For
example, the Phase146B Lyrical Win64 run validated Unity Native R2FU, external
Lyrical RViz2, TF, and raw plus deskewed PointCloud2 visualization together.
That is local/manual runtime acceptance evidence for the recorded artifact and
scenario. It is stronger than build-only evidence for that path, but distinct
from public CI matrix coverage or a general Lyrical wait-set stability claim.

## Lightweight Node Options

`NodeOptions` defaults preserve the existing ros2cs node behavior. The existing
`Ros2cs.CreateNode(string nodeName)` overload continues to create nodes with the
default ROS 2 node options used by ros2cs before this profile work.

For minimal Unity runtime profiles where rosout is not needed, callers may opt
in explicitly:

```csharp
INode node = Ros2cs.CreateNode(
  "unity_lightweight_node",
  new NodeOptions { EnableRosout = false });
```

This is a ROS-visible tradeoff and should not be used as an implicit default for
R2FU or generated-message workflows.

## Service Ownership

Service callbacks receive a request wrapper owned by ros2cs. The wrapper is disposed after the
request has been processed. A callback should create and return a fresh response for each request.
Ros2cs disposes the returned response after copying it into native memory. When a callback throws,
or returns a response that is null or cannot be written (for example a null string field), ros2cs
logs the error and sends a default response so the matching client task can complete. A client
cannot tell this default response from a real one.

## Native Release Contract

`Node.IsDisposed` means the managed node no longer owns native resources. It
does not mean native cleanup succeeded. Callers that must know the native
outcome use the additive APIs below, which return `NativeReleaseResult`:

| Result | Meaning | What the caller may do |
| --- | --- | --- |
| `Succeeded` | This call released the native resources without error. | Nothing more. |
| `AlreadyReleased` | An earlier call released them without error. | Nothing more. |
| `RetryableFailure` | The failed step may be called again; ros2cs still owns what that step needs. It describes the failed step only: earlier steps of the same release may have run, and their errors stay in the final result. | Call the same API again. |
| `TerminalFailure` | An irreversible native step ran and reported an error, or a step reported an error whose effect on lower layers cannot be proven reversible. ros2cs never releases those resources again; native resources may have leaked. Later calls keep returning this result. | Report the error. Do not expect a retry to fix it. |

APIs:

- `NativeReleaseResult Node.TryDispose(out Exception error)`
- `NativeReleaseResult Ros2cs.TryRemoveNode(INode node, out Exception error)`
- `NativeReleaseResult Ros2cs.TryShutdown(out Exception error)`

The classification follows rcl behavior, which is the same on Humble, Jazzy
and Rolling:

- `rcl_node_fini` can destroy the rmw node and then return an error without
  clearing its handle, so calling it again could release resources twice. Any
  node release error, including a child entity cleanup error, is therefore
  `TerminalFailure`. Node release never returns `RetryableFailure`, and the
  node always leaves the `Ros2cs` node collection.
- `rcl_wait_set_fini` releases the wait set even when it reports an error, so
  a wait set error during shutdown is terminal.
- `rcl_shutdown` keeps the context valid when `rmw_shutdown` fails, so the step
  is `RetryableFailure` and a later `RCL_RET_ALREADY_SHUTDOWN` completes it. The
  rmw layer may still have changed state: `rmw_zenoh_cpp` marks itself shut down
  before a step that can fail, and a later call then returns OK. Only
  `RCL_RET_INVALID_ARGUMENT` is a known check that runs before any state change.
  Any other `rcl_shutdown` error stays in the shutdown result, so the completed
  shutdown reports `TerminalFailure` even if a retry succeeds.
- `rcl_context_fini` either rejects the context without touching it
  (`RetryableFailure`) or cleans it up and zeroes it even when a cleanup step
  fails (`TerminalFailure`). ros2cs tells them apart by whether the context
  still holds native state, and never finalizes a zeroed context again.

Shutdown runs nodes, wait set, `rcl_shutdown` and `rcl_context_fini` in that
order. A retryable failure stops before the later steps, keeps the context
owned and leaves `Ok()` false. The next `Shutdown` or `TryShutdown` resumes at
the failed step. A completed shutdown reports `TerminalFailure` if any step of
any of its attempts was terminal.

A `Shutdown()` or `TryShutdown()` call made from a callback inside a running
shutdown on the same thread, for example from a logger callback, does nothing
and reports `RetryableFailure`. The running call finishes the shutdown and
owns its result.

Re-initialization:

- After `RetryableFailure`, `Init()` throws `InvalidOperationException`,
  because the previous context is still owned. Finish the shutdown first.
- After success, `Init()` is allowed.
- After `TerminalFailure`, `Init()` is allowed because ros2cs no longer holds a
  native handle it could release. This is a recovery path, not a guarantee:
  lower layers may still hold resources. For example, `rcl_context_fini`
  zeroes the context even when `rmw_context_fini` refuses to clean up.
- A successful `Init()` clears the recorded result.

Existing APIs keep their signatures and normal-path behavior:

- `Node.Dispose()`, `Ros2cs.RemoveNode()` and `Ros2cs.Shutdown()` throw an
  `AggregateException` only from the call that ran native cleanup and hit an
  error. Later calls do not throw. Use the `Try` APIs to read the outcome.
- `Ros2cs.Shutdown()` after a retryable failure resumes the shutdown instead of
  returning silently.
- `Ros2cs.RemoveNode()` keeps its `bool` return value. It is not a native
  release outcome.

## Not A Replacement Track

The Unity-safe profile does not replace ros2cs generated message support. It is
a guardrail for future changes so ros2cs can borrow proven Unity validation and
boundary ideas without losing its main value: broad generated ROS 2 message
coverage and R2FU compatibility.
