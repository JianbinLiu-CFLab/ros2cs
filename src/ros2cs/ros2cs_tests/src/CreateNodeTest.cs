// Copyright 2019 Dyno Robotics (by Samuel Lindgren samuel@dynorobotics.se)
// Copyright 2019-2021 Robotec.ai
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

// Modifications Copyright (c) 2026 Jianbin Liu.
// Modifications by Jianbin Liu:
// - Added coverage for Shutdown called from the node creation log callback.

using System;
using NUnit.Framework;

namespace ROS2.Test
{
    [TestFixture]
    public class CreateNodeTest
    {
        [SetUp]
        public void SetUp()
        {
            Ros2cs.Init();
        }

        [TearDown]
        public void TearDown()
        {
            Ros2cs.Shutdown();
        }

        [Test]
        public void CreateNode()
        {
            string nodeName = "create_node_test";
            using var node = Ros2cs.CreateNode(nodeName);

            Assert.That(node.Name, Is.EqualTo(nodeName));
        }

        [Test]
        public void CreateNodeDuplicateNameThrows()
        {
            using var node = Ros2cs.CreateNode("duplicate_node_test");

            Assert.Throws<InvalidOperationException>(() => Ros2cs.CreateNode("duplicate_node_test"));
        }

        [Test]
        public void ShutdownFromCreationLogCallbackDisposesTheNewNode()
        {
            LogLevel previousLevel = Ros2csLogger.LogLevel;
            bool shutdownCalled = false;
            INode node;
            try
            {
                Ros2csLogger.LogLevel = LogLevel.INFO;
                Ros2csLogger.SetCallback(LogLevel.INFO, message =>
                {
                    if (!shutdownCalled && ((string)message).Contains("Node initialized"))
                    {
                        shutdownCalled = true;
                        Ros2cs.Shutdown();
                    }
                });

                node = Ros2cs.CreateNode("shutdown_from_creation_log_test");
            }
            finally
            {
                Ros2csLogger.SetCallback(LogLevel.INFO, null);
                Ros2csLogger.LogLevel = previousLevel;
            }

            Assert.That(shutdownCalled, Is.True);
            Assert.That(Ros2cs.Ok(), Is.False);
            Assert.That(node.IsDisposed, Is.True, "shutdown must finalize a node created before the callback ran");
        }
    }
}
