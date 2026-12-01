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
    /// No irreversible native step ran. ros2cs still owns the native resources and the same
    /// release call may be repeated.
    /// </summary>
    RetryableFailure,

    /// <summary>
    /// An irreversible native release step ran and reported an error. The resources must not be
    /// released again and native memory may have leaked. Later release calls keep reporting this
    /// result instead of <see cref="AlreadyReleased"/>.
    /// </summary>
    TerminalFailure
  }

  /// <summary>Native release calls that tests can fail deterministically.</summary>
  internal enum NativeLifecycleCall
  {
    NodeFini,
    Shutdown,
    ContextFini
  }

  /// <summary>How an injected fault relates to the real native call.</summary>
  internal enum NativeLifecycleFault
  {
    None,

    /// <summary>Report an error without calling native code, like an rcl precondition rejection.</summary>
    FailBeforeNativeCall,

    /// <summary>Call native code, then report an error, like an rcl cleanup step that failed.</summary>
    FailAfterNativeCall
  }

  /// <summary>Test-only fault injection for native release calls. The hook is null in production.</summary>
  internal static class NativeLifecycleFaultInjection
  {
    /// <summary>Receives the call and its owner (a <see cref="Node"/>, or null for the global context).</summary>
    internal static Func<NativeLifecycleCall, object, NativeLifecycleFault> Hook;

    /// <summary>Run a native release call, applying an injected fault when a test installed one.</summary>
    internal static int Invoke(NativeLifecycleCall call, object owner, Func<int> nativeCall)
    {
      Func<NativeLifecycleCall, object, NativeLifecycleFault> hook = Hook;
      NativeLifecycleFault fault = hook == null ? NativeLifecycleFault.None : hook(call, owner);
      if (fault == NativeLifecycleFault.FailBeforeNativeCall)
      {
        return (int)RCLReturnEnum.RCL_RET_ERROR;
      }

      int ret = nativeCall();
      return fault == NativeLifecycleFault.FailAfterNativeCall ? (int)RCLReturnEnum.RCL_RET_ERROR : ret;
    }
  }
}
