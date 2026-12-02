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
// - Added disposed client availability coverage.
// - Added synchronous call reentry guard coverage.
// - Added explicit service QoS client-call coverage.
// - Added non-ASCII string client/service round-trip coverage.
// - Added coverage that a response unmarshal failure faults the pending call.
// - Added coverage that an unwritable service response still completes the client call.
// - Added coverage that service response write failures are logged outside the service mutex.

using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using example_interfaces.srv;
using ROS2.Internal;

namespace ROS2.Test
{
    [TestFixture]
    public class ClientTest
    {
        private static readonly string SERVICE_NAME = "test_service";
        private static readonly TimeSpan SpinTimeout = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan ServiceDisappearanceTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan ReentrantCallTimeout = TimeSpan.FromMilliseconds(100);
        private const int ConcurrentRequestCount = 10;

        private INode Node;

        private IClient<AddTwoInts_Request, AddTwoInts_Response> Client;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            Ros2cs.Init();
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            if (Ros2cs.Ok())
            {
                Ros2cs.Shutdown();
            }
        }

        [SetUp]
        public void SetUp()
        {
            Node = Ros2cs.CreateNode("service_test_node");
            Client = Node.CreateClient<AddTwoInts_Request, AddTwoInts_Response>(SERVICE_NAME);
        }

        [TearDown]
        public void TearDown()
        {
            if (!Node.IsDisposed)
            {
                Node.Dispose();
            }
        }

        private AddTwoInts_Request CreateRequest(int a, int b)
        {
            var msg = new AddTwoInts_Request();
            msg.A = a;
            msg.B = b;
            return msg;
        }

        private AddTwoInts_Response HandleRequest(AddTwoInts_Request msg)
        {
            var response = new AddTwoInts_Response();
            response.Sum = msg.A + msg.B;
            return response;
        }

        private void SpinUntil(Func<bool> condition, string timeoutMessage)
        {
            SpinUntil(condition, timeoutMessage, SpinTimeout);
        }

        private void SpinUntil(Func<bool> condition, string timeoutMessage, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (!condition())
            {
                if (DateTime.UtcNow >= deadline)
                {
                    Assert.Fail(timeoutMessage);
                }
                Ros2cs.SpinOnce(Node, 0.1);
            }
        }

        [Test]
        public void ClientCall()
        {
            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );

            bool spinDone = false;
            Task spinTask = Task.Run(() =>
            {
                while (!Volatile.Read(ref spinDone))
                {
                    Ros2cs.SpinOnce(Node, 0.1);
                }
            });

