// Modifications Copyright (c) 2026 Jianbin Liu.
//
// Modifications by Jianbin Liu:
// - Added isolated coverage for ros2cs_common primitives.
// - Added Windows native-loader registration and extended-length path coverage.
// - Added NativeLibraryHandle explicit-dispose and finalizer ownership regressions.
// - Added direct-spin fallback log-severity coverage.
// - Added Windows exact-load coverage for same-directory dependencies, module identity and bare-name reuse.
// - Added typesupport backend preload coverage for the RMW map, registered long directories and missing backends.
// - Added loader log-callback lock and module reference-count regressions.
// - Added Linux coverage that the bare-name fallback runs only for absent configured files.
// - Added Windows coverage that the bare-name fallback searches PATH exactly and never the current directory.

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ROS2.Test
{
    [TestFixture]
    public class Ros2csCommonTest
    {
        private static readonly TimeSpan EndpointDiscoveryTimeout = TimeSpan.FromSeconds(5);

        [SetUp]
        public void ResetCommonState()
        {
            Ros2csLogger.LogLevel = LogLevel.DEBUG;
            GlobalVariables.SetLoaderSettings(false, "", "");
        }

        [TearDown]
        public void ClearLoggerCallbacks()
        {
            foreach (LogLevel level in Enum.GetValues(typeof(LogLevel)))
            {
                Ros2csLogger.SetCallback(level, null);
            }
            GlobalVariables.SetLoaderSettings(false, "", "");
        }

        [Test]
        public void LoggerCallbackExceptionDoesNotEscapeLogCall()
        {
            Ros2csLogger.SetCallback(LogLevel.INFO, _ => throw new InvalidOperationException("expected test callback failure"));

            Assert.DoesNotThrow(() => Ros2csLogger.GetInstance().LogInfo("callback failure should be isolated"));
        }

        [Test]
        public void FilteredDebugFactoryIsNotEvaluated()
        {
            Ros2csLogger.LogLevel = LogLevel.INFO;
            bool factoryEvaluated = false;

            Ros2csLogger.GetInstance().LogDebug(() =>
            {
                factoryEvaluated = true;
                return "debug message";
            });

            Assert.That(factoryEvaluated, Is.False);
        }

        [Test]
        public void EnabledDebugFactoryIsEvaluated()
        {
            string callbackMessage = null;
            Ros2csLogger.SetCallback(LogLevel.DEBUG, message => callbackMessage = (string)message);

            Ros2csLogger.GetInstance().LogDebug(() => "debug message");

            Assert.That(callbackMessage, Is.EqualTo("[ROS2CS] debug message"));
        }

        [Test]
        public void DirectSpinFallbackIsReportedOnceAsInformation()
        {
            string previousSpinFallback = Environment.GetEnvironmentVariable("ROS2CS_SPIN_FALLBACK");
            int informationCount = 0;
            int warningCount = 0;
            string informationMessage = null;
            Ros2csLogger.SetCallback(LogLevel.INFO, message =>
            {
                string text = (string)message;
                if (text.Contains("using direct spin fallback without rcl_wait"))
                {
                    informationCount++;
                    informationMessage = text;
                }
            });
            Ros2csLogger.SetCallback(LogLevel.WARNING, _ => warningCount++);

            try
            {
                Environment.SetEnvironmentVariable("ROS2CS_SPIN_FALLBACK", "direct");
                Ros2cs.Init();
                INode node = Ros2cs.CreateNode("direct_spin_fallback_log_test_node");
                node.CreateSubscription<std_msgs.msg.Int32>(
                    "direct_spin_fallback_log_test_topic",
                    _ => { });

                Assert.That(Ros2cs.SpinOnce(node, 0.01), Is.True);
                Assert.That(Ros2cs.SpinOnce(node, 0.01), Is.True);
                Assert.That(informationCount, Is.EqualTo(1));
                Assert.That(warningCount, Is.Zero);
                StringAssert.Contains("using direct spin fallback without rcl_wait", informationMessage);
            }
            finally
            {
                if (Ros2cs.Ok())
                {
                    Ros2cs.Shutdown();
                }
                Environment.SetEnvironmentVariable("ROS2CS_SPIN_FALLBACK", previousSpinFallback);
            }
        }

        [Test]
        public void DirectSpinFallbackLoggerReentryPreservesOuterSnapshot()
        {
            string previousSpinFallback = Environment.GetEnvironmentVariable("ROS2CS_SPIN_FALLBACK");
            int outerCallbackCount = 0;
            int innerCallbackCount = 0;
            int loggerReentryCount = 0;
            INode warmupNode = null;
            INode outerNode = null;
            INode innerNode = null;

            try
            {
                if (Ros2cs.Ok())
                {
                    Ros2cs.Shutdown();
                }

                Environment.SetEnvironmentVariable("ROS2CS_SPIN_FALLBACK", "direct");
                Ros2cs.Init();
                warmupNode = Ros2cs.CreateNode("direct_spin_logger_warmup_node");
                warmupNode.CreateSubscription<std_msgs.msg.Int32>(
                    "direct_spin_logger_warmup_topic",
                    _ => { });
                Ros2cs.SpinOnce(warmupNode, 0.0);
                Ros2cs.Shutdown();

                Environment.SetEnvironmentVariable("ROS2CS_SPIN_FALLBACK", "direct");
                Ros2cs.Init();
                outerNode = Ros2cs.CreateNode("direct_spin_logger_outer_node");
                innerNode = Ros2cs.CreateNode("direct_spin_logger_inner_node");
                using var firstOuterPublisher =
                    outerNode.CreatePublisher<std_msgs.msg.Int32>("direct_spin_logger_outer_topic");
                using var secondOuterPublisher =
                    outerNode.CreatePublisher<std_msgs.msg.Int32>("direct_spin_logger_outer_topic_two");
                using var innerPublisher =
                    innerNode.CreatePublisher<std_msgs.msg.Int32>("direct_spin_logger_inner_topic");

                outerNode.CreateSubscription<std_msgs.msg.Int32>(
                    "direct_spin_logger_outer_topic",
                    _ => Interlocked.Increment(ref outerCallbackCount));
                outerNode.CreateSubscription<std_msgs.msg.Int32>(
                    "direct_spin_logger_outer_topic_two",
                    _ => Interlocked.Increment(ref outerCallbackCount));
                innerNode.CreateSubscription<std_msgs.msg.Int32>(
                    "direct_spin_logger_inner_topic",
                    _ => Interlocked.Increment(ref innerCallbackCount));

                Assert.That(
                    SpinWait.SpinUntil(
                        () => firstOuterPublisher.GetSubscriptionCountForTests() > 0 &&
                              secondOuterPublisher.GetSubscriptionCountForTests() > 0 &&
                              innerPublisher.GetSubscriptionCountForTests() > 0,
                        EndpointDiscoveryTimeout),
                    Is.True,
                    "DDS publishers did not match logger reentry subscriptions");

                using var firstOuterMessage = new std_msgs.msg.Int32();
                using var secondOuterMessage = new std_msgs.msg.Int32();
                using var innerMessage = new std_msgs.msg.Int32();
                firstOuterPublisher.Publish(firstOuterMessage);
                secondOuterPublisher.Publish(secondOuterMessage);
                innerPublisher.Publish(innerMessage);
                Thread.Sleep(TimeSpan.FromMilliseconds(100));

                Ros2csLogger.SetCallback(LogLevel.INFO, message =>
                {
                    string text = (string)message;
                    if (text.Contains("using direct spin fallback without rcl_wait") &&
                        Interlocked.Exchange(ref loggerReentryCount, 1) == 0)
                    {
                        for (int attempt = 0;
                             attempt < 20 && Volatile.Read(ref innerCallbackCount) == 0;
                             attempt++)
                        {
                            Ros2cs.SpinOnce(innerNode, 0.0);
                            Thread.Sleep(5);
                        }
                    }
                });

                bool spinResult = false;
                Assert.DoesNotThrow(() => spinResult = Ros2cs.SpinOnce(outerNode, 0.0));
                Assert.That(spinResult, Is.True);
                for (int attempt = 0;
                     attempt < 20 && Volatile.Read(ref outerCallbackCount) < 2;
                     attempt++)
                {
                    Assert.DoesNotThrow(() => Ros2cs.SpinOnce(outerNode, 0.0));
                    Thread.Sleep(5);
                }
                Assert.That(outerCallbackCount, Is.EqualTo(2));
                Assert.That(innerCallbackCount, Is.EqualTo(1));
                Assert.That(loggerReentryCount, Is.EqualTo(1));
            }
            finally
            {
                if (Ros2cs.Ok())
                {
                    Ros2cs.Shutdown();
                }
                Environment.SetEnvironmentVariable("ROS2CS_SPIN_FALLBACK", previousSpinFallback);
            }
        }

        [Test]
        public void LoaderSettingsCanBeReplacedAtomically()
        {
            GlobalVariables.SetLoaderSettings(true, "libdependency.dylib", "/tmp/ros2cs/");

            Assert.That(GlobalVariables.preloadLibrary, Is.True);
            Assert.That(GlobalVariables.preloadLibraryName, Is.EqualTo("libdependency.dylib"));
            Assert.That(GlobalVariables.absolutePath, Is.EqualTo("/tmp/ros2cs/"));
        }

        [Test]
        public void LoaderSettingsNormalizeNullStrings()
        {
            GlobalVariables.SetLoaderSettings(true, null, null);

            Assert.That(GlobalVariables.preloadLibrary, Is.True);
            Assert.That(GlobalVariables.preloadLibraryName, Is.EqualTo(""));
            Assert.That(GlobalVariables.absolutePath, Is.EqualTo(""));
        }

        [Test]
        public void RegisteredNativeDirectoriesAreDeduplicatedAndResetWithLoaderSettings()
        {
            string customDirectory = GetTestNativeDirectory("custom-plugins");
            string otherDirectory = GetTestNativeDirectory("other-plugins");
            GlobalVariables.RegisterNativeLibraryDirectory(customDirectory);
            GlobalVariables.RegisterNativeLibraryDirectory(customDirectory);
            GlobalVariables.RegisterNativeLibraryDirectory(otherDirectory);

            CollectionAssert.AreEqual(
                new[] { customDirectory, otherDirectory },
                GlobalVariables.GetRegisteredNativeLibraryDirectories());

            GlobalVariables.SetLoaderSettings(false, "", "");

            CollectionAssert.IsEmpty(GlobalVariables.GetRegisteredNativeLibraryDirectories());
        }

        [Test]
        public void RegisteredNativeDirectoriesReturnDefensiveSnapshotCopies()
        {
            string customDirectory = GetTestNativeDirectory("custom-plugins");
            GlobalVariables.RegisterNativeLibraryDirectory(customDirectory);

            string[] firstSnapshot = GlobalVariables.GetRegisteredNativeLibraryDirectories();
            firstSnapshot[0] = GetTestNativeDirectory("tampered");

            CollectionAssert.AreEquivalent(
                new[] { customDirectory },
                GlobalVariables.GetRegisteredNativeLibraryDirectories());
        }

        [Test]
        public void RegisteredNativeDirectoriesRemainDeduplicatedDuringConcurrentRegistration()
        {
            string customDirectory = GetTestNativeDirectory("custom-plugins");
            string otherDirectory = GetTestNativeDirectory("other-plugins");
            var failures = new ConcurrentQueue<Exception>();

            Parallel.For(0, 128, index =>
            {
                try
                {
                    GlobalVariables.RegisterNativeLibraryDirectory(
                        index % 2 == 0
                            ? customDirectory
                            : otherDirectory);
                    string[] snapshot = GlobalVariables.GetRegisteredNativeLibraryDirectories();
                    if (snapshot.Length > 2)
                    {
                        throw new InvalidOperationException("Registered directory snapshot contains duplicates.");
                    }
                }
                catch (Exception exception)
                {
                    failures.Enqueue(exception);
                }
            });

            Assert.That(failures, Is.Empty);
            CollectionAssert.AreEquivalent(
                new[] { customDirectory, otherDirectory },
                GlobalVariables.GetRegisteredNativeLibraryDirectories());
        }

        [Test]
        public void WindowsRegisteredDirectoryUsesAnExtendedLengthCandidatePath()
        {
            RequireWindows();

            string directory = @"C:\long\workspace\Packages\typesupport\Runtime\Ros2ForUnity\Plugins\Windows\x86_64";
            string library = "unity2foxglove_foxrun_interfaces_v1_phase181_state48_d288_ed82_f1_envelope__rosidl_typesupport_c_native.dll";

            string candidate = DllLoadUtilsWindowsDesktop.BuildRegisteredLibraryPath(directory, library);

            Assert.That(candidate, Is.EqualTo(@"\\?\C:\long\workspace\Packages\typesupport\Runtime\Ros2ForUnity\Plugins\Windows\x86_64\" + library));
        }

        [Test]
        public void WindowsRegisteredUncDirectoryUsesAnExtendedLengthCandidatePath()
        {
            RequireWindows();

            string directory = @"\\server\share\Ros2ForUnity\Plugins\Windows\x86_64";
            const string library = "custom_typesupport.dll";

            string candidate = DllLoadUtilsWindowsDesktop.BuildRegisteredLibraryPath(directory, library);

            Assert.That(candidate, Is.EqualTo(@"\\?\UNC\server\share\Ros2ForUnity\Plugins\Windows\x86_64\custom_typesupport.dll"));
        }

        [Test]
        public void WindowsRegisteredDirectoryPreservesAnAlreadyExtendedLengthCandidatePath()
        {
            RequireWindows();

            string directory = @"\\?\C:\long\workspace\Plugins\Windows\x86_64";
            const string library = "custom_typesupport.dll";

            string candidate = DllLoadUtilsWindowsDesktop.BuildRegisteredLibraryPath(directory, library);

            Assert.That(candidate, Is.EqualTo(@"\\?\C:\long\workspace\Plugins\Windows\x86_64\custom_typesupport.dll"));
        }

        [Test]
        public void WindowsSearchCandidateKeepsThePlainPathBelowMaxPath()
        {
            Assert.That(
                DllLoadUtilsWindowsDesktop.ToSearchCandidatePath(@"\\?\C:\ros\bin\rcl.dll"),
                Is.EqualTo(@"C:\ros\bin\rcl.dll"));
            string longPath = @"\\?\C:\" + new string('d', 260) + @"\rcl.dll";
            Assert.That(DllLoadUtilsWindowsDesktop.ToSearchCandidatePath(longPath), Is.EqualTo(longPath));
        }

        [Test]
        public void WindowsBareNameFallbackReusesASystemModuleLoadedUnderItsPlainPath()
        {
            RequireWindows();
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            IntPtr handle = loader.LoadLibraryNoSuffix("kernel32");
            try
            {
                Assert.That(handle, Is.EqualTo(TestNativeMethods.GetModuleHandleW("kernel32.dll")));
            }
            finally
            {
                loader.FreeLibrary(handle);
            }
        }

        [Test]
        public void WindowsDesktopLoaderLoadsTheRegisteredLongPathFixture()
        {
            RequireWindows();

            string fixturePath = PrepareLongPathFixture();
            Assert.That(fixturePath.Length, Is.GreaterThan(260));
            Assert.That(File.Exists(fixturePath), Is.True);

            GlobalVariables.RegisterNativeLibraryDirectory(LongPathNativeFixture.Directory);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = loader.LoadLibraryNoSuffix(LongPathNativeFixture.LibraryStem);
                Assert.That(handle, Is.Not.EqualTo(IntPtr.Zero));
            }
            finally
            {
                loader.FreeLibrary(handle);
            }
        }

        [Test]
        public void WindowsDesktopLoaderDoesNotFallbackAfterExistingRegisteredCandidateFails()
        {
            RequireWindows();

            const string libraryStem = "ros2cs_invalid_registered_native_fixture";
            PrepareLongPathFixture();
            string candidate = DllLoadUtilsWindowsDesktop.BuildRegisteredLibraryPath(
                LongPathNativeFixture.Directory,
                libraryStem + ".dll");
            File.WriteAllText(candidate, "not a native library");

            GlobalVariables.RegisterNativeLibraryDirectory(LongPathNativeFixture.Directory);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();

            NativeLibraryLoadError exception = Assert.Throws<NativeLibraryLoadError>(
                () => loader.LoadLibraryNoSuffix(libraryStem));

            StringAssert.Contains(candidate, exception.Message);
            Assert.That(exception.CandidatePath, Is.EqualTo(candidate));
            Assert.That(exception.Stage, Is.EqualTo(NativeLibraryLoadStage.Load));
            Assert.That(exception.Win32Error, Is.EqualTo(193));
        }

        [Test]
        public void WindowsExactLoadResolvesSameDirectoryDependencyAtShortPath()
        {
            RequireWindows();
            string directory = PrepareDependencyFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "dependency"), true);

            AssertDependentLoadsFromRegisteredDirectory(directory);
        }

        [Test]
        public void WindowsExactLoadResolvesSameDirectoryDependencyAtLongPath()
        {
            RequireWindows();
            string directory = PrepareDependencyFixture(Path.Combine(LongPathNativeFixture.Directory, "dependency"), true);
            Assert.That(Path.Combine(directory, LongPathNativeFixture.DependentFileName).Length, Is.GreaterThan(300));

            AssertDependentLoadsFromRegisteredDirectory(directory);
        }

        [Test]
        public void UnixConfiguredLibraryThatFailsToLoadIsNotReplacedByTheDefaultSearch()
        {
            RequireLinux();
            string directory = CreateTemporaryDirectory("ros2cs_unix_broken_candidate");
            try
            {
                // librcutils.so is reachable through the ROS LD_LIBRARY_PATH; a broken copy in the
                // configured directory must fail with its own error instead of loading that copy.
                File.WriteAllText(Path.Combine(directory, "librcutils.so"), "not an ELF image");
                GlobalVariables.SetLoaderSettings(false, "", directory + Path.DirectorySeparatorChar);
                var loader = (DllLoadUtils)new DllLoadUtilsUnix();

                var error = Assert.Throws<UnsatisfiedLinkError>(() => loader.LoadLibraryNoSuffix("rcutils"));
                Assert.That(error.Message, Does.StartWith(Path.Combine(directory, "librcutils.so")));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void UnixMissingConfiguredLibraryFallsBackToTheDefaultSearch()
        {
            RequireLinux();
            string directory = CreateTemporaryDirectory("ros2cs_unix_missing_candidate");
            try
            {
                GlobalVariables.SetLoaderSettings(false, "", directory + Path.DirectorySeparatorChar);
                var loader = (DllLoadUtils)new DllLoadUtilsUnix();

                IntPtr handle = loader.LoadLibraryNoSuffix("rcutils");
                Assert.That(handle, Is.Not.EqualTo(IntPtr.Zero));
                loader.FreeLibrary(handle);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UnixInvalidConfiguredPathKeepsItsLoadError(bool danglingLink)
        {
            RequireLinux();
            string directory = CreateTemporaryDirectory("ros2cs_unix_invalid_candidate");
            try
            {
                string candidate = Path.Combine(directory, "librcutils.so");
                if (danglingLink)
                {
                    File.CreateSymbolicLink(candidate, Path.Combine(directory, "missing-target.so"));
                }
                else
                {
                    string nonDirectory = Path.Combine(directory, "not-a-directory");
                    File.WriteAllText(nonDirectory, "");
                    candidate = Path.Combine(nonDirectory, "librcutils.so");
                }
                GlobalVariables.SetLoaderSettings(false, "", Path.GetDirectoryName(candidate) + Path.DirectorySeparatorChar);
                var loader = (DllLoadUtils)new DllLoadUtilsUnix();

                var error = Assert.Throws<UnsatisfiedLinkError>(() =>
                {
                    IntPtr handle = loader.LoadLibraryNoSuffix("rcutils");
                    loader.FreeLibrary(handle);
                });
                Assert.That(error.Message, Does.StartWith(candidate));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void WindowsAbsolutePathCandidateResolvesSameDirectoryDependencyAtLongPath()
        {
            RequireWindows();
            string directory = PrepareDependencyFixture(Path.Combine(LongPathNativeFixture.Directory, "absolute"), true);

            GlobalVariables.SetLoaderSettings(false, "", directory + Path.DirectorySeparatorChar);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            IntPtr handle = loader.LoadLibraryNoSuffix(LongPathNativeFixture.DependentStem);
            try
            {
                AssertModulePath(handle, Path.Combine(directory, LongPathNativeFixture.DependentFileName));
            }
            finally
            {
                loader.FreeLibrary(handle);
            }
        }

        [Test]
        public void WindowsBareNameLoadReturnsTheModuleLoadedFromARegisteredDirectory()
        {
            RequireWindows();
            string directory = PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.Directory, "bare-name"), "ros2cs_bare_name_fixture.dll");

            GlobalVariables.RegisterNativeLibraryDirectory(directory);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            IntPtr exact = loader.LoadLibraryNoSuffix("ros2cs_bare_name_fixture");
            IntPtr byName = TestNativeMethods.LoadLibraryW("ros2cs_bare_name_fixture.dll");
            try
            {
                Assert.That(byName, Is.EqualTo(exact));
            }
            finally
            {
                TestNativeMethods.FreeLibrary(byName);
                loader.FreeLibrary(exact);
            }
        }

        [Test]
        public void WindowsSearchDirectoriesKeepOnlyFullyQualifiedPathEntries()
        {
            RequireWindows();
            string[] directories = DllLoadUtilsWindowsDesktop.GetSearchDirectories(
                @"C:\app",
                @"C:\Windows\System32",
                @"C:\ros\bin;;.;bin;\rooted;C:relative; ""C:\quoted dir"" ;\\server\share\bin;C:/forward/bin");

            CollectionAssert.AreEqual(
                new[] { @"C:\app", @"C:\Windows\System32", @"C:\ros\bin", @"C:\quoted dir", @"\\server\share\bin", @"C:\forward\bin" },
                directories);
        }

        [Test]
        public void WindowsSearchDirectoriesToleratesAMissingPathVariable()
        {
            RequireWindows();
            CollectionAssert.AreEqual(
                new[] { @"C:\app", @"C:\Windows\System32" },
                DllLoadUtilsWindowsDesktop.GetSearchDirectories(@"C:\app", @"C:\Windows\System32", null));
        }

        [Test]
        public void WindowsBareNameFallbackLoadsFromALongPathDirectoryWithItsDependency()
        {
            RequireWindows();
            string directory = PrepareDependencyFixture(Path.Combine(LongPathNativeFixture.Directory, "path-search"), true);
            Assert.That(directory.Length, Is.GreaterThan(260));
            string previousPath = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", directory + ";" + previousPath);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            try
            {
                IntPtr handle = loader.LoadLibraryNoSuffix(LongPathNativeFixture.DependentStem);
                try
                {
                    AssertModulePath(handle, Path.Combine(directory, LongPathNativeFixture.DependentFileName));
                    var value = Marshal.GetDelegateForFunctionPointer<FixtureValue>(
                        loader.GetProcAddress(handle, "ros2cs_long_path_native_dependent_value"));
                    Assert.That(value(), Is.EqualTo(42));
                }
                finally
                {
                    loader.FreeLibrary(handle);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", previousPath);
            }
        }

        // R2FU overlay builds prepend the plugin directory to PATH and rely on it to provide imports of ROS libraries.
        [Test]
        public void WindowsBareNameFallbackResolvesImportsInPathOrder()
        {
            RequireWindows();
            Assume.That(TestNativeMethods.GetModuleHandleW(LongPathNativeFixture.DependencyFileName), Is.EqualTo(IntPtr.Zero));
            string library = PrepareDependencyFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "import-order-library"), true);
            string dependency = Path.Combine(LongPathNativeFixture.ShortDirectory, "import-order-dependency");
            Directory.CreateDirectory(dependency);
            File.Copy(
                Path.Combine(LongPathNativeFixture.SourceDirectory, LongPathNativeFixture.DependencyFileName),
                Path.Combine(dependency, LongPathNativeFixture.DependencyFileName),
                true);
            string previousPath = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", dependency + ";" + library + ";" + previousPath);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            try
            {
                IntPtr handle = loader.LoadLibraryNoSuffix(LongPathNativeFixture.DependentStem);
                try
                {
                    AssertModulePath(handle, Path.Combine(library, LongPathNativeFixture.DependentFileName));
                    AssertModulePath(
                        TestNativeMethods.GetModuleHandleW(LongPathNativeFixture.DependencyFileName),
                        Path.Combine(dependency, LongPathNativeFixture.DependencyFileName));
                }
                finally
                {
                    loader.FreeLibrary(handle);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", previousPath);
            }
        }

        [Test]
        public void WindowsBareNameFallbackReportsSkippedSearchCandidates()
        {
            RequireWindows();
            const string stem = "ros2cs_missing_search_fixture";
            string unusable = Path.Combine(LongPathNativeFixture.ShortDirectory, "search-candidate-directory");
            Directory.CreateDirectory(Path.Combine(unusable, stem + ".dll"));
            string previousPath = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", unusable + ";" + previousPath);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            try
            {
                var error = Assert.Throws<UnsatisfiedLinkError>(() => loader.LoadLibraryNoSuffix(stem));
                Assert.That(error, Is.Not.InstanceOf<NativeLibraryLoadError>());
                Assert.That(error.Message, Does.Contain("skipped candidates: " + Path.Combine(unusable, stem + ".dll") + " (the candidate is a directory)"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", previousPath);
            }
        }

        [Test]
        public void WindowsBareNameFallbackLoadsAnExactCandidateFromPath()
        {
            RequireWindows();
            const string stem = "ros2cs_path_search_fixture";
            string directory = PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "path-search"), stem + ".dll");
            string previousPath = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", "relative-entry;" + directory + ";" + previousPath);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            try
            {
                IntPtr handle = loader.LoadLibraryNoSuffix(stem);
                try
                {
                    AssertModulePath(handle, Path.Combine(directory, stem + ".dll"));
                }
                finally
                {
                    loader.FreeLibrary(handle);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", previousPath);
            }
        }

        [Test]
        public void WindowsBareNameFallbackNeverLoadsFromTheCurrentDirectory()
        {
            RequireWindows();
            const string fileName = "ros2cs_current_directory_fixture.dll";
            string directory = PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "current-directory"), fileName);
            Assert.That(TestNativeMethods.GetModuleHandleW(fileName), Is.EqualTo(IntPtr.Zero));
            string previousDirectory = Environment.CurrentDirectory;
            Environment.CurrentDirectory = directory;
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            try
            {
                var error = Assert.Throws<UnsatisfiedLinkError>(
                    () => loader.LoadLibraryNoSuffix("ros2cs_current_directory_fixture"));
                Assert.That(error, Is.Not.InstanceOf<NativeLibraryLoadError>());
                Assert.That(TestNativeMethods.GetModuleHandleW(fileName), Is.EqualTo(IntPtr.Zero));

                // The plain Windows search order would have accepted the planted copy.
                IntPtr planted = TestNativeMethods.LoadLibraryW(fileName);
                Assert.That(planted, Is.Not.EqualTo(IntPtr.Zero));
                TestNativeMethods.FreeLibrary(planted);
            }
            finally
            {
                Environment.CurrentDirectory = previousDirectory;
            }
        }

        [Test]
        public void WindowsExactLoadRejectsASameNameModuleFromAnotherDirectory()
        {
            RequireWindows();
            const string fileName = "ros2cs_identity_fixture.dll";
            string first = PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "identity-a"), fileName);
            string second = PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "identity-b"), fileName);

            GlobalVariables.RegisterNativeLibraryDirectory(first);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            IntPtr handle = loader.LoadLibraryNoSuffix("ros2cs_identity_fixture");
            try
            {
                GlobalVariables.SetLoaderSettings(false, "", "");
                GlobalVariables.RegisterNativeLibraryDirectory(second);

                NativeLibraryLoadError exception = Assert.Throws<NativeLibraryLoadError>(
                    () => loader.LoadLibraryNoSuffix("ros2cs_identity_fixture"));

                Assert.That(exception.Stage, Is.EqualTo(NativeLibraryLoadStage.Identity));

                StringAssert.Contains(Path.Combine(first, fileName), exception.Message);
                StringAssert.Contains(Path.Combine(second, fileName), exception.Message);
            }
            finally
            {
                loader.FreeLibrary(handle);
            }
        }

        [Test]
        public void WindowsExactLoadReportsMissingDependencyWithoutFallback()
        {
            RequireWindows();
            string directory = PrepareDependencyFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "missing-dependency"), false);
            string candidate = Path.Combine(directory, LongPathNativeFixture.DependentFileName);
            Assert.That(TestNativeMethods.GetModuleHandleW(LongPathNativeFixture.DependencyFileName), Is.EqualTo(IntPtr.Zero));

            GlobalVariables.RegisterNativeLibraryDirectory(directory);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();

            NativeLibraryLoadError exception = Assert.Throws<NativeLibraryLoadError>(
                () => loader.LoadLibraryNoSuffix(LongPathNativeFixture.DependentStem));

            StringAssert.Contains(candidate, exception.Message);
            Assert.That(exception.Stage, Is.EqualTo(NativeLibraryLoadStage.Load));
            Assert.That(exception.Win32Error, Is.EqualTo(126));
        }

        [Test]
        public void WindowsConcurrentExactLoadsOfOneFileReturnOneModule()
        {
            RequireWindows();
            string directory = PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.Directory, "concurrent-same"), "ros2cs_concurrent_fixture.dll");
            GlobalVariables.RegisterNativeLibraryDirectory(directory);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            var handles = new ConcurrentBag<IntPtr>();

            using (var barrier = new Barrier(8))
            {
                Task[] tasks = new Task[8];
                for (int i = 0; i < tasks.Length; i++)
                {
                    tasks[i] = Task.Run(() =>
                    {
                        barrier.SignalAndWait();
                        handles.Add(loader.LoadLibraryNoSuffix("ros2cs_concurrent_fixture"));
                    });
                }
                Task.WaitAll(tasks);
            }

            try
            {
                Assert.That(handles, Has.Count.EqualTo(8));
                Assert.That(handles.Distinct().Count(), Is.EqualTo(1));
            }
            finally
            {
                foreach (IntPtr handle in handles)
                {
                    loader.FreeLibrary(handle);
                }
            }
        }

        [Test]
        public void WindowsProbeTreatsOnlyFileAndPathNotFoundAsMissing()
        {
            Assert.That(DllLoadUtilsWindowsDesktop.IsMissingCandidateError(2), Is.True);
            Assert.That(DllLoadUtilsWindowsDesktop.IsMissingCandidateError(3), Is.True);
            Assert.That(DllLoadUtilsWindowsDesktop.IsMissingCandidateError(5), Is.False);
            Assert.That(DllLoadUtilsWindowsDesktop.IsMissingCandidateError(123), Is.False);
            Assert.That(DllLoadUtilsWindowsDesktop.IsMissingCandidateError(206), Is.False);
        }

        [Test]
        public void WindowsModulePathComparisonIgnoresExtendedPrefixSeparatorsAndCase()
        {
            Assert.That(DllLoadUtilsWindowsDesktop.IsSameModulePath(@"\\?\C:\A\b.dll", @"c:/a/B.DLL"), Is.True);
            Assert.That(DllLoadUtilsWindowsDesktop.IsSameModulePath(@"\\?\UNC\server\share\b.dll", @"\\server\share\b.dll"), Is.True);
            Assert.That(DllLoadUtilsWindowsDesktop.IsSameModulePath(@"C:\A\b.dll", @"C:\B\b.dll"), Is.False);
        }

        [Test]
        public void WindowsExactLoadRejectsARegisteredCandidateThatIsADirectory()
        {
            RequireWindows();
            string directory = Path.Combine(LongPathNativeFixture.ShortDirectory, "directory-candidate");
            Directory.CreateDirectory(Path.Combine(directory, "ros2cs_directory_candidate.dll"));

            GlobalVariables.RegisterNativeLibraryDirectory(directory);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();

            NativeLibraryLoadError exception = Assert.Throws<NativeLibraryLoadError>(
                () => loader.LoadLibraryNoSuffix("ros2cs_directory_candidate"));

            Assert.That(exception.Stage, Is.EqualTo(NativeLibraryLoadStage.Probe));
        }

        [Test]
        public void TypeSupportBackendMapFollowsTheRmwDispatch()
        {
            Assert.That(TypeSupportBackends.GetBackendLibraryName("rmw_fastrtps_cpp", "pkg"), Is.EqualTo("pkg__rosidl_typesupport_fastrtps_c"));
            Assert.That(TypeSupportBackends.GetBackendLibraryName("rmw_zenoh_cpp", "pkg"), Is.EqualTo("pkg__rosidl_typesupport_fastrtps_c"));
            Assert.That(TypeSupportBackends.GetBackendLibraryName("rmw_fastrtps_dynamic_cpp", "pkg"), Is.Null);
            Assert.That(TypeSupportBackends.GetBackendLibraryName("rmw_cyclonedds_cpp", "pkg"), Is.Null);
            Assert.That(TypeSupportBackends.GetBackendLibraryName("rmw_unknown", "pkg"), Is.Null);
        }

        [Test]
        public void WindowsTypeSupportPrepareLetsABareNameLoadFindABackendInARegisteredLongDirectory()
        {
            RequireWindows();
            const string package = "ros2cs_w2_backend_fixture";
            const string fileName = package + "__rosidl_typesupport_fastrtps_c.dll";
            string directory = PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.Directory, "backend"), fileName);
            Assert.That(Path.Combine(directory, fileName).Length, Is.GreaterThan(300));
            Assert.That(TestNativeMethods.GetModuleHandleW(fileName), Is.EqualTo(IntPtr.Zero));
            GlobalVariables.RegisterNativeLibraryDirectory(directory);

            WithRmwImplementation("rmw_fastrtps_cpp", () => TypeSupportBackends.Prepare(package));

            IntPtr byName = TestNativeMethods.LoadLibraryW(fileName);
            try
            {
                Assert.That(byName, Is.Not.EqualTo(IntPtr.Zero));
                AssertModulePath(byName, Path.Combine(directory, fileName));
            }
            finally
            {
                TestNativeMethods.FreeLibrary(byName);
            }
        }

        [Test]
        public void WindowsTypeSupportPrepareLoadsNothingForAnRmwWithoutBackend()
        {
            RequireWindows();
            const string package = "ros2cs_w2_cyclone_fixture";
            const string fileName = package + "__rosidl_typesupport_fastrtps_c.dll";
            GlobalVariables.RegisterNativeLibraryDirectory(
                PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "cyclone"), fileName));

            WithRmwImplementation("rmw_cyclonedds_cpp", () => TypeSupportBackends.Prepare(package));

            Assert.That(TestNativeMethods.GetModuleHandleW(fileName), Is.EqualTo(IntPtr.Zero));
        }

        [Test]
        public void WindowsTypeSupportPrepareThrowsWhenTheRequiredBackendIsMissing()
        {
            RequireWindows();
            WithRmwImplementation("rmw_zenoh_cpp", () =>
            {
                UnsatisfiedLinkError exception = Assert.Throws<UnsatisfiedLinkError>(
                    () => TypeSupportBackends.Prepare("ros2cs_w2_missing_fixture"));
                StringAssert.Contains("ros2cs_w2_missing_fixture__rosidl_typesupport_fastrtps_c.dll", exception.Message);
                Assert.Throws<UnsatisfiedLinkError>(() => TypeSupportBackends.Prepare("ros2cs_w2_missing_fixture"));
            });
        }

        [Test]
        public void WindowsLoaderLogCallbacksRunOutsideTheLoaderAndBackendLocks()
        {
            RequireWindows();
            const string package = "ros2cs_w2_reentry_fixture";
            GlobalVariables.RegisterNativeLibraryDirectory(PrepareRenamedFixture(
                Path.Combine(LongPathNativeFixture.ShortDirectory, "reentry"),
                package + "__rosidl_typesupport_fastrtps_c.dll"));
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            int callbacks = 0;
            bool otherThreadFinished = false;
            Ros2csLogger.SetCallback(LogLevel.DEBUG, message =>
            {
                if (!((string)message).Contains("Loading library: ") || Interlocked.Increment(ref callbacks) != 1)
                {
                    return;
                }
                // Another thread takes the backend lock and the loader lock; it must not wait for this callback.
                Task other = Task.Run(() =>
                {
                    _ = TypeSupportBackends.RmwImplementation;
                    loader.FreeLibrary(loader.LoadLibraryNoSuffix("kernel32"));
                });
                otherThreadFinished = other.Wait(TimeSpan.FromSeconds(10));
            });

            WithRmwImplementation("rmw_fastrtps_cpp", () => TypeSupportBackends.Prepare(package));

            Assert.That(callbacks, Is.GreaterThanOrEqualTo(1));
            Assert.That(otherThreadFinished, Is.True, "a loader log callback ran while a loader lock was held");
        }

        [Test]
        public void WindowsExactLoadKeepsModuleReferenceCountsPaired()
        {
            RequireWindows();
            const string fileName = "ros2cs_refcount_fixture.dll";
            GlobalVariables.RegisterNativeLibraryDirectory(
                PrepareRenamedFixture(Path.Combine(LongPathNativeFixture.ShortDirectory, "refcount"), fileName));
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();

            IntPtr first = loader.LoadLibraryNoSuffix("ros2cs_refcount_fixture");
            IntPtr second = loader.LoadLibraryNoSuffix("ros2cs_refcount_fixture");
            Assert.That(second, Is.EqualTo(first));
            loader.FreeLibrary(first);
            loader.FreeLibrary(second);

            Assert.That(TestNativeMethods.GetModuleHandleW(fileName), Is.EqualTo(IntPtr.Zero),
                "the identity check must release the module reference it takes");
        }

        /// <summary>Ensures the finalizer does not invoke a native loader unload.</summary>
        [Test]
        public void NativeLibraryHandleFinalizerNeverInvokesNativeUnload()
        {
            var loader = new RecordingDllLoadUtils();
            WeakReference handleReference = CreateUnreleasedNativeLibraryHandle(loader);

            for (int attempt = 0; handleReference.IsAlive && attempt < 3; attempt++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            Assert.That(handleReference.IsAlive, Is.False);
            Assert.That(loader.FreeLibraryCalls, Is.EqualTo(0));
            GC.KeepAlive(loader);
        }

        /// <summary>Ensures repeated explicit disposal unloads through the loader exactly once.</summary>
        [Test]
        public void NativeLibraryHandleExplicitDisposeInvokesNativeUnloadExactlyOnce()
        {
            var loader = new RecordingDllLoadUtils();
            var handle = NativeLibraryHandle.FromHandle(loader, new IntPtr(1));

            handle.Dispose();
            handle.Dispose();

            Assert.That(loader.FreeLibraryCalls, Is.EqualTo(1));
        }

        [Test]
        public void BenchmarkDisposeIsIdempotent()
        {
            // Simulates repeated cleanup paths around tight benchmark scopes and process shutdown.
            var benchmark = new Benchmark("common-test");

            benchmark.Dispose();
            benchmark.Dispose();

            Assert.That(benchmark.IsDisposed, Is.True);
        }

        [Test]
        public void UnsatisfiedLinkErrorIsCaughtByBaseException()
        {
            var exception = new UnsatisfiedLinkError("missing native library");

            Assert.That(exception, Is.InstanceOf<UnsatisfiedLinkException>());
            Assert.That(exception.Message, Is.EqualTo("missing native library"));
        }

        /// <summary>Creates an unreleased handle without leaving a JIT-visible strong reference.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CreateUnreleasedNativeLibraryHandle(RecordingDllLoadUtils loader)
        {
            return new WeakReference(NativeLibraryHandle.FromHandle(loader, new IntPtr(1)));
        }

        /// <summary>Fake loader that records only the unload calls relevant to ownership tests.</summary>
        private sealed class RecordingDllLoadUtils : DllLoadUtils
        {
            public int FreeLibraryCalls { get; private set; }

            public IntPtr LoadLibrary(string fileName) => new IntPtr(1);

            public IntPtr LoadLibraryNoSuffix(string fileName) => new IntPtr(1);

            public void FreeLibrary(IntPtr handle)
            {
                FreeLibraryCalls++;
            }

            public IntPtr GetProcAddress(IntPtr dllHandle, string name) => IntPtr.Zero;
        }

        private static void RequireWindows()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                Assert.Ignore("Windows-only native loader coverage.");
            }
        }

        private static void RequireLinux()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                Assert.Ignore("Linux-only native loader coverage.");
            }
        }

        private static string CreateTemporaryDirectory(string prefix)
        {
            string directory = Path.Combine(Path.GetTempPath(), prefix + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }

        private static void WithRmwImplementation(string identifier, Action action)
        {
            string previous = TypeSupportBackends.RmwImplementation;
            TypeSupportBackends.RmwImplementation = identifier;
            try
            {
                action();
            }
            finally
            {
                TypeSupportBackends.RmwImplementation = previous;
            }
        }

        private static string GetTestNativeDirectory(string name)
        {
            return Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ros2cs-native-directory-tests", name));
        }

        private static string PrepareDependencyFixture(string directory, bool includeDependency)
        {
            Directory.CreateDirectory(directory);
            File.Copy(
                Path.Combine(LongPathNativeFixture.SourceDirectory, LongPathNativeFixture.DependentFileName),
                Path.Combine(directory, LongPathNativeFixture.DependentFileName),
                true);
            string dependency = Path.Combine(directory, LongPathNativeFixture.DependencyFileName);
            if (includeDependency)
            {
                File.Copy(Path.Combine(LongPathNativeFixture.SourceDirectory, LongPathNativeFixture.DependencyFileName), dependency, true);
            }
            else if (File.Exists(dependency))
            {
                File.Delete(dependency);
            }
            return directory;
        }

        private static string PrepareRenamedFixture(string directory, string fileName)
        {
            Directory.CreateDirectory(directory);
            File.Copy(
                Path.Combine(LongPathNativeFixture.SourceDirectory, LongPathNativeFixture.LibraryFileName),
                Path.Combine(directory, fileName),
                true);
            return directory;
        }

        private static void AssertDependentLoadsFromRegisteredDirectory(string directory)
        {
            GlobalVariables.RegisterNativeLibraryDirectory(directory);
            var loader = (DllLoadUtils)new DllLoadUtilsWindowsDesktop();
            IntPtr handle = loader.LoadLibraryNoSuffix(LongPathNativeFixture.DependentStem);
            try
            {
                AssertModulePath(handle, Path.Combine(directory, LongPathNativeFixture.DependentFileName));
                var value = Marshal.GetDelegateForFunctionPointer<FixtureValue>(
                    loader.GetProcAddress(handle, "ros2cs_long_path_native_dependent_value"));
                Assert.That(value(), Is.EqualTo(42));
            }
            finally
            {
                loader.FreeLibrary(handle);
            }
        }

        private static void AssertModulePath(IntPtr handle, string expectedPath)
        {
            var buffer = new char[32768];
            uint length = TestNativeMethods.GetModuleFileNameW(handle, buffer, (uint)buffer.Length);
            Assert.That(length, Is.GreaterThan(0u));
            string actual = new string(buffer, 0, (int)length);
            if (actual.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                actual = actual.Substring(4);
            }
            Assert.That(actual, Is.EqualTo(expectedPath).IgnoreCase);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int FixtureValue();

        private static class TestNativeMethods
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
            internal static extern IntPtr LoadLibraryW(string fileName);

            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
            internal static extern bool FreeLibrary(IntPtr handle);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
            internal static extern IntPtr GetModuleHandleW(string moduleName);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
            internal static extern uint GetModuleFileNameW(IntPtr module, [Out] char[] fileName, uint size);
        }

        private static string PrepareLongPathFixture()
        {
            string sourcePath = Path.Combine(
                LongPathNativeFixture.SourceDirectory,
                LongPathNativeFixture.LibraryFileName);
            Assert.That(File.Exists(sourcePath), Is.True);

            // MSVC cannot link directly to a >MAX_PATH output path, so only the test fixture
            // is copied into the isolated build tree. Product packaging never uses this path.
            Directory.CreateDirectory(LongPathNativeFixture.ExtendedDirectory);
            string fixturePath = Path.Combine(
                LongPathNativeFixture.ExtendedDirectory,
                LongPathNativeFixture.LibraryFileName);
            File.Copy(sourcePath, fixturePath, true);
            return fixturePath;
        }
    }
}
