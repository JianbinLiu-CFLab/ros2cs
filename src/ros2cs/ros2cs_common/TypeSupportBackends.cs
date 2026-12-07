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
using System.Collections.Generic;
using System.ComponentModel;

namespace ROS2
{
  /// <summary>
  /// Loads the typesupport backend that the active RMW dispatches to, before the RMW looks it up.
  /// </summary>
  /// <remarks>
  /// rosidl_typesupport_c finds the backend library by bare name through rcutils. On Windows that
  /// search misses a directory that is only registered with ros2cs, and fails once the composed path
  /// is too long. A module already loaded under the same name satisfies a bare-name load, so ros2cs
  /// loads the backend through its exact loader first and keeps it loaded for the process lifetime.
  /// Other platforms keep the generated static-constructor preload.
  /// </remarks>
  [EditorBrowsable(EditorBrowsableState.Never)]
  public static class TypeSupportBackends
  {
    private static readonly object mutex = new object();
    private static readonly Dictionary<string, NativeLibraryHandle> loadedBackends =
      new Dictionary<string, NativeLibraryHandle>();
    private static string rmwImplementation;
    private static DllLoadUtils loader;

    /// <summary>RMW identifier of the initialized context; null before the first Init.</summary>
    internal static string RmwImplementation
    {
      get
      {
        lock (mutex)
        {
          return rmwImplementation;
        }
      }
      set
      {
        lock (mutex)
        {
          rmwImplementation = value;
        }
      }
    }

    /// <summary>Backend library name, without extension, that an RMW dispatches to for a package; null for none.</summary>
    internal static string GetBackendLibraryName(string identifier, string packageName)
    {
      switch (identifier)
      {
        case "rmw_fastrtps_cpp":
        case "rmw_zenoh_cpp":
          return packageName + "__rosidl_typesupport_fastrtps_c";
        default:
          return null;
      }
    }

    /// <summary>Load the backend of a generated package for the active RMW. Called by generated code.</summary>
    /// <exception cref="UnsatisfiedLinkError">The backend the active RMW requires cannot be loaded.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Prepare(string packageName)
    {
      DllLoadUtils windowsLoader;
      string identifier;
      string library;
      lock (mutex)
      {
        if (loader == null)
        {
          loader = DllLoadUtilsFactory.GetDllLoadUtils();
        }
        if (!(loader is DllLoadUtilsWindowsDesktop))
        {
          return;
        }

        windowsLoader = loader;
        identifier = rmwImplementation;
        library = identifier == null ? null : GetBackendLibraryName(identifier, packageName);
        if (library != null && loadedBackends.ContainsKey(library))
        {
          return;
        }
      }

      // The load and its logger callbacks run outside the lock; the loader serializes the native load itself.
      if (library == null)
      {
        Ros2csLogger.GetInstance().LogDebug(() =>
          "No typesupport backend preload for package " + packageName + " with RMW " + (identifier ?? "<unknown>"));
        return;
      }
      NativeLibraryHandle handle = NativeLibraryHandle.LoadLibraryNoSuffix(windowsLoader, library);
      lock (mutex)
      {
        if (!loadedBackends.ContainsKey(library))
        {
          loadedBackends[library] = handle;
          return;
        }
      }
      // Another thread stored the same module first; release this extra reference.
      handle.Dispose();
    }
  }
}
