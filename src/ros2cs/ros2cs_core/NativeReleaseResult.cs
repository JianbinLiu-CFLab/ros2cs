// Copyright (c) 2026 Jianbin Liu.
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

using System;

namespace ROS2
{
  /// <summary>Outcome of releasing native rcl resources owned by ros2cs.</summary>
  /// <remarks>
  /// A managed disposed flag only means the managed object can no longer be used. It does not
  /// prove that native cleanup succeeded. Callers that must know the native outcome use
  /// <see cref="Node.TryDispose"/>, <see cref="Ros2cs.TryRemoveNode"/> and
  /// <see cref="Ros2cs.TryShutdown"/>.
  /// </remarks>
  public enum NativeReleaseResult
  {
    /// <summary>This call released the native resources without error.</summary>
    Succeeded,

    /// <summary>An earlier call released the native resources without error. This call did nothing.</summary>
    AlreadyReleased,

    /// <summary>
    /// The failed step may be called again: ros2cs still owns the resources it needs for that step
    /// and the same release call resumes it. This describes the failed step only; earlier steps of
    /// the same release may already have run, and their errors stay in the final result.
    /// </summary>
    RetryableFailure,

    /// <summary>
    /// An irreversible native step ran and reported an error, or a step reported an error whose
    /// effect on lower layers cannot be proven reversible. ros2cs never releases those resources
    /// again, and native resources may have leaked. Later release calls keep reporting this result
    /// instead of <see cref="AlreadyReleased"/>.
    /// </summary>
    TerminalFailure
  }

  /// <summary>Native release calls that tests can fail deterministically.</summary>
  internal enum NativeLifecycleCall
  {
    NodeFini,
    Shutdown,
    ContextFini,
    WaitSetInit,

    /// <summary>Managed Init steps after the wait set exists (spin mode, RMW identifier).</summary>
    InitCompletion
  }

  /// <summary>How an injected fault relates to the real native call.</summary>
  internal enum NativeLifecycleFault
  {
    None,

    /// <summary>Report RCL_RET_INVALID_ARGUMENT without calling native code, like an argument check
    /// that rejects the call before any state changes.</summary>
    RejectBeforeNativeCall,

    /// <summary>Report RCL_RET_ERROR without calling native code. rcl state is unchanged, as when a
    /// lower layer fails after changing its own state and a later call returns OK.</summary>
    FailBeforeNativeCall,

    /// <summary>Call native code, then report an error, like an rcl cleanup step that failed.</summary>
    FailAfterNativeCall
  }

  /// <summary>Test-only fault injection for native release calls. The hook is null in production.</summary>
  internal static class NativeLifecycleFaultInjection
  {
    /// <summary>Receives the call and its owner (a <see cref="Node"/>, or null for the global context).</summary>
    internal static Func<NativeLifecycleCall, object, NativeLifecycleFault> Hook;

    /// <summary>Return the injected fault for a native lifecycle call.</summary>
    internal static NativeLifecycleFault Decide(NativeLifecycleCall call, object owner)
    {
      Func<NativeLifecycleCall, object, NativeLifecycleFault> hook = Hook;
      return hook == null ? NativeLifecycleFault.None : hook(call, owner);
    }

    /// <summary>Run a native release call, applying an injected fault when a test installed one.</summary>
    internal static int Invoke(NativeLifecycleCall call, object owner, Func<int> nativeCall)
    {
      NativeLifecycleFault fault = Decide(call, owner);
      if (fault == NativeLifecycleFault.RejectBeforeNativeCall)
      {
        return (int)RCLReturnEnum.RCL_RET_INVALID_ARGUMENT;
      }
      if (fault == NativeLifecycleFault.FailBeforeNativeCall)
      {
        return (int)RCLReturnEnum.RCL_RET_ERROR;
      }

      int ret = nativeCall();
      return fault == NativeLifecycleFault.FailAfterNativeCall ? (int)RCLReturnEnum.RCL_RET_ERROR : ret;
    }
  }
}