            try
            {
                using AddTwoInts_Response response = Client.Call(CreateRequest(8, 13), SpinTimeout);
                Assert.That(response.Sum, Is.EqualTo(21));
            }
            finally
            {
                Volatile.Write(ref spinDone, true);
                Assert.That(spinTask.Wait(TimeSpan.FromSeconds(1)), Is.True);
            }
        }

        [Test]
        public void ClientServiceRoundTripPreservesNonAsciiStrings()
        {
            const string serviceName = "utf8_string_service";
            using var service = Node.CreateService<test_msgs.srv.BasicTypes_Request, test_msgs.srv.BasicTypes_Response>(
                serviceName,
                request =>
                {
                    var response = new test_msgs.srv.BasicTypes_Response();
                    response.String_value = request.String_value;
                    return response;
                });
            using var client = Node.CreateClient<test_msgs.srv.BasicTypes_Request, test_msgs.srv.BasicTypes_Response>(
                serviceName);
            using var request = new test_msgs.srv.BasicTypes_Request();
            request.String_value = MessagesTest.NonAsciiText;

            Task<test_msgs.srv.BasicTypes_Response> responseTask = client.CallAsync(request);
            SpinUntil(() => responseTask.IsCompleted, "Timed out waiting for the string service response.");
            using test_msgs.srv.BasicTypes_Response result = responseTask.Result;

            Assert.That(result.String_value, Is.EqualTo(MessagesTest.NonAsciiText));
        }

        [Test]
        public void ClientServiceRoundTripWithInvalidResponseStringCompletesWithDefaultResponse()
        {
            const string serviceName = "invalid_string_response_service";
            bool returnNullResponse = false;
            using var service = Node.CreateService<test_msgs.srv.BasicTypes_Request, test_msgs.srv.BasicTypes_Response>(
                serviceName,
                request =>
                {
                    if (returnNullResponse)
                    {
                        return null;
                    }
                    var response = new test_msgs.srv.BasicTypes_Response();
                    response.Int32_value = 7;
                    response.String_value = null;
                    return response;
                });
            using var client = Node.CreateClient<test_msgs.srv.BasicTypes_Request, test_msgs.srv.BasicTypes_Response>(
                serviceName);

            foreach (bool nullResponse in new[] { false, true })
            {
                returnNullResponse = nullResponse;
                using var request = new test_msgs.srv.BasicTypes_Request();
                Task<test_msgs.srv.BasicTypes_Response> responseTask = client.CallAsync(request);
                SpinUntil(() => responseTask.IsCompleted, "The client did not receive a response to an unwritable one.");
                Assert.That(responseTask.IsFaulted, Is.False, responseTask.Exception?.ToString());
                using test_msgs.srv.BasicTypes_Response result = responseTask.Result;

                Assert.That(result.String_value, Is.EqualTo(""), "a default response is sent instead");
                Assert.That(result.Int32_value, Is.Zero);
            }
        }

        [Test]
        public void ServiceResponseWriteFailureLogsOutsideServiceMutex()
        {
            const string serviceName = "unwritable_response_logging_service";
            using var service = Node.CreateService<test_msgs.srv.BasicTypes_Request, test_msgs.srv.BasicTypes_Response>(
                serviceName,
                request => new test_msgs.srv.BasicTypes_Response { String_value = null });
            using var client = Node.CreateClient<test_msgs.srv.BasicTypes_Request, test_msgs.srv.BasicTypes_Response>(
                serviceName);
            LogLevel previousLevel = Ros2csLogger.LogLevel;
            int errorLogs = 0;
            bool loggedUnderServiceMutex = false;
            try
            {
                Ros2csLogger.LogLevel = LogLevel.ERROR;
                Ros2csLogger.SetCallback(LogLevel.ERROR, _ =>
                {
                    errorLogs++;
                    loggedUnderServiceMutex |= Monitor.IsEntered(service.Mutex);
                });

                using var request = new test_msgs.srv.BasicTypes_Request();
                Task<test_msgs.srv.BasicTypes_Response> responseTask = client.CallAsync(request);
                SpinUntil(() => responseTask.IsCompleted, "The client did not receive a response to an unwritable one.");
                Assert.That(responseTask.IsFaulted, Is.False, responseTask.Exception?.ToString());
                responseTask.Result.Dispose();
            }
            finally
            {
                Ros2csLogger.SetCallback(LogLevel.ERROR, null);
                Ros2csLogger.LogLevel = previousLevel;
            }

            Assert.That(errorLogs, Is.EqualTo(1), "the write failure is logged once");
            Assert.That(loggedUnderServiceMutex, Is.False, "logger callbacks run after the service mutex is released");
        }

        [Test]
        public void ReadyOnlyDispatchSkipsIdleClientAndServiceTake()
        {
            Assume.That(Ros2cs.ActiveSpinModeForTests, Is.EqualTo("wait-set"));
            using var readyService = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest);
            using var idleService = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                "phase_c_idle_service",
                HandleRequest);
            using var idleClient = Node.CreateClient<AddTwoInts_Request, AddTwoInts_Response>(
                "phase_c_idle_client");

            Task<AddTwoInts_Response> responseTask = Client.CallAsync(CreateRequest(4, 5));
            SpinUntil(() => responseTask.IsCompleted, "Timed out waiting for the ready service response.");
            using AddTwoInts_Response response = responseTask.Result;

            Assert.That(response.Sum, Is.EqualTo(9));
            Assert.That(GetPrivateField(idleClient, "responseScratchMessage"), Is.Null);
            Assert.That(GetPrivateField(idleService, "requestMessage"), Is.Null);
        }

        [Test]
        public void ClientCallFromSpinCallbackThrows()
        {
            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );
            using var publisher = Node.CreatePublisher<std_msgs.msg.Int32>("client_reentry_topic");
            InvalidOperationException callException = null;
            bool callbackTriggered = false;
            Node.CreateSubscription<std_msgs.msg.Int32>(
                "client_reentry_topic",
                msg =>
                {
                    callbackTriggered = true;
                    // The reentry guard must throw before this short timeout can become relevant.
                    callException = Assert.Throws<InvalidOperationException>(
                        () => Client.Call(CreateRequest(1, 2), ReentrantCallTimeout));
                });

            using var publishedMsg = new std_msgs.msg.Int32();
            publishedMsg.Data = 1;
            publisher.Publish(publishedMsg);
            SpinUntil(() => callbackTriggered, "Timed out waiting for reentry test callback.");

            Assert.That(callException, Is.Not.Null);
            Assert.That(callException.Message, Does.Contain("Synchronous Client.Call cannot be used from a spin callback"));
        }

        [Test]
        public void ClientCallAsync()
        {
            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );
            var task = Client.CallAsync(CreateRequest(42, 3));
            SpinUntil(() => task.IsCompleted, "Timed out waiting for service response.");
            Assert.That(task.Result.Sum, Is.EqualTo(45));
        }

        [Test]
        public void ClientResponseUnmarshalFailureFaultsPendingTask()
        {
            Task<AddTwoInts_Response> pendingTask = Client.CallAsync(CreateRequest(42, 3));
            long sequence = Client.PendingRequests.Keys.Single();
            MethodInfo processResponse = typeof(Client<AddTwoInts_Request, AddTwoInts_Response>)
                .GetMethod("ProcessResponse", BindingFlags.Instance | BindingFlags.NonPublic);
            var response = new ThrowingResponseMessage(false);

            bool processed = (bool)processResponse.Invoke(Client, new object[] { sequence, response });

            Assert.That(processed, Is.False);
            Assert.That(pendingTask.IsFaulted, Is.True);
            Assert.That(pendingTask.Exception.InnerExceptions.Single().Message, Is.EqualTo("response unmarshal failed"));
            response.Dispose();
        }

        [Test]
        public void ClientAndServiceAcceptExplicitServicesQos()
        {
            Client.Dispose();
            using var qos = new QualityOfServiceProfile(QosPresetProfile.SERVICES_DEFAULT);
            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest,
                qos
            );
            Client = Node.CreateClient<AddTwoInts_Request, AddTwoInts_Response>(SERVICE_NAME, qos);

            var task = Client.CallAsync(CreateRequest(6, 7));
            SpinUntil(() => task.IsCompleted, "Timed out waiting for explicit QoS service response.");

            Assert.That(task.Result.Sum, Is.EqualTo(13));
        }

        [Test]
        public void ClientCallAsyncConcurrent()
        {
            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );
            Task<AddTwoInts_Response>[] tasks = Enumerable
                // Ten requests exercise sequence tracking without making the test slow or flaky.
                .Range(0, ConcurrentRequestCount)
                .Select(i => Client.CallAsync(CreateRequest(i, 100 - i)))
                .ToArray();
            SpinUntil(() => tasks.All(task => task.IsCompleted), "Timed out waiting for concurrent service responses.");
            Assert.That(tasks.Select(task => task.Result.Sum), Is.All.EqualTo(100));
        }

        [Test]
        public void ClientWaitForService()
        {
            Assert.That(Client.IsServiceAvailable(), Is.False);
            {
                using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                    SERVICE_NAME,
                    HandleRequest
                );
                SpinUntil(
                    () => Client.IsServiceAvailable(),
                    "Timed out waiting for service to become available.");
            }
            SpinUntil(
                () => !Client.IsServiceAvailable(),
                "Timed out waiting for service to become unavailable.",
                ServiceDisappearanceTimeout);
        }

        [Test]
        public void ClientTryWaitForService()
        {
            Assert.That(Client.TryWaitForService(TimeSpan.FromMilliseconds(100)), Is.False);

            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );

            Assert.That(Client.TryWaitForService(SpinTimeout), Is.True);
        }

        [Test]
        public void ClientTryWaitForServiceSupportsMaximumTimeout()
        {
            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );

            Assert.That(Client.TryWaitForService(TimeSpan.MaxValue), Is.True);
        }

        [Test]
        public void ClientWaitForServiceAfterDisposeReturnsFalse()
        {
            Client.Dispose();

            Assert.That(Client.IsServiceAvailable(), Is.False);
        }

        [Test]
        public void DisposedClientHandling()
        {
            Assert.That(Client.IsDisposed, Is.False);
            Client.Dispose();
            Assert.That(Client.IsDisposed);
            Assert.DoesNotThrow(() => { Ros2cs.SpinOnce(Node, 0.1); });
        }

        [Test]
        public void DisposedClientTasks()
        {
            Ros2cs.SpinOnce(Node, 0.1);
            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );
            var task = Client.CallAsync(CreateRequest(42, 3));
            Client.Dispose();

            Assert.That(Client.IsDisposed);
            Assert.Throws<AggregateException>(task.Wait);
            Assert.That(task.IsFaulted);
            Assert.That(task.Exception.InnerExceptions.Any(e => e is ObjectDisposedException));
            Assert.DoesNotThrow(() => { Ros2cs.SpinOnce(Node, 0.1); });
        }

        [Test]
        public void DisposedClientRunsPendingContinuationsOutsideDispose()
        {
            Task pendingTask = Client.CallAsync(CreateRequest(42, 3));
            using var continuationStarted = new ManualResetEventSlim(false);
            int disposeThreadId = Environment.CurrentManagedThreadId;
            int continuationThreadId = 0;
            bool continuationObservedDisposedTask = false;
            Task continuation = pendingTask.ContinueWith(
                completedTask =>
                {
                    continuationThreadId = Environment.CurrentManagedThreadId;
                    continuationObservedDisposedTask = completedTask.IsFaulted &&
                        completedTask.Exception.InnerExceptions.Any(
                            exception => exception is ObjectDisposedException);
                    using var continuationNode =
                        Ros2cs.CreateNode("client_dispose_continuation_node");
                    continuationStarted.Set();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            Client.Dispose();

            Assert.That(continuation.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(continuationStarted.IsSet, Is.True);
            Assert.That(continuationThreadId, Is.Not.EqualTo(disposeThreadId));
            Assert.That(continuationObservedDisposedTask, Is.True);
            Assert.That(pendingTask.IsFaulted, Is.True);
            Assert.That(
                pendingTask.Exception.InnerExceptions.Any(
                    exception => exception is ObjectDisposedException),
                Is.True);
        }

        [Test]
        public void DisposingClientCompletesPendingTasksWhenScratchMessageDisposeFails()
        {
            Task<AddTwoInts_Response> pendingTask = Client.CallAsync(CreateRequest(42, 3));
            var throwingMessage = new ThrowingResponseMessage();
            FieldInfo scratchField = typeof(Client<AddTwoInts_Request, AddTwoInts_Response>)
                .GetField("responseScratchMessage", BindingFlags.Instance | BindingFlags.NonPublic);
            scratchField.SetValue(Client, throwingMessage);

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                () => Client.Dispose());

            Assert.That(exception.Message, Is.EqualTo("response scratch disposal failed"));
            Assert.That(Client.IsDisposed, Is.True);
            Assert.That(Client.PendingRequests.Count, Is.Zero);
            Assert.That(pendingTask.IsFaulted, Is.True);
            Assert.That(
                pendingTask.Exception.InnerExceptions.Any(
                    error => error is ObjectDisposedException),
                Is.True);

            Assert.DoesNotThrow(() => Client.Dispose());
            Assert.That(throwingMessage.DisposeCalls, Is.EqualTo(1));
        }

        private static object GetPrivateField(object instance, string fieldName)
        {
            FieldInfo field = instance.GetType().GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            return field.GetValue(instance);
        }

        [Test]
        public void ReinitializeDisposedClient()
        {
            Client.Dispose();
            Client = Node.CreateClient<AddTwoInts_Request, AddTwoInts_Response>(SERVICE_NAME);
            Assert.DoesNotThrow(() => { Ros2cs.SpinOnce(Node, 0.1); });
        }

        [Test]
        public void ClientPendingRequests()
        {
            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );
            Task[] tasks = Enumerable
                .Range(0, 3)
                .Select(i => this.CreateRequest(i, 100 - i))
                .Select(request => this.Client.CallAsync(request))
                .ToArray();

            Assert.That(this.Client.PendingRequests.Count, Is.EqualTo(3));

            SpinUntil(() => tasks.Any(task => task.IsCompleted), "Timed out waiting for any pending request to complete.");

            int completed = tasks.Where(task => task.IsCompletedSuccessfully).Count();

            Assert.That(completed, Is.GreaterThan(0));
            Assert.That(this.Client.PendingRequests.Count, Is.EqualTo(tasks.Length - completed));
        }

        [Test]
        public void ClientPendingRequestsCast()
        {
            IReadOnlyDictionary<long, Task> requests = (this.Client as IClientBase).PendingRequests;
            Task pendingTask = this.Client.CallAsync(this.CreateRequest(3, 4));

            Assert.That(requests.Keys, Is.EquivalentTo(this.Client.PendingRequests.Keys));
            Assert.That(this.Client.Cancel(pendingTask), Is.True);
        }

        [Test]
        public void ClientCancel()
        {
            Assert.That(this.Client.Cancel(Task.CompletedTask), Is.False);

            using var service = Node.CreateService<AddTwoInts_Request, AddTwoInts_Response>(
                SERVICE_NAME,
                HandleRequest
            );
            Task finishedTask = this.Client.CallAsync(this.CreateRequest(3, 4));

            SpinUntil(() => finishedTask.IsCompleted, "Timed out waiting for finished request before cancel check.");

            Assert.That(this.Client.Cancel(finishedTask), Is.False);

            Task pendingTask = this.Client.CallAsync(this.CreateRequest(3, 4));

            Assert.That(this.Client.Cancel(pendingTask));
            Assert.That(pendingTask.IsCanceled);
            Assert.That(this.Client.PendingRequests.Count, Is.Zero);

            Assert.DoesNotThrow(() => { Ros2cs.SpinOnce(Node, 0.1); });            
        }

        private sealed class ThrowingResponseMessage : Message, MessageInternals
        {
            private readonly bool throwOnDispose;

            public ThrowingResponseMessage(bool throwOnDispose = true)
            {
                this.throwOnDispose = throwOnDispose;
            }

            public IntPtr Handle { get { return IntPtr.Zero; } }
            public IntPtr TypeSupportHandle { get { return IntPtr.Zero; } }
            public bool IsDisposed { get; private set; }
            public int DisposeCalls { get; private set; }

            public void ReadNativeMessage()
            {
                throw new InvalidOperationException("response unmarshal failed");
            }

            public void WriteNativeMessage()
            {
            }

            public void Dispose()
            {
                DisposeCalls++;
                IsDisposed = true;
                if (throwOnDispose)
                {
                    throw new InvalidOperationException("response scratch disposal failed");
                }
            }
        }
    }
}
