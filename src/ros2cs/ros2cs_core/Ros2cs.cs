// Copyright 2019-2021 Robotec.ai
// Modifications Copyright (c) 2026 Jianbin Liu.
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//    http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

// Modifications by Jianbin Liu:
// - Added coordinated shutdown of nodes, wait set, and rcl context.
// - Added spin callback tracking to prevent synchronous call reentry.
// - Serialized wait set access and reduced reconnect/spin noise.
// - Suppressed the static shutdown finalizer after explicit Shutdown.
// - Clarified context and wait-set lifecycle invariants.
// - Pruned directly disposed nodes before enforcing name uniqueness.
// - Added opt-in node options without changing the default CreateNode overload.
// - Added TryShutdown/TryRemoveNode release outcomes; a retryable shutdown failure keeps the context
//   owned so the next Shutdown resumes it, and Init is rejected until then.
// - Kept uncertain rcl_shutdown errors in the shutdown result and ignored same-thread reentry.
// - Rolled back the context through the shutdown state machine when wait-set initialization fails.
// - Published the RMW identifier to the Windows typesupport backend preload on Init.
// - Kept every Init step after rclcs_init under the rollback.
// - Logged node creation results only after registration and outside the global lock.

using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace ROS2
{
  /// <summary> Primary ros2 C# static class </summary>
  /// <remarks> This class interfaces with rcl library to handle initalization, shutdown,
  /// creation and removal of nodes as well as spinning (no executors are implemented).
  /// Note that the interface is through rcl and not rclcpp, the primary reason is that marshalling
  /// into generic interface api is not feasible, especially when we don't know all possible instantiations
  /// (as it is the case with custom generated messages).
  /// </remarks>
  public static class Ros2cs
  {
    private static readonly Destructor destructor = new Destructor();
    private static readonly object mutex = new object();
    // Guards native context validation/finalization without participating in node lock ordering.
    private static readonly object contextMutex = new object();
    // Wait set access is serialized separately so shutdown waits for at most the active SpinOnce timeout.
    private static readonly object waitSetMutex = new object();
    private const int FinalizerWaitSetMutexTimeoutMs = 100;
    [ThreadStatic]
    // Tracks callback execution per spinning thread to reject deadlock-prone synchronous client calls.
    private static int spinCallbackDepth;
    [ThreadStatic]
    private static int spinInvocationDepth;
    [ThreadStatic]
    private static ISubscriptionBase[] spinSubscriptionSnapshot;
    [ThreadStatic]
    private static IClientBase[] spinClientSnapshot;
    [ThreadStatic]
    private static IServiceBase[] spinServiceSnapshot;
    private static volatile bool initialized = false;  // for most part equivalent to rcl::ok()
    // true before first Init() so shutdown never finalizes a context in the pre-init state.
    // After Init(), it prevents rcl_context_fini from running twice across shutdown attempts.
    private static volatile bool contextFinalized = true;
    // Guarded by mutex. A shutdown that could not release the context keeps it owned so a later
    // Shutdown resumes at the failed step and Init cannot overwrite a context that is still live.
    private static bool shutdownPending;
    // Guarded by mutex. True while a shutdown attempt runs; lock is reentrant, so a call from a callback
    // on the same thread (for example a logger callback) must not run or complete the outer attempt.
    private static bool shutdownRunning;
    private static bool rclShutdownCompleted;
    // Terminal errors collected across the attempts of one shutdown, and the outcome of the last one.
    private static List<Exception> shutdownTerminalErrors;
    private static NativeReleaseResult lastShutdownResult = NativeReleaseResult.AlreadyReleased;
    private static AggregateException lastShutdownError;
    private static rcl_context_t global_context;  // a simplification, we only use global default context
    private static rcl_allocator_t default_allocator;
    private static List<INode> nodes = new List<INode>(); // kept to shutdown everything in order
    private static readonly Lazy<string> RmwImplementation =
      new Lazy<string>(() => Utils.PtrToString(NativeRmwInterface.rmw_native_interface_get_implementation_identifier()));
    private const string DirectSpinFallbackEnvVar = "ROS2CS_SPIN_FALLBACK";
    private static WaitSet WaitSet;

    /// <summary>Expose the process wait set to friend tests without widening the public API.</summary>
    internal static WaitSet GetWaitSetForTests()
    {
      return WaitSet;
    }

    /// <summary>Expose the wait-set gate to deterministic lifecycle tests.</summary>
    internal static object GetWaitSetMutexForTests()
    {
      return waitSetMutex;
    }

    /// <summary>Report whether a wait-set native wait is currently in progress.</summary>
    internal static bool IsWaitSetWaitActiveForTests
    {
      get { return waitSetWaitActive; }
    }

    internal static bool IsSpinActiveForTests
    {
      get { return waitSetWaitActive || directSpinWaitActive; }
    }

    internal static string ActiveSpinModeForTests
    {
      get { return useDirectSpinFallback ? "direct" : "wait-set"; }
    }

    /// <summary>Synchronize tests after the current spin snapshot has been captured.</summary>
    internal static Action SpinSnapshotReadyHookForTests { get; set; }

    /// <summary>Enter the wait-set gate for explicit disposal or bounded finalization.</summary>
    internal static bool TryEnterWaitSetMutex(bool explicitDisposal)
    {
      if (explicitDisposal)
      {
        Monitor.Enter(waitSetMutex);
        return true;
      }

      return Monitor.TryEnter(waitSetMutex, FinalizerWaitSetMutexTimeoutMs);
    }

    /// <summary>Leave the wait-set gate acquired by a disposal path.</summary>
    internal static void ExitWaitSetMutex()
    {
      Monitor.Exit(waitSetMutex);
    }
    private static bool destructorFinalizerSuppressed;
    private static volatile bool useDirectSpinFallback;
    private static volatile string directSpinFallbackReason;
    private static int directSpinFallbackLogged;
    private static volatile bool waitSetWaitActive;
    private static volatile bool directSpinWaitActive;

    /// <summary>Whether the current thread is executing subscription/client/service callbacks.</summary>
    internal static bool IsInSpinCallback
    {
      get { return spinCallbackDepth > 0; }
    }

    /// <summary> Globally initialize ros2 (rcl) </summary>
    /// <remarks> Note that only a single context is used. If needed, support for multiple
    /// contexts can be added in a rather straightforward way throughout api.
    /// Throws InvalidOperationException while a previous shutdown reported
    /// <see cref="NativeReleaseResult.RetryableFailure"/>, because that context is still owned.
    /// Init is allowed after <see cref="NativeReleaseResult.TerminalFailure"/> because ros2cs no
    /// longer holds a native handle it could release. That is a recovery path, not a guarantee:
    /// lower layers may still hold resources from the failed shutdown. </remarks>
    public static void Init()
    {
      lock (mutex)
      {
        if (initialized)
        {
          return;
        }
        if (shutdownPending)
        {
          throw new InvalidOperationException(
            "Ros2cs cannot initialize while a previous shutdown still owns the native context; call Shutdown again first.");
        }

        Exception initError = null;
        lock (contextMutex)
        {
          default_allocator = NativeRcl.rcutils_get_default_allocator();
          global_context = NativeRcl.rcl_get_zero_initialized_context();
          Utils.CheckReturnEnum(NativeRclInterface.rclcs_init(ref global_context, default_allocator));
          // Every step after rclcs_init runs under the rollback, so a failure never leaves a live context unowned.
          try
          {
            WaitSet = new WaitSet(ref global_context, default_allocator);
            if (NativeLifecycleFaultInjection.Decide(NativeLifecycleCall.InitCompletion, null) != NativeLifecycleFault.None)
            {
              throw new InvalidOperationException("Injected failure after the wait set was created.");
            }
            useDirectSpinFallback = ResolveDirectSpinFallback(out directSpinFallbackReason);
            directSpinFallbackLogged = 0;
            TypeSupportBackends.RmwImplementation = GetRMWImplementation();
            initialized = true;
          }
          catch (Exception e)
          {
            initError = e;
          }
          // The context is live either way; a failed Init hands it to the shutdown state machine below.
          contextFinalized = false;
        }
        if (initError != null)
        {
          // Outside contextMutex: the shutdown path takes waitSetMutex, which ranks after Ros2cs.mutex
          // but must not be taken under the contextMutex leaf.
          RollBackFailedInit(initError);
        }
        lastShutdownResult = NativeReleaseResult.AlreadyReleased;
        lastShutdownError = null;
        if (destructorFinalizerSuppressed)
        {
          GC.ReRegisterForFinalize(destructor);
          destructorFinalizerSuppressed = false;
        }
      }
    }

    /// <summary>Release the context of an Init that failed after rclcs_init succeeded.</summary>
    /// <remarks>
    /// Uses the same steps as Shutdown, so a rollback that cannot release the context keeps it owned:
    /// Init stays rejected and the next Shutdown resumes the failed step. Rethrows the original Init
    /// error when the rollback is clean, otherwise throws it together with the rollback errors.
    /// </remarks>
    private static void RollBackFailedInit(Exception initError)
    {
      shutdownPending = true;
      rclShutdownCompleted = false;
      shutdownTerminalErrors = null;
      shutdownRunning = true;
      AggregateException rollbackError;
      try
      {
        ContinueShutdown(out rollbackError);
      }
      finally
      {
        shutdownRunning = false;
      }

      if (rollbackError == null)
      {
        ExceptionDispatchInfo.Capture(initError).Throw();
      }
      List<Exception> errors = new List<Exception> { initError };
      errors.AddRange(rollbackError.InnerExceptions);
      throw new AggregateException("Ros2cs initialization failed and its rollback reported errors.", errors);
    }

    /// <summary>Return the active RMW implementation identifier reported by the native rmw layer.</summary>
    public static string GetRMWImplementation()
    {
      return RmwImplementation.Value;
    }

    /// <summary> Globally shutdown ros2 (rcl) </summary>
    /// <remarks> Disposes all nodes, the wait set and the rcl context. Ok() returns false once
    /// Shutdown starts. Throws an AggregateException only from a call that ran native cleanup and hit
    /// an error. After <see cref="NativeReleaseResult.RetryableFailure"/> the next call resumes the
    /// failed step; after a completed shutdown further calls do nothing.
    /// Use <see cref="TryShutdown"/> to read the native outcome. </remarks>
    public static void Shutdown()
    {
      ShutdownCore(out AggregateException error, out bool performed);
      if (performed && error != null)
      {
        throw error;
      }
    }

    /// <summary> Globally shutdown ros2 (rcl) and report the native outcome instead of throwing. </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><see cref="NativeReleaseResult.Succeeded"/>: this call completed shutdown without error.</item>
    /// <item><see cref="NativeReleaseResult.AlreadyReleased"/>: not initialized, or the last shutdown
    /// succeeded. Nothing was done.</item>
    /// <item><see cref="NativeReleaseResult.RetryableFailure"/>: rcl_shutdown failed, or
    /// rcl_context_fini rejected the context before cleaning it up. The failed step may be called
    /// again: the context is still owned, Ok() is false and Init is rejected. It does not mean that
    /// nothing irreversible happened earlier in the shutdown. Call TryShutdown or Shutdown again to
    /// resume. A call made from a callback inside a running shutdown on the same thread (for example
    /// a logger callback) does nothing and also reports this result; the running call finishes.</item>
    /// <item><see cref="NativeReleaseResult.TerminalFailure"/>: node, wait set or context cleanup ran
    /// and reported an error, or rcl_shutdown reported an error other than INVALID_ARGUMENT, in this
    /// or an earlier attempt of the same shutdown. No native resource is released twice. The result
    /// is kept until the next successful Init.</item>
    /// </list>
    /// </remarks>
    /// <param name="error"> Errors behind a failure result, or null. </param>
    public static NativeReleaseResult TryShutdown(out Exception error)
    {
      NativeReleaseResult result = ShutdownCore(out AggregateException shutdownError, out _);
      error = shutdownError;
      return result;
    }

    /// <summary>Start or resume shutdown; performed is true when this call ran native cleanup.</summary>
    private static NativeReleaseResult ShutdownCore(out AggregateException error, out bool performed)
    {
      lock (mutex)
      {
        if (shutdownRunning)
        {
          // Only the thread that holds mutex can get here, from a callback inside the running attempt.
          performed = false;
          error = new AggregateException(
            new InvalidOperationException("Ros2cs shutdown is already running on this thread."));
          return NativeReleaseResult.RetryableFailure;
        }

        if (!initialized && !shutdownPending)
        {
          performed = false;
          error = lastShutdownError;
          return lastShutdownResult == NativeReleaseResult.TerminalFailure
            ? NativeReleaseResult.TerminalFailure
            : NativeReleaseResult.AlreadyReleased;
        }

        performed = true;
        shutdownRunning = true;
        try
        {
          if (initialized)
          {
            SuppressDestructorFinalizer();
            initialized = false;
            shutdownPending = true;
            rclShutdownCompleted = false;
            shutdownTerminalErrors = null;
            Ros2csLogger.GetInstance().LogInfo("Ros2cs shutdown");
          }

          return ContinueShutdown(out error);
        }
        finally
        {
          shutdownRunning = false;
        }
      }
    }

    /// <summary>Run the remaining shutdown steps in order. A retryable failure stops before later
    /// steps, because each step requires the previous one to have completed.</summary>
    private static NativeReleaseResult ContinueShutdown(out AggregateException error)
    {
      List<Exception> attemptErrors = null;

      // Wait for any in-flight rcl_wait before finalizing entity handles stored in the wait set.
      lock (waitSetMutex)
      {
        // Dispose nodes before rcl_shutdown so child handles can finalize against a valid context.
        // Explicit node release never reports a retryable failure, so every node leaves the list.
        foreach (INode node in nodes.ToArray())
        {
          NativeReleaseResult nodeResult =
            ((Node)node).ReleaseExplicitly(false, out AggregateException nodeError, out bool nodePerformed);
          nodes.Remove(node);
          if (nodePerformed && nodeResult == NativeReleaseResult.TerminalFailure)
          {
            AddTerminalShutdownError(ref attemptErrors, nodeError);
          }
        }

        if (WaitSet != null)
        {
          try
          {
            WaitSet.Dispose();
          }
          catch (Exception e)
          {
            // rcl_wait_set_fini releases the wait set even when it reports an error.
            AddTerminalShutdownError(ref attemptErrors, e);
          }
          finally
          {
            WaitSet = null;
          }
        }
      }

      useDirectSpinFallback = false;
      directSpinFallbackReason = null;
      directSpinFallbackLogged = 0;

      if (!rclShutdownCompleted)
      {
        int ret = NativeLifecycleFaultInjection.Invoke(
          NativeLifecycleCall.Shutdown, null, () => NativeRcl.rcl_shutdown(ref global_context));
        // ALREADY_SHUTDOWN means an earlier attempt completed this step. On failure rcl keeps the
        // context valid, so rcl_shutdown may be called again, but the rmw layer may already have
        // changed state: rmw_zenoh_cpp marks itself shut down before a step that can fail, and a later
        // call then returns OK. Only INVALID_ARGUMENT is a known check that runs before any state
        // change; any other error stays in the shutdown result so a retry cannot turn it into success.
        if (ret == (int)RCLReturnEnum.RCL_RET_OK || ret == (int)RCLReturnEnum.RCL_RET_ALREADY_SHUTDOWN)
        {
          rclShutdownCompleted = true;
        }
        else
        {
          Exception shutdownError = Utils.CreateRclException(ret, Utils.PopRclErrorString());
          if (ret == (int)RCLReturnEnum.RCL_RET_INVALID_ARGUMENT)
          {
            AddException(ref attemptErrors, shutdownError);
          }
          else
          {
            AddTerminalShutdownError(ref attemptErrors, shutdownError);
          }
          error = new AggregateException(attemptErrors);
          return NativeReleaseResult.RetryableFailure;
        }
      }

      if (!contextFinalized)
      {
        int ret;
        lock (contextMutex)
        {
          ret = NativeLifecycleFaultInjection.Invoke(
            NativeLifecycleCall.ContextFini, null, () => NativeRcl.rcl_context_fini(ref global_context));
          // rcl_context_fini either rejects the context without touching it, or cleans it up and
          // zeroes it even when a cleanup step fails. A zeroed context must never be finalized again.
          if (ret == (int)RCLReturnEnum.RCL_RET_OK || !global_context.HasImpl)
          {
            contextFinalized = true;
          }
        }

        if (ret != (int)RCLReturnEnum.RCL_RET_OK)
        {
          Exception contextError = Utils.CreateRclException(ret, Utils.PopRclErrorString());
          if (!contextFinalized)
          {
            AddException(ref attemptErrors, contextError);
            error = new AggregateException(attemptErrors);
            return NativeReleaseResult.RetryableFailure;
          }
          AddTerminalShutdownError(ref attemptErrors, contextError);
        }
      }

      shutdownPending = false;
      lastShutdownResult = shutdownTerminalErrors == null
        ? NativeReleaseResult.Succeeded
        : NativeReleaseResult.TerminalFailure;
      lastShutdownError = shutdownTerminalErrors == null ? null : new AggregateException(shutdownTerminalErrors);
      shutdownTerminalErrors = null;
      error = lastShutdownError;
      return lastShutdownResult;
    }

    /// <summary>Record an error from an irreversible shutdown step for this attempt and the final result.</summary>
    private static void AddTerminalShutdownError(ref List<Exception> attemptErrors, Exception error)
    {
      AddException(ref attemptErrors, error);
      AddException(ref shutdownTerminalErrors, error);
    }

    /// <summary> Whether ros2 C# is initialized </summary>
    /// <remarks>
    /// Only when this function returns true a node can be created and spinning works
    /// </remarks>
    public static bool Ok()
    {
      return initialized && !contextFinalized;
    }

    /// <summary> Helper class to handle Ros2cs finalization </summary>
    /// <remarks> Could be understood as Ros2cs destructor. Can be called from GC if Shutdown
    /// was not called explicitly. Also, handles context finalization. </remarks>
    private sealed class Destructor
    {
      ~Destructor()
      {
        try
        {
          Ros2cs.Shutdown();
        }
        catch
        {
        }
      }
    }

    /// <summary>Prevent the static finalizer from re-entering Shutdown after explicit shutdown starts.</summary>
    private static void SuppressDestructorFinalizer()
    {
      if (destructorFinalizerSuppressed)
      {
        return;
      }

      GC.SuppressFinalize(destructor);
      destructorFinalizerSuppressed = true;
    }

    /// <summary> Create a ros2 (rcl) node using default node options. </summary>
    /// <remarks> Creates a node in the global context and adds it to an internal collection.
    /// Checks for name uniqueness. Throws if name is not unique or Ok() is not true. </remarks>
    /// <param name="nodeName"> A valid node name, which will be first checked for uniqueness,
    /// then validated inside rcl according to naming rules (will throw exception if invalid). </param>
    /// <returns>
    /// The registered node. A concurrent <see cref="Shutdown"/> or a logging callback that
    /// calls <see cref="Shutdown"/> can dispose the node before this method returns.
    /// </returns>
    public static INode CreateNode(string nodeName)
    {
      return CreateNodeCore(nodeName, NodeOptions.Default);
    }

    /// <summary> Create a ros2 (rcl) node using explicit node options. </summary>
    /// <remarks> Creates a node in the global context and adds it to an internal collection.
    /// Checks for name uniqueness. Throws if name is not unique or Ok() is not true. </remarks>
    /// <param name="nodeName"> A valid node name, which will be first checked for uniqueness,
    /// then validated inside rcl according to naming rules (will throw exception if invalid). </param>
    /// <param name="options"> Options applied to native node defaults before creation. </param>
    /// <returns>
    /// The registered node. A concurrent <see cref="Shutdown"/> or a logging callback that
    /// calls <see cref="Shutdown"/> can dispose the node before this method returns.
    /// </returns>
    public static INode CreateNode(string nodeName, NodeOptions options)
    {
      if (options == null)
      {
        throw new ArgumentNullException(nameof(options));
      }

      return CreateNodeCore(nodeName, options);
    }

    /// <summary>Shared node creation path for default and explicit node options.</summary>
    private static INode CreateNodeCore(string nodeName, NodeOptions options)
    {
      Node new_node = null;
      lock (mutex)
      {
        if (Ok())
        {
          nodes.RemoveAll(node => node.IsDisposed);
          foreach (var node in nodes)
          {
            if (node.Name == nodeName)
            {
              throw new InvalidOperationException("Node with name " + nodeName + " already exists, cannot create");
            }
          }

          new_node = new Node(nodeName, ref global_context, options);
          nodes.Add(new_node);
        }
      }

      // Log only after the node is registered and the global lock is released: an application
      // log callback may call Shutdown, which must see and finalize this node.
      if (new_node == null)
      {
        Ros2csLogger.GetInstance().LogError("Ros2cs is not initialized, cannot create node");
        throw new NotInitializedException();
      }
      Ros2csLogger.GetInstance().LogInfo("Node initialized");
      return new_node;
    }

    /// <summary> Remove and dispose ros2 (rcl) node </summary>
    /// <remarks> You can call Shutdown to dispose all the nodes, this is only needed when
    /// node needs to be removed while others are still meant to be running </remarks>
    /// <param name="node"> a node to remove as returned by previous CreateNode call </param>
    /// <returns> Whether the node was in the internal collection, which should always be true
    /// unless this is called more than once for a node (which is ok). Return value can be
    /// safely ignored. It is not a native release outcome; use <see cref="TryRemoveNode"/>
    /// for that. Native cleanup errors are thrown only by the call that ran the cleanup. <returns>
    public static bool RemoveNode(INode node)
    {
      lock (mutex)
      {
        if (!initialized)
        {
          return false; // removal is handled with shutdown already
        }

        Node rosNode = node as Node;
        if (rosNode == null)
        {
          try
          {
            node.Dispose();
          }
          finally
          {
            nodes.Remove(node);
          }
          return true;
        }

        // Node release is never retried, so the node leaves the collection whatever the outcome.
        rosNode.ReleaseExplicitly(true, out AggregateException error, out bool performed);
        nodes.Remove(node);
        if (performed && error != null)
        {
          throw error;
        }
        return true;
      }
    }

    /// <summary> Remove and dispose a node created by CreateNode, reporting the native outcome. </summary>
    /// <remarks> Works in every runtime state. A node already released by Shutdown or Dispose
    /// reports the outcome recorded then: <see cref="NativeReleaseResult.AlreadyReleased"/> after
    /// success, or <see cref="NativeReleaseResult.TerminalFailure"/> again after a failed release.
    /// See <see cref="Node.TryDispose"/> for the node release contract. </remarks>
    /// <param name="node"> a node returned by CreateNode </param>
    /// <param name="error"> Errors from the native cleanup that produced the result, or null. </param>
    public static NativeReleaseResult TryRemoveNode(INode node, out Exception error)
    {
      if (node == null)
      {
        throw new ArgumentNullException(nameof(node));
      }
      Node rosNode = node as Node;
      if (rosNode == null)
      {
        throw new ArgumentException("Only nodes created by Ros2cs.CreateNode can be removed.", nameof(node));
      }

      lock (mutex)
      {
        NativeReleaseResult result = rosNode.ReleaseExplicitly(true, out AggregateException releaseError, out _);
        if (result != NativeReleaseResult.RetryableFailure)
        {
          nodes.Remove(node);
        }
        error = releaseError;
        return result;
      }
    }

    /// <summary> Spin on a single node </summary>
    /// <remarks> Spin should be called in a dedicate spinning thread in your
    /// application layer since it runs in a blocking infinite loop. Will return when some work is
    /// executed (a callback for each subscription that received a message) or after a timeout.
    /// Note that you don't need to spin if you are only publishing (like in ros2).
    /// Only subscriptions are executed currently, no timers or other executables.
    /// Shutdown waits for an in-flight wait-set wait to return, so shutdown latency can be up to
    /// timeoutSec. If no entities are registered, SpinOnce returns immediately and Shutdown does not
    /// wait for the caller-side empty-spin sleep. </remarks>
    /// <param name="node"> A node to spin on </param>
    /// <param name="timoutSec"> Maximum time to wait for execution item (e. g. subscription) </param>
    public static void Spin(INode node, double timeoutSec = 0.1)
    {
      ValidateSpinTimeout(timeoutSec);
      while (initialized)
      {
        if (!SpinOnce(node, timeoutSec))
        {
          // No entities registered; sleep to avoid busy-waiting before retrying.
          Thread.Sleep(TimeSpan.FromSeconds(timeoutSec));
        }
      }
    }

    /// <summary> Spin overload for multiple nodes </summary>
    /// <remarks> This overload saves on implicit List creation. Shutdown waits for an in-flight
    /// wait-set wait to return, so shutdown latency can be up to timeoutSec. Empty-spin sleeps are
    /// outside the shutdown serialization path. </remarks>
    /// <see cref="Spin(INode,double)"/>
    public static void Spin(List<INode> nodes, double timeoutSec = 0.1)
    {
      ValidateSpinTimeout(timeoutSec);
      while (initialized)
      {
        if (!SpinOnce(nodes, timeoutSec))
        {
          // No entities registered; sleep to avoid busy-waiting before retrying.
          Thread.Sleep(TimeSpan.FromSeconds(timeoutSec));
        }
      }
    }

    /// <summary> Spin only once </summary>
    /// <remarks> This overload is meant for when the while loop is better to
    /// handle in the application layer. </remarks>
    /// <returns> Whether the wait set was populated and waited on. Timeout with entities returns true. </returns>
    /// <see cref="Spin(INode,double)"/>
    public static bool SpinOnce(INode node, double timeoutSec = 0.1)
    {
      ValidateSpinTimeout(timeoutSec);
      return SpinOnceCore(node, null, timeoutSec);
    }

    /// <summary> SpinOnce overload for multiple nodes </summary>
    /// <remarks> This overload saves on implicit List creation. Shutdown waits for an in-flight
    /// spin wait to return, so shutdown latency can be up to timeoutSec. </remarks>
    /// <returns> Whether the wait set was populated and waited on. Timeout with entities returns true. </returns>
    /// <see cref="SpinOnce(INode,double)"/>
    public static bool SpinOnce(List<INode> nodes, double timeoutSec = 0.1)
    {
      ValidateSpinTimeout(timeoutSec);
      return SpinOnceCore(null, nodes, timeoutSec);
    }

    private static void ValidateSpinTimeout(double timeoutSec)
    {
      if (timeoutSec < 0)
      {
        throw new ArgumentOutOfRangeException(nameof(timeoutSec));
      }
    }

    /// <summary>Shared spin path for single-node and multi-node public overloads.</summary>
    private static bool SpinOnceCore(INode singleNode, List<INode> nodes, double timeoutSec)
    {
      bool useThreadStaticSnapshot = spinInvocationDepth == 0;
      spinInvocationDepth++;
      ISubscriptionBase[] allSubscriptions = useThreadStaticSnapshot
        ? spinSubscriptionSnapshot
        : null;
      IClientBase[] allClients = useThreadStaticSnapshot ? spinClientSnapshot : null;
      IServiceBase[] allServices = useThreadStaticSnapshot ? spinServiceSnapshot : null;
      int subscriptionCount = 0;
      int clientCount = 0;
      int serviceCount = 0;
      string directSpinFallbackLogReason = null;

      try
      {
        lock (mutex)
        {
          if (!initialized)
          {
            return false;
          }

          // Snapshot entity collections under the global/node locks, then release them before waiting.
          if (singleNode != null)
          {
            AppendNodeEntities(
              singleNode,
              ref allSubscriptions,
              ref subscriptionCount,
              ref allClients,
              ref clientCount,
              ref allServices,
              ref serviceCount);
          }
          else
          {
            foreach (INode nodeInterface in nodes)
            {
              AppendNodeEntities(
                nodeInterface,
                ref allSubscriptions,
                ref subscriptionCount,
                ref allClients,
                ref clientCount,
                ref allServices,
                ref serviceCount);
            }
          }
        }

        Action snapshotReadyHook = SpinSnapshotReadyHookForTests;
        if (snapshotReadyHook != null)
        {
          snapshotReadyHook();
        }

        if (subscriptionCount == 0 && clientCount == 0 && serviceCount == 0)
        {
          return false;
        }

        bool success;
        lock (waitSetMutex)
        {
          if (!initialized)
          {
            return false;
          }

          if (useDirectSpinFallback)
          {
            if (Interlocked.Exchange(ref directSpinFallbackLogged, 1) == 0)
            {
              directSpinFallbackLogReason = directSpinFallbackReason;
            }
            try
            {
              directSpinWaitActive = true;
              SleepForSpinTimeout(timeoutSec);
              success = true;
            }
            finally
            {
              directSpinWaitActive = false;
            }
          }
          else
          {
            if (WaitSet == null)
            {
              return false;
            }

            WaitSet.Resize(
              (ulong)subscriptionCount,
              (ulong)clientCount,
              (ulong)serviceCount
            );
            int registeredSubscriptionCount = 0;
            for (int i = 0; i < subscriptionCount; i++)
            {
              ISubscriptionBase subscription = allSubscriptions[i];
              AddResult result = WaitSet.TryAddSubscription(subscription, out ulong index);
              ThrowIfWaitSetFull(result, "subscription");
              if (result == AddResult.DISPOSED)
              {
                allSubscriptions[i] = null;
                continue;
              }
              ThrowIfWaitSetIndexMismatch(index, registeredSubscriptionCount, "subscription");
              allSubscriptions[registeredSubscriptionCount++] = subscription;
            }
            if (allSubscriptions != null && registeredSubscriptionCount < subscriptionCount)
            {
              Array.Clear(allSubscriptions, registeredSubscriptionCount, subscriptionCount - registeredSubscriptionCount);
            }
            subscriptionCount = registeredSubscriptionCount;
            int registeredClientCount = 0;
            for (int i = 0; i < clientCount; i++)
            {
              IClientBase client = allClients[i];
              AddResult result = WaitSet.TryAddClient(client, out ulong index);
              ThrowIfWaitSetFull(result, "client");
              if (result == AddResult.DISPOSED)
              {
                allClients[i] = null;
                continue;
              }
              ThrowIfWaitSetIndexMismatch(index, registeredClientCount, "client");
              allClients[registeredClientCount++] = client;
            }
            if (allClients != null && registeredClientCount < clientCount)
            {
              Array.Clear(allClients, registeredClientCount, clientCount - registeredClientCount);
            }
            clientCount = registeredClientCount;
            int registeredServiceCount = 0;
            for (int i = 0; i < serviceCount; i++)
            {
              IServiceBase service = allServices[i];
              AddResult result = WaitSet.TryAddService(service, out ulong index);
              ThrowIfWaitSetFull(result, "service");
              if (result == AddResult.DISPOSED)
              {
                allServices[i] = null;
                continue;
              }
              ThrowIfWaitSetIndexMismatch(index, registeredServiceCount, "service");
              allServices[registeredServiceCount++] = service;
            }
            if (allServices != null && registeredServiceCount < serviceCount)
            {
              Array.Clear(allServices, registeredServiceCount, serviceCount - registeredServiceCount);
            }
            serviceCount = registeredServiceCount;
            try
            {
              waitSetWaitActive = true;
              success = WaitSet.Wait(TimeSpan.FromSeconds(timeoutSec));
            }
            catch (WaitSetEmptyException)
            {
              return false;
            }
            finally
            {
              waitSetWaitActive = false;
            }
            if (success)
            {
              subscriptionCount = WaitSet.CompactReady(
                allSubscriptions, subscriptionCount, WaitSetEntityKind.Subscription);
              clientCount = WaitSet.CompactReady(
                allClients, clientCount, WaitSetEntityKind.Client);
              serviceCount = WaitSet.CompactReady(
                allServices, serviceCount, WaitSetEntityKind.Service);
            }
          }
        }

        if (directSpinFallbackLogReason != null)
        {
          LogDirectSpinFallback(directSpinFallbackLogReason);
        }

        if (success)
        {
          if (!Ros2cs.Ok())
          {
            return false;
          }

          // Mark callback execution so synchronous client calls can fail fast instead of blocking spin.
          spinCallbackDepth++;
          try
          {
            // Sequential processing. Isolate each entity so one user callback cannot stop the whole batch.
            for (int i = 0; i < subscriptionCount; i++)
            {
              TryTakeMessage(allSubscriptions[i]);
            }
            for (int i = 0; i < clientCount; i++)
            {
              TryTakeMessage(allClients[i]);
            }
            for (int i = 0; i < serviceCount; i++)
            {
              TryTakeMessage(allServices[i]);
            }
          }
          finally
          {
            spinCallbackDepth--;
          }
        }
        return true;
      }
      finally
      {
        ClearSnapshot(allSubscriptions, subscriptionCount);
        ClearSnapshot(allClients, clientCount);
        ClearSnapshot(allServices, serviceCount);
        if (useThreadStaticSnapshot)
        {
          spinSubscriptionSnapshot = allSubscriptions;
          spinClientSnapshot = allClients;
          spinServiceSnapshot = allServices;
        }
        spinInvocationDepth--;
      }
    }

    /// <summary>Bounded fallback used by the Lyrical preview where rcl_wait can crash after repeated context cycling.</summary>
    private static void SleepForSpinTimeout(double timeoutSec)
    {
      if (timeoutSec <= 0)
      {
        return;
      }

      Thread.Sleep(TimeSpan.FromSeconds(timeoutSec));
    }

    /// <summary>Use a bounded direct take loop when explicitly requested or for known preview distro instability.</summary>
    private static bool ResolveDirectSpinFallback(out string reason)
    {
      string configuredFallback = Environment.GetEnvironmentVariable(DirectSpinFallbackEnvVar);
      if (IsTruthy(configuredFallback))
      {
        reason = DirectSpinFallbackEnvVar + "=" + configuredFallback;
        return true;
      }
      if (IsFalsy(configuredFallback))
      {
        reason = null;
        return false;
      }

      bool lyrical = String.Equals(
        Environment.GetEnvironmentVariable("ROS_DISTRO"),
        "lyrical",
        StringComparison.OrdinalIgnoreCase);
      reason = lyrical ? "ROS_DISTRO=lyrical" : null;
      return lyrical;
    }

    /// <summary>Emit the direct spin fallback mode once as informational runtime context.</summary>
    private static void LogDirectSpinFallback(string reason)
    {
      Ros2csLogger.GetInstance().LogInfo(
        reason + " detected; using direct spin fallback without rcl_wait. " +
        "Shutdown remains serialized, but callback delivery is bounded by the spin timeout.");
    }

    private static bool IsTruthy(string value)
    {
      return String.Equals(value, "direct", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(value, "1", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFalsy(string value)
    {
      return String.Equals(value, "waitset", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(value, "false", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(value, "0", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Append entities from a concrete ros2cs node, ignoring foreign/disposed interface instances.</summary>
    private static void AppendNodeEntities(
      INode nodeInterface,
      ref ISubscriptionBase[] allSubscriptions,
      ref int subscriptionCount,
      ref IClientBase[] allClients,
      ref int clientCount,
      ref IServiceBase[] allServices,
      ref int serviceCount)
    {
      Node node = nodeInterface as Node;
      if (node == null)
      {
        return;
      }

      node.AppendEntities(
        ref allSubscriptions,
        ref subscriptionCount,
        ref allClients,
        ref clientCount,
        ref allServices,
        ref serviceCount);
    }

    /// <summary>Clear references held by a completed spin snapshot.</summary>
    private static void ClearSnapshot<T>(T[] snapshot, int count)
      where T : class
    {
      if (snapshot != null && count > 0)
      {
        Array.Clear(snapshot, 0, count);
      }
    }

    /// <summary>Run one subscription callback path without letting user exceptions abort the spin batch.</summary>
    private static void TryTakeMessage(ISubscriptionBase subscription)
    {
      TryTakeSubscriptionMessage(subscription);
    }

    /// <summary>Run one client response path without letting user exceptions abort the spin batch.</summary>
    private static void TryTakeMessage(IClientBase client)
    {
      TryTakeClientMessage(client);
    }

    /// <summary>Run one service callback path without letting user exceptions abort the spin batch.</summary>
    private static void TryTakeMessage(IServiceBase service)
    {
      TryTakeServiceMessage(service);
    }

    private static void TryTakeSubscriptionMessage(ISubscriptionBase subscription)
    {
      try
      {
        subscription.TakeMessage();
      }
      catch (Exception e)
      {
        LogTakeMessageException("subscription", subscription.Topic, e);
      }
    }

    private static void TryTakeClientMessage(IClientBase client)
    {
      try
      {
        client.TakeMessage();
      }
      catch (Exception e)
      {
        LogTakeMessageException("client", client.Topic, e);
      }
    }

    private static void TryTakeServiceMessage(IServiceBase service)
    {
      try
      {
        service.TakeMessage();
      }
      catch (Exception e)
      {
        LogTakeMessageException("service", service.Topic, e);
      }
    }

    private static void LogTakeMessageException(string entityKind, string topic, Exception e)
    {
      Ros2csLogger.GetInstance().LogError(
        "Unhandled exception while processing " + entityKind + " '" + topic + "': " + e);
    }

    /// <summary>Fail explicitly when a resized wait set cannot accept all collected entities.</summary>
    private static void ThrowIfWaitSetFull(AddResult result, string entityType)
    {
      if (result == AddResult.FULL)
      {
        throw new InvalidOperationException("No space for " + entityType + " in WaitSet");
      }
    }

    private static void ThrowIfWaitSetIndexMismatch(ulong index, int expectedIndex, string entityType)
    {
      if (index != (ulong)expectedIndex)
      {
        throw new InvalidOperationException(
          "WaitSet " + entityType + " index " + index + " did not match snapshot index " + expectedIndex);
      }
    }

    /// <summary>Lazy-create the exception collection used by coordinated shutdown.</summary>
    private static void AddException(ref List<Exception> exceptions, Exception exception)
    {
      if (exceptions == null)
      {
        exceptions = new List<Exception>();
      }
      exceptions.Add(exception);
    }
  }
}
