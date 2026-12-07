// Copyright 2026 Jianbin Liu.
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
using System.Linq;
using NUnit.Framework;

namespace ROS2.Test
{
    /// <summary>Native release contract for Node disposal, node removal and global shutdown.</summary>
    /// <remarks>
    /// Faults are injected around the real native calls. RejectBeforeNativeCall models an argument
    /// check that rejects the call before any state changes (RCL_RET_INVALID_ARGUMENT).
    /// FailBeforeNativeCall leaves rcl state unchanged but reports RCL_RET_ERROR, as when a lower
    /// layer fails after changing its own state and a later call returns OK (rmw_zenoh_cpp shutdown).
    /// FailAfterNativeCall models a native cleanup that ran and then reported an error.
    /// </remarks>
    [TestFixture]
    public class NativeLifecycleContractTest
    {
        private const int MaxTearDownShutdownAttempts = 3;

        /// <summary>Fails the first matching call and counts how often the real native call ran.</summary>
        private sealed class FaultPlan
        {
            private readonly NativeLifecycleCall target;
            private readonly NativeLifecycleFault fault;
            private readonly object owner;
            private bool armed = true;

            public int NativeCalls { get; private set; }

            public FaultPlan(NativeLifecycleCall target, NativeLifecycleFault fault, object owner = null)
            {
                this.target = target;
                this.fault = fault;
                this.owner = owner;
            }

            public NativeLifecycleFault Decide(NativeLifecycleCall call, object callOwner)
            {
                if (call != target || (owner != null && !ReferenceEquals(owner, callOwner)))
                {
                    return NativeLifecycleFault.None;
                }

                NativeLifecycleFault decision = armed ? fault : NativeLifecycleFault.None;
                armed = false;
                if (decision != NativeLifecycleFault.FailBeforeNativeCall
                    && decision != NativeLifecycleFault.RejectBeforeNativeCall)
                {
                    NativeCalls++;
                }
                return decision;
            }
        }

        [SetUp]
        public void SetUp()
        {
            Ros2cs.Init();
        }

        [TearDown]
        public void TearDown()
        {
            NativeLifecycleFaultInjection.Hook = null;
            // Leave no pending shutdown behind for later fixtures, even when an assertion failed.
            for (int i = 0; i < MaxTearDownShutdownAttempts; i++)
            {
                if (Ros2cs.TryShutdown(out _) != NativeReleaseResult.RetryableFailure)
                {
                    break;
                }
            }
        }

        private static FaultPlan Install(FaultPlan plan)
        {
            NativeLifecycleFaultInjection.Hook = plan.Decide;
            return plan;
        }

        private static void AssertHasRclError(Exception error)
        {
            Assert.That(error, Is.InstanceOf<AggregateException>());
            Assert.That(((AggregateException)error).Flatten().InnerExceptions.OfType<RuntimeError>(), Is.Not.Empty);
        }

        [Test]
        public void NodeTryDisposeReportsSucceededThenAlreadyReleased()
        {
            Node node = (Node)Ros2cs.CreateNode("contract_node_success");

            Assert.That(node.TryDispose(out Exception first), Is.EqualTo(NativeReleaseResult.Succeeded));
            Assert.That(first, Is.Null);
            Assert.That(node.IsDisposed, Is.True);

            Assert.That(node.TryDispose(out Exception second), Is.EqualTo(NativeReleaseResult.AlreadyReleased));
            Assert.That(second, Is.Null);
            Assert.DoesNotThrow(() => node.Dispose());
        }

