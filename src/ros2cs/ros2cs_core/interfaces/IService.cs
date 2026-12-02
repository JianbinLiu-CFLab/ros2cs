// Copyright 2019-2021 Robotec.ai
// Modifications Copyright (c) 2026 Jianbin Liu.
//
// Modifications by Jianbin Liu:
// - Audited service interface contracts after callback/error-path hardening.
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
  /// <summary> Non-generic base interface for all services </summary>
  /// <seealso cref="INode.CreateService"/>
  public interface IServiceBase : IExtendedDisposable
  {
    /// <summary>
    /// Tries to get a request message from rcl/rmw layers
    /// </summary>
    /// <remarks>
    /// Invokes the callback if a request is successfully taken. The request wrapper passed to the
    /// callback is owned by ros2cs and is disposed after the response path finishes. Return a fresh
    /// response for each request. Ros2cs disposes the response after it is copied into native
    /// memory, unless it is the same object as the request wrapper, which is already disposed once
    /// as the request. If the callback throws, or the returned response is null or cannot be written
    /// to native memory (for example a null string field), ros2cs logs the error and sends a new
    /// default response so matching clients do not remain pending indefinitely.
    /// Implementations must check disposed state and <see cref="Ros2cs.Ok"/> under their own mutex
    /// before any native take call because shutdown can invalidate a spin snapshot before callbacks run.
    /// </remarks>
    // Internal spin entry point; kept on the public interface for compatibility.
    void TakeMessage();

    /// <summary>
    /// topic name which was used when calling <see cref="INode.CreateService"/>
    /// </summary>
    string Topic {get;}

    // Internal wait-set handle; kept on the public interface for compatibility.
    rcl_service_t Handle {get;}

    /// <summary> service mutex for internal use </summary>
    object Mutex { get; }
  }

  /// <summary> Generic base interface for all services </summary>
  /// <typeparam name="I">Message Type to be received</typeparam>
  /// <typeparam name="O">Message Type to be send</typeparam>
  /// <seealso cref="INode.CreateService"/>
  /// <remarks>The generic parameters record the managed request and response message types.</remarks>
  public interface IService<I, O>: IServiceBase
    where I: Message
    where O: Message
  {
  }
}