        /// <summary>Fails the first wait-set init, then applies a fault to the first matching rollback call.</summary>
        private static int[] InstallWaitSetInitFailure(
            NativeLifecycleFault waitSetFault,
            NativeLifecycleCall rollbackTarget = NativeLifecycleCall.Shutdown,
            NativeLifecycleFault rollbackFault = NativeLifecycleFault.None)
        {
            // Counts: [0] wait-set init, [1] rcl_shutdown, [2] rcl_context_fini decisions.
            int[] calls = new int[3];
            bool waitSetArmed = true;
            bool rollbackArmed = true;
            NativeLifecycleFaultInjection.Hook = (call, owner) =>
            {
                if (call == NativeLifecycleCall.WaitSetInit)
                {
                    calls[0]++;
                    NativeLifecycleFault decision = waitSetArmed ? waitSetFault : NativeLifecycleFault.None;
                    waitSetArmed = false;
                    return decision;
                }
                if (call == NativeLifecycleCall.Shutdown)
                {
                    calls[1]++;
                }
                if (call == NativeLifecycleCall.ContextFini)
                {
                    calls[2]++;
                }
                if (call == rollbackTarget && rollbackArmed)
                {
                    rollbackArmed = false;
                    return rollbackFault;
                }
                return NativeLifecycleFault.None;
            };
            return calls;
        }

        [Test]
        public void WaitSetInitFailureRollsBackContextAndAllowsRetry()
        {
            Ros2cs.Shutdown();
            int[] calls = InstallWaitSetInitFailure(NativeLifecycleFault.FailBeforeNativeCall);

            Exception error = Assert.Catch(() => Ros2cs.Init());
            Assert.That(error, Is.InstanceOf<RuntimeError>(), "a clean rollback rethrows the original Init error");
            Assert.That(Ros2cs.Ok(), Is.False);
            Assert.That(Ros2cs.GetWaitSetForTests(), Is.Null);
            Assert.That(calls[1], Is.EqualTo(1));
            Assert.That(calls[2], Is.EqualTo(1));
            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.AlreadyReleased));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void WaitSetInitFailureAfterNativeInitReleasesWaitSetAndAllowsRetry()
        {
            Ros2cs.Shutdown();
            int[] calls = InstallWaitSetInitFailure(NativeLifecycleFault.FailAfterNativeCall);

            Assert.That(() => Ros2cs.Init(), Throws.InstanceOf<RuntimeError>());
            Assert.That(Ros2cs.GetWaitSetForTests(), Is.Null);
            Assert.That(calls[2], Is.EqualTo(1));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.Succeeded));
        }

        [Test]
        public void InitFailureAfterWaitSetRollsBackContextAndWaitSetAndAllowsRetry()
        {
            Ros2cs.Shutdown();
            // Counts: [0] init completion, [1] rcl_shutdown, [2] rcl_context_fini decisions.
            int[] calls = new int[3];
            NativeLifecycleFaultInjection.Hook = (call, owner) =>
            {
                if (call == NativeLifecycleCall.InitCompletion)
                {
                    return calls[0]++ == 0 ? NativeLifecycleFault.FailBeforeNativeCall : NativeLifecycleFault.None;
                }
                if (call == NativeLifecycleCall.Shutdown)
                {
                    calls[1]++;
                }
                if (call == NativeLifecycleCall.ContextFini)
                {
                    calls[2]++;
                }
                return NativeLifecycleFault.None;
            };

            Assert.Throws<InvalidOperationException>(() => Ros2cs.Init(), "a clean rollback rethrows the original Init error");
            Assert.That(Ros2cs.Ok(), Is.False);
            Assert.That(Ros2cs.GetWaitSetForTests(), Is.Null, "the rollback disposes the wait set it created");
            Assert.That(calls[1], Is.EqualTo(1));
            Assert.That(calls[2], Is.EqualTo(1));
            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.AlreadyReleased));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
            Assert.That(calls[0], Is.EqualTo(2));
        }

        [Test]
        public void InitRollbackShutdownRejectionKeepsContextOwnedUntilShutdownResumes()
        {
            Ros2cs.Shutdown();
            int[] calls = InstallWaitSetInitFailure(
                NativeLifecycleFault.FailBeforeNativeCall,
                NativeLifecycleCall.Shutdown,
                NativeLifecycleFault.RejectBeforeNativeCall);

            Exception error = Assert.Catch(() => Ros2cs.Init());
            Assert.That(error, Is.InstanceOf<AggregateException>());
            Assert.That(((AggregateException)error).InnerExceptions.Count, Is.GreaterThanOrEqualTo(2),
                "the Init error and the rollback error are both kept");
            Assert.That(Ros2cs.Ok(), Is.False);
            Assert.That(calls[2], Is.Zero, "rcl_context_fini must not run before rcl_shutdown completed");
            Assert.Throws<InvalidOperationException>(() => Ros2cs.Init(), "the context is still owned");

            Assert.That(Ros2cs.TryShutdown(out Exception resumed), Is.EqualTo(NativeReleaseResult.Succeeded));
            Assert.That(resumed, Is.Null);
            Assert.That(calls[2], Is.EqualTo(1));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void InitRollbackContextFiniRejectionKeepsContextOwnedUntilShutdownResumes()
        {
            Ros2cs.Shutdown();
            int[] calls = InstallWaitSetInitFailure(
                NativeLifecycleFault.FailBeforeNativeCall,
                NativeLifecycleCall.ContextFini,
                NativeLifecycleFault.RejectBeforeNativeCall);

            Assert.That(() => Ros2cs.Init(), Throws.InstanceOf<AggregateException>());
            Assert.That(Ros2cs.Ok(), Is.False);
            Assert.Throws<InvalidOperationException>(() => Ros2cs.Init(), "the context is still owned");

            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.Succeeded));
            Assert.That(calls[1], Is.EqualTo(1), "rcl_shutdown completed in the rollback and is not repeated");
            Assert.That(calls[2], Is.EqualTo(2));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void NodeCleanupErrorIsTerminalStickyAndNeverRepeated()
        {
            Node node = (Node)Ros2cs.CreateNode("contract_node_terminal");
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.NodeFini, NativeLifecycleFault.FailAfterNativeCall, node));

            Assert.That(node.TryDispose(out Exception first), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            AssertHasRclError(first);
            Assert.That(node.IsDisposed, Is.True, "a terminal failure leaves no native ownership");

            Assert.That(node.TryDispose(out Exception second), Is.EqualTo(NativeReleaseResult.TerminalFailure),
                "a later call must not report AlreadyReleased after a failed release");
            Assert.That(second, Is.SameAs(first));
            Assert.DoesNotThrow(() => node.Dispose(), "only the call that ran cleanup throws");
            Assert.That(plan.NativeCalls, Is.EqualTo(1), "rcl_node_fini must never run twice");
        }

        [Test]
        public void NodeDisposeThrowsOnlyFromTheCallThatRanCleanup()
        {
            Node node = (Node)Ros2cs.CreateNode("contract_node_dispose_throw");
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.NodeFini, NativeLifecycleFault.FailAfterNativeCall, node));

            AggregateException error = Assert.Throws<AggregateException>(() => node.Dispose());
            AssertHasRclError(error);
            Assert.DoesNotThrow(() => node.Dispose());
            Assert.That(node.TryDispose(out _), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            Assert.That(plan.NativeCalls, Is.EqualTo(1));
        }

        [Test]
        public void TryRemoveNodeAfterCleanupErrorIsTerminalAndReleasesTheName()
        {
            INode node = Ros2cs.CreateNode("contract_remove_terminal");
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.NodeFini, NativeLifecycleFault.FailAfterNativeCall, node));

            Assert.That(Ros2cs.TryRemoveNode(node, out Exception first), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            AssertHasRclError(first);
            Assert.That(Ros2cs.TryRemoveNode(node, out Exception second), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            Assert.That(second, Is.SameAs(first));
            Assert.That(Ros2cs.RemoveNode(node), Is.True, "RemoveNode keeps its compatible return value");
            Assert.That(plan.NativeCalls, Is.EqualTo(1));

            INode replacement = Ros2cs.CreateNode("contract_remove_terminal");
            Assert.That(Ros2cs.TryRemoveNode(replacement, out _), Is.EqualTo(NativeReleaseResult.Succeeded));
        }

        [Test]
        public void RemoveNodeThrowsOnlyFromTheCallThatRanCleanup()
        {
            INode node = Ros2cs.CreateNode("contract_remove_throw");
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.NodeFini, NativeLifecycleFault.FailAfterNativeCall, node));

            Assert.Throws<AggregateException>(() => Ros2cs.RemoveNode(node));
            Assert.That(Ros2cs.RemoveNode(node), Is.True);
            Assert.That(plan.NativeCalls, Is.EqualTo(1));
        }

        [Test]
        public void TryRemoveNodeRejectsNullNode()
        {
            Assert.Throws<ArgumentNullException>(() => Ros2cs.TryRemoveNode(null, out _));
        }

        [Test]
        public void RclShutdownRejectionIsRetryableAndBlocksInit()
        {
            Node node = (Node)Ros2cs.CreateNode("contract_shutdown_retryable");
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.Shutdown, NativeLifecycleFault.RejectBeforeNativeCall));

            Assert.That(Ros2cs.TryShutdown(out Exception error), Is.EqualTo(NativeReleaseResult.RetryableFailure));
            Assert.That(error, Is.InstanceOf<AggregateException>());
            Assert.That(Ros2cs.Ok(), Is.False);
            Assert.That(node.IsDisposed, Is.True, "nodes are released before rcl_shutdown");
            Assert.Throws<NotInitializedException>(() => Ros2cs.CreateNode("contract_shutdown_retryable_new"));
            Assert.Throws<InvalidOperationException>(() => Ros2cs.Init(), "the context is still owned");

            Assert.That(Ros2cs.TryShutdown(out Exception resumed), Is.EqualTo(NativeReleaseResult.Succeeded));
            Assert.That(resumed, Is.Null);
            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.AlreadyReleased));
            Assert.That(plan.NativeCalls, Is.EqualTo(1));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void RmwShutdownErrorStaysInResultWhenLaterCallSucceeds()
        {
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.Shutdown, NativeLifecycleFault.FailBeforeNativeCall));

            Assert.That(Ros2cs.TryShutdown(out Exception first), Is.EqualTo(NativeReleaseResult.RetryableFailure));
            AssertHasRclError(first);
            Assert.Throws<InvalidOperationException>(() => Ros2cs.Init(), "the context is still owned");

            Assert.That(Ros2cs.TryShutdown(out Exception completed), Is.EqualTo(NativeReleaseResult.TerminalFailure),
                "a later successful rcl_shutdown must not erase the earlier error");
            AssertHasRclError(completed);
            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            Assert.That(plan.NativeCalls, Is.EqualTo(1));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void RclShutdownThatRanButReportedErrorResumesAndKeepsTheError()
        {
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.Shutdown, NativeLifecycleFault.FailAfterNativeCall));

            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.RetryableFailure));
            // The second rcl_shutdown returns RCL_RET_ALREADY_SHUTDOWN, which completes the step.
            Assert.That(Ros2cs.TryShutdown(out Exception resumed), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            AssertHasRclError(resumed);
            Assert.That(plan.NativeCalls, Is.EqualTo(2));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void ShutdownReenteredFromLoggerCallbackCannotOverwriteTerminalFailure()
        {
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.ContextFini, NativeLifecycleFault.FailAfterNativeCall));
            LogLevel previousLevel = Ros2csLogger.LogLevel;
            NativeReleaseResult? innerResult = null;
            Exception innerError = null;
            NativeReleaseResult outerResult;
            Exception outerError;
            try
            {
                Ros2csLogger.LogLevel = LogLevel.INFO;
                Ros2csLogger.SetCallback(LogLevel.INFO, message =>
                {
                    if (innerResult == null && ((string)message).Contains("Ros2cs shutdown"))
                    {
                        innerResult = Ros2cs.TryShutdown(out innerError);
                    }
                });

                outerResult = Ros2cs.TryShutdown(out outerError);
            }
            finally
            {
                Ros2csLogger.SetCallback(LogLevel.INFO, null);
                Ros2csLogger.LogLevel = previousLevel;
            }

            Assert.That(innerResult, Is.EqualTo(NativeReleaseResult.RetryableFailure),
                "a reentrant call must not run the shutdown");
            Assert.That(((AggregateException)innerError).InnerExceptions.OfType<InvalidOperationException>(), Is.Not.Empty);
            Assert.That(outerResult, Is.EqualTo(NativeReleaseResult.TerminalFailure));
            AssertHasRclError(outerError);
            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            Assert.That(plan.NativeCalls, Is.EqualTo(1));
        }

        [Test]
        public void ContextFiniRejectionIsRetryable()
        {
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.ContextFini, NativeLifecycleFault.RejectBeforeNativeCall));

            Assert.That(Ros2cs.TryShutdown(out Exception error), Is.EqualTo(NativeReleaseResult.RetryableFailure));
            Assert.That(error, Is.InstanceOf<AggregateException>());
            Assert.Throws<InvalidOperationException>(() => Ros2cs.Init());

            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.Succeeded));
            Assert.That(plan.NativeCalls, Is.EqualTo(1), "only the resumed attempt ran rcl_context_fini");

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void ContextCleanupErrorIsTerminalStickyAndAllowsInit()
        {
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.ContextFini, NativeLifecycleFault.FailAfterNativeCall));

            Assert.That(Ros2cs.TryShutdown(out Exception first), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            AssertHasRclError(first);
            Assert.That(Ros2cs.Ok(), Is.False);

            Assert.That(Ros2cs.TryShutdown(out Exception second), Is.EqualTo(NativeReleaseResult.TerminalFailure),
                "a later call must not report AlreadyReleased after a failed shutdown");
            Assert.That(second, Is.SameAs(first));
            Assert.DoesNotThrow(() => Ros2cs.Shutdown(), "only the call that ran cleanup throws");
            Assert.That(plan.NativeCalls, Is.EqualTo(1), "a cleaned-up context must never be finalized again");

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.Succeeded));
        }

        [Test]
        public void ShutdownThrowsOnRetryableFailureThenCompletes()
        {
            Install(new FaultPlan(NativeLifecycleCall.Shutdown, NativeLifecycleFault.RejectBeforeNativeCall));

            Assert.Throws<AggregateException>(() => Ros2cs.Shutdown());
            Assert.DoesNotThrow(() => Ros2cs.Shutdown());
            Assert.That(Ros2cs.Ok(), Is.False);
            Assert.DoesNotThrow(() => Ros2cs.Shutdown());

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void ShutdownReportsNodeCleanupErrorAsTerminal()
        {
            INode node = Ros2cs.CreateNode("contract_shutdown_node_terminal");
            FaultPlan plan = Install(new FaultPlan(
                NativeLifecycleCall.NodeFini, NativeLifecycleFault.FailAfterNativeCall, node));

            Assert.That(Ros2cs.TryShutdown(out Exception error), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            AssertHasRclError(error);
            Assert.That(node.IsDisposed, Is.True);
            Assert.That(Ros2cs.TryRemoveNode(node, out _), Is.EqualTo(NativeReleaseResult.TerminalFailure));
            Assert.That(plan.NativeCalls, Is.EqualTo(1));

            Ros2cs.Init();
            Assert.That(Ros2cs.Ok(), Is.True);
        }

        [Test]
        public void ShutdownKeepsTerminalErrorsFromEarlierAttempts()
        {
            INode node = Ros2cs.CreateNode("contract_shutdown_mixed");
            Install(new FaultPlan(
                NativeLifecycleCall.NodeFini, NativeLifecycleFault.FailAfterNativeCall, node));
            FaultPlan shutdownPlan = new FaultPlan(
                NativeLifecycleCall.Shutdown, NativeLifecycleFault.RejectBeforeNativeCall);
            Func<NativeLifecycleCall, object, NativeLifecycleFault> nodeHook = NativeLifecycleFaultInjection.Hook;
            NativeLifecycleFaultInjection.Hook = (call, owner) =>
                call == NativeLifecycleCall.Shutdown ? shutdownPlan.Decide(call, owner) : nodeHook(call, owner);

            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.RetryableFailure));
            Assert.That(Ros2cs.TryShutdown(out Exception completed), Is.EqualTo(NativeReleaseResult.TerminalFailure),
                "the node cleanup error from the first attempt belongs to the completed shutdown");
            AssertHasRclError(completed);
        }

        [Test]
        public void TryShutdownAfterCompletedShutdownIsAlreadyReleased()
        {
            Assert.That(Ros2cs.TryShutdown(out _), Is.EqualTo(NativeReleaseResult.Succeeded));
            Assert.That(Ros2cs.TryShutdown(out Exception error), Is.EqualTo(NativeReleaseResult.AlreadyReleased));
            Assert.That(error, Is.Null);
        }
    }
}
