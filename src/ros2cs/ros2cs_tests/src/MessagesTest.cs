// Copyright 2019 Dyno Robotics (by Samuel Lindgren samuel@dynorobotics.se)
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
// - Added native roundtrip coverage for int8 sequences.
// - Added generated message finalizer policy coverage.
// - Expanded finalizer policy coverage across loaded generated message types.
// - Added UTF-8 native string encoding and null string field coverage.
// - Added embedded NUL and unpaired surrogate rejection coverage.

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using ros2cs_abi_test_interfaces.msg;
using ros2cs_abi_test_interfaces.srv;

namespace ROS2.Test
{
    [TestFixture]
    public class MessagesTest
    {
        [Test]
        public void GeneratedMessagePreservesInteropWidths()
        {
            using var writer = new WidthProbe();
            using var reader = new WidthProbe();

            int revision = 0;
            foreach (int length in new[] { 0, 4, 4, 1, 0, 2 })
            {
                writer.Scalar_char = '\u00ff';
                writer.Char_array[0] = '\0';
                writer.Char_array[1] = 'Z';
                writer.Char_array[2] = '\u0080';
                writer.Char_sequence = Enumerable.Range(0, length)
                    .Select(index => (char)(128 + revision + index)).ToArray();
                writer.Scalar_long_double = Math.PI;
                writer.Long_double_array[0] = double.Epsilon;
                writer.Long_double_array[1] = -1e200;
                writer.Long_double_sequence = Enumerable.Range(0, length)
                    .Select(index => Math.PI * (revision + index + 1)).ToArray();
                writer.Bounded_long_double = writer.Long_double_sequence;

                writer.WriteNativeMessage();
                reader.ReadNativeMessage(writer.Handle);

                Assert.That(reader.Scalar_char, Is.EqualTo(writer.Scalar_char));
                Assert.That(reader.Char_array, Is.EqualTo(writer.Char_array));
                Assert.That(reader.Char_sequence, Is.EqualTo(writer.Char_sequence));
                Assert.That(reader.Scalar_long_double, Is.EqualTo(writer.Scalar_long_double));
                Assert.That(reader.Long_double_array, Is.EqualTo(writer.Long_double_array));
                Assert.That(reader.Long_double_sequence, Is.EqualTo(writer.Long_double_sequence));
                Assert.That(reader.Bounded_long_double, Is.EqualTo(writer.Bounded_long_double));
                revision++;
            }
        }

        [Test]
        public void GeneratedServicePreservesInteropWidths()
        {
            using var request = new WidthService_Request();
            using var receivedRequest = new WidthService_Request();
            using var response = new WidthService_Response();
            using var receivedResponse = new WidthService_Response();

            double[][] samples = {
                Array.Empty<double>(), new[] { Math.PI, -1e200 }, new[] { 0.125, double.Epsilon },
                new[] { -0.25 }, Array.Empty<double>()
            };
            foreach (double[] values in samples)
            {
                request.Scalar_char = '\u00ff';
                request.Char_array[1] = '\u0080';
                request.Char_array[2] = 'Q';
                request.Values = values;
                request.Bounded_values = values;
                request.WriteNativeMessage();
                receivedRequest.ReadNativeMessage(request.Handle);

                Assert.That(receivedRequest.Scalar_char, Is.EqualTo(request.Scalar_char));
                Assert.That(receivedRequest.Char_array, Is.EqualTo(request.Char_array));
                Assert.That(receivedRequest.Values, Is.EqualTo(values));
                Assert.That(receivedRequest.Bounded_values, Is.EqualTo(values));

                response.Total = values.Sum();
                response.Totals[0] = double.Epsilon;
                response.Totals[1] = -1e200;
                response.Chars = values.Select(value => value < 0 ? '\u00ff' : '\u0080').ToArray();
                response.WriteNativeMessage();
                receivedResponse.ReadNativeMessage(response.Handle);

                Assert.That(receivedResponse.Total, Is.EqualTo(response.Total));
                Assert.That(receivedResponse.Totals, Is.EqualTo(response.Totals));
                Assert.That(receivedResponse.Chars, Is.EqualTo(response.Chars));
            }
        }

        /// <summary>Verifies a generated message starts undisposed and can be used with deterministic disposal.</summary>
        [Test]
        public void CreateMessage()
        {
            using var msg = new std_msgs.msg.Bool();
            Assert.That(msg.IsDisposed, Is.False);
        }

        /// <summary>Verifies a generated bool property round-trips managed values without native writes.</summary>
        [Test]
        public void SetBoolData()
        {
            using var msg = new std_msgs.msg.Bool();
            Assert.That(msg.Data, Is.False);
            msg.Data = true;
            Assert.That(msg.Data, Is.True);
            msg.Data = false;
            Assert.That(msg.Data, Is.False);
        }

        /// <summary>Verifies a generated int64 property round-trips managed values without native writes.</summary>
        [Test]
        public void SetInt64Data()
        {
            using var msg = new std_msgs.msg.Int64();
            Assert.That(msg.Data, Is.EqualTo(0));
            msg.Data = 12345;
            Assert.That(msg.Data, Is.EqualTo(12345));
        }

        /// <summary>Verifies a generated string property preserves assigned managed text.</summary>
        [Test]
        public void SetStringData()
        {
            using var msg = new std_msgs.msg.String();
            Assert.That(msg.Data, Is.EqualTo(""));
            msg.Data = "Show me what you got!";
            Assert.That(msg.Data, Is.EqualTo("Show me what you got!"));
        }

        /// <summary>Generated messages must not call native destroy functions from finalizers.</summary>
        [Test]
        public void GeneratedMessagesDoNotDeclareFinalizer()
        {
            LoadGeneratedMessageAssemblies();

            var messageTypes = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(assembly =>
                {
                    try
                    {
                        return assembly.GetTypes();
                    }
                    catch (ReflectionTypeLoadException e)
                    {
                        return e.Types.Where(type => type != null);
                    }
                })
                .Where(type => type != null)
                .Where(type => typeof(Message).IsAssignableFrom(type))
                .Where(type => !type.IsAbstract)
                .ToArray();

            Assert.That(messageTypes, Is.Not.Empty);

            foreach (Type messageType in messageTypes)
            {
                var finalizeMethod = messageType.GetMethod(
                    "Finalize",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

                Assert.That(finalizeMethod, Is.Null, messageType.FullName + " declares a finalizer.");
            }
        }

        private static void LoadGeneratedMessageAssemblies()
        {
            string outputDirectory = AppContext.BaseDirectory;
            // rosidl_generator_cs emits one managed assembly per package with the *_assembly.dll suffix.
            string[] assemblyPaths = Directory.GetFiles(outputDirectory, "*_assembly.dll");
            Assert.That(assemblyPaths, Is.Not.Empty);

            foreach (string assemblyPath in assemblyPaths)
            {
                Assembly.LoadFrom(assemblyPath);
            }
        }

        /// <summary>Verifies generated messages expose IDL default values and allow overriding them.</summary>
        [Test]
        public void SetDefaults()
        {
            using var msg = new test_msgs.msg.Defaults();
            msg.Int32_value = 24;
            Assert.That(msg.Int32_value, Is.EqualTo(24));
            msg.Float32_value = 3.14F;
            Assert.That(msg.Float32_value, Is.EqualTo(3.14F));
        }

        /// <summary>Verifies generated string fields accept regular managed string assignment.</summary>
        [Test]
        public void SetStrings()
        {
            using var msg = new test_msgs.msg.Strings();
            msg.String_value = "Turtles all the way down";
            Assert.That(msg.String_value, Is.EqualTo("Turtles all the way down"));
        }

        /// <summary>Verifies generated unbounded sequence properties preserve representative managed arrays.</summary>
        [Test]
        public void SetUnboundedSequences()
        {
            using var msg = new test_msgs.msg.UnboundedSequences();
            bool[] setBoolSequence = new bool[2];
            setBoolSequence[0] = true;
            setBoolSequence[1] = false;
            msg.Bool_values = setBoolSequence;

            bool[] getBoolSequence = msg.Bool_values;
            Assert.That(getBoolSequence.Length, Is.EqualTo(2));
            Assert.That(getBoolSequence[0], Is.True);
            Assert.That(getBoolSequence[1], Is.False);

            int[] setIntSequence = new int[2];
            setIntSequence[0] = 123;
            setIntSequence[1] = 456;
            using var msg2 = new test_msgs.msg.UnboundedSequences();
            msg2.Int32_values = setIntSequence;
            int[] getIntList = msg2.Int32_values;
            Assert.That(getIntList.Length, Is.EqualTo(2));
            Assert.That(getIntList[0], Is.EqualTo(123));
            Assert.That(getIntList[1], Is.EqualTo(456));

            string[] setStringSequence = new string[2];
            setStringSequence[0] = "Hello";
            setStringSequence[1] = "world";
            using var msg3 = new test_msgs.msg.UnboundedSequences();
            msg3.String_values = setStringSequence;
            string[] getStringSequence = msg3.String_values;
            Assert.That(getStringSequence.Length, Is.EqualTo(2));
            Assert.That(getStringSequence[0], Is.EqualTo("Hello"));
            Assert.That(getStringSequence[1], Is.EqualTo("world"));
        }

        /// <summary>Verifies generated int8 sequence marshaling preserves signed values through native storage.</summary>
        [Test]
        public void NativeRoundtripPreservesInt8Sequence()
        {
            sbyte[] expected = new sbyte[] { -128, -1, 0, 1, 127 };
            using var msg = new test_msgs.msg.UnboundedSequences();
            msg.Int8_values = expected;

            msg.WriteNativeMessage();
            msg.Int8_values = new sbyte[0];
            msg.ReadNativeMessage();

            Assert.That(msg.Int8_values, Is.EqualTo(expected));
        }

        /// <summary>Verifies generated primitive sequence marshaling preserves representative native layouts.</summary>
        [Test]
        public void NativeRoundtripPreservesRepresentativeSequences()
        {
            bool[] expectedBool = new bool[] { true, false, true };
            double[] expectedFloat64 = new double[] { -1.5, 0.0, 42.25 };
            string[] expectedString = new string[] { "hello", "", "世界" };
            using var msg = new test_msgs.msg.UnboundedSequences();
            msg.Bool_values = expectedBool;
            msg.Float64_values = expectedFloat64;
            msg.String_values = expectedString;

            msg.WriteNativeMessage();
            msg.Bool_values = Array.Empty<bool>();
            msg.Float64_values = Array.Empty<double>();
            msg.String_values = Array.Empty<string>();
            msg.ReadNativeMessage();

            Assert.That(msg.Bool_values, Is.EqualTo(expectedBool));
            Assert.That(msg.Float64_values, Is.EqualTo(expectedFloat64));
            Assert.That(msg.String_values, Is.EqualTo(expectedString));
        }

        /// <summary>Verifies generated fixed-size array marshaling preserves primitive, string, and nested values.</summary>
        [Test]
        public void NativeRoundtripPreservesFixedSizeArrays()
        {
            bool[] expectedBool = new bool[] { true, false, true };
            int[] expectedInt32 = new int[] { -7, 0, 42 };
            string[] expectedString = new string[] { "fixed", "", "数组" };
            int[] expectedNestedInt32 = new int[] { 11, 22, 33 };
            byte[] expectedConstants = new byte[] { 1, 2, 3 };
            int[] expectedDefaultsInt32 = new int[] { 101, 202, 303 };

            using var msg = new test_msgs.msg.Arrays();
            for (int i = 0; i < msg.Bool_values.Length; i++)
            {
                msg.Bool_values[i] = expectedBool[i];
                msg.Int32_values[i] = expectedInt32[i];
                msg.String_values[i] = expectedString[i];
                msg.String_values_default[i] = "default-" + i;
                msg.Basic_types_values[i] = new test_msgs.msg.BasicTypes
                {
                    Int32_value = expectedNestedInt32[i]
                };
                msg.Constants_values[i] = new test_msgs.msg.Constants
                {
                    Structure_needs_at_least_one_member = expectedConstants[i]
                };
                msg.Defaults_values[i] = new test_msgs.msg.Defaults
                {
                    Int32_value = expectedDefaultsInt32[i]
                };
            }

            msg.WriteNativeMessage();
            Array.Clear(msg.Bool_values, 0, msg.Bool_values.Length);
            Array.Clear(msg.Int32_values, 0, msg.Int32_values.Length);
            for (int i = 0; i < msg.String_values.Length; i++)
            {
                msg.String_values[i] = "";
                msg.Basic_types_values[i].Int32_value = -1;
                msg.Constants_values[i].Structure_needs_at_least_one_member = 0;
                msg.Defaults_values[i].Int32_value = -1;
            }

            msg.ReadNativeMessage();

            Assert.That(msg.Bool_values, Is.EqualTo(expectedBool));
            Assert.That(msg.Int32_values, Is.EqualTo(expectedInt32));
            Assert.That(msg.String_values, Is.EqualTo(expectedString));
            for (int i = 0; i < expectedNestedInt32.Length; i++)
            {
                Assert.That(msg.Basic_types_values[i].Int32_value, Is.EqualTo(expectedNestedInt32[i]));
                Assert.That(
                    msg.Constants_values[i].Structure_needs_at_least_one_member,
                    Is.EqualTo(expectedConstants[i]));
                Assert.That(msg.Defaults_values[i].Int32_value, Is.EqualTo(expectedDefaultsInt32[i]));
            }
        }

        /// <summary>Fresh generated messages must not allocate native storage just to read from it.</summary>
        [Test]
        public void ReadNativeMessageWithoutNativeHandleThrows()
        {
            using var msg = new std_msgs.msg.Empty();

            Assert.Throws<InvalidOperationException>(() => msg.ReadNativeMessage());
        }

        /// <summary>Handle-taking native read/write overloads must respect Dispose state before using a handle.</summary>
        [Test]
        public void NativeMessageOverloadsThrowAfterDispose()
        {
            var msg = new std_msgs.msg.Empty();

            msg.Dispose();

            Assert.Throws<ObjectDisposedException>(() => msg.ReadNativeMessage(IntPtr.Zero));
            Assert.Throws<ObjectDisposedException>(() => msg.WriteNativeMessage(IntPtr.Zero));
        }

        /// <summary>Generated type support access must respect Dispose state like handle access does.</summary>
        [Test]
        public void TypeSupportHandleThrowsAfterDispose()
        {
            var msg = new std_msgs.msg.Empty();
            ROS2.Internal.MessageInternals internals = msg;

            msg.Dispose();

            Assert.Throws<ObjectDisposedException>(() => { _ = internals.TypeSupportHandle; });
        }

        /// <summary>Generated parent messages own direct nested message members created by their constructor.</summary>
        [Test]
        public void DisposeReleasesDirectNestedMessages()
        {
            var msg = new test_msgs.msg.Nested();
            test_msgs.msg.BasicTypes nested = msg.Basic_types_value;
            _ = nested.Handle;

            msg.Dispose();

            Assert.That(msg.IsDisposed, Is.True);
            Assert.That(nested.IsDisposed, Is.True);
        }

        /// <summary>Direct nested members remain parent-owned after reading from native storage.</summary>
        [Test]
        public void DisposeReleasesDirectNestedMessagesAfterNativeRead()
        {
            var msg = new test_msgs.msg.Nested();
            test_msgs.msg.BasicTypes nested = msg.Basic_types_value;
            msg.Basic_types_value.Int32_value = 42;

            msg.WriteNativeMessage();
            msg.ReadNativeMessage();
            msg.Dispose();

            Assert.That(nested.IsDisposed, Is.True);
        }

        /// <summary>Nested sequence elements are caller-owned and must not be disposed by the parent message.</summary>
        [Test]
        public void DisposeDoesNotReleaseNestedSequenceElements()
        {
            using var nested = new test_msgs.msg.BasicTypes();
            var msg = new test_msgs.msg.UnboundedSequences
            {
                Basic_types_values = new[] { nested }
            };

            msg.Dispose();

            Assert.That(nested.IsDisposed, Is.False);
        }

        /// <summary>Sequence elements materialized by ReadNativeMessage are parent-owned, unlike caller-supplied elements.</summary>
        [Test]
        public void DisposeReleasesReadOwnedNestedSequenceElements()
        {
            using var callerOwnedNested = new test_msgs.msg.BasicTypes();
            var msg = new test_msgs.msg.UnboundedSequences
            {
                Basic_types_values = new[] { callerOwnedNested }
            };
            callerOwnedNested.Int32_value = 42;

            msg.WriteNativeMessage();
            msg.Basic_types_values = Array.Empty<test_msgs.msg.BasicTypes>();
            msg.ReadNativeMessage();
            test_msgs.msg.BasicTypes readOwnedNested = msg.Basic_types_values[0];

            msg.Dispose();

            Assert.That(callerOwnedNested.IsDisposed, Is.False);
            Assert.That(readOwnedNested.IsDisposed, Is.True);
        }

        /// <summary>Verifies generated wstring fields preserve Unicode through native storage.</summary>
        [Test]
        public void NativeRoundtripPreservesWStrings()
        {
            using var msg = new test_msgs.msg.WStrings();
            msg.Wstring_value = "Hello 世界";
            msg.Wstring_value_default1 = "Bonjour";
            msg.Wstring_value_default2 = "Hellö wörld!";
            msg.Wstring_value_default3 = "ハローワールド";

            msg.WriteNativeMessage();
            msg.Wstring_value = "";
            msg.Wstring_value_default1 = "";
            msg.Wstring_value_default2 = "";
            msg.Wstring_value_default3 = "";
            msg.ReadNativeMessage();

            Assert.That(msg.Wstring_value, Is.EqualTo("Hello 世界"));
            Assert.That(msg.Wstring_value_default1, Is.EqualTo("Bonjour"));
            Assert.That(msg.Wstring_value_default2, Is.EqualTo("Hellö wörld!"));
            Assert.That(msg.Wstring_value_default3, Is.EqualTo("ハローワールド"));
        }

        /// <summary>Verifies generated bounded sequence properties preserve representative managed arrays.</summary>
        [Test]
        public void SetBoundedSequences()
        {
            using var msg = new test_msgs.msg.BoundedSequences();
            bool[] setBoolSequence = new bool[2];
            setBoolSequence[0] = true;
            setBoolSequence[1] = false;
            msg.Bool_values = setBoolSequence;

            bool[] getBoolSequence = msg.Bool_values;
            Assert.That(getBoolSequence.Length, Is.EqualTo(2));
            Assert.That(getBoolSequence[0], Is.True);
            Assert.That(getBoolSequence[1], Is.False);

            int[] setIntSequence = new int[2];
            setIntSequence[0] = 123;
            setIntSequence[1] = 456;
            using var msg2 = new test_msgs.msg.BoundedSequences();
            msg2.Int32_values = setIntSequence;
            int[] getIntList = msg2.Int32_values;
            Assert.That(getIntList.Length, Is.EqualTo(2));
            Assert.That(getIntList[0], Is.EqualTo(123));
            Assert.That(getIntList[1], Is.EqualTo(456));

            string[] setStringSequence = new string[2];
            setStringSequence[0] = "Hello";
            setStringSequence[1] = "world";
            using var msg3 = new test_msgs.msg.BoundedSequences();
            msg3.String_values = setStringSequence;
            string[] getStringSequence = msg3.String_values;
            Assert.That(getStringSequence.Length, Is.EqualTo(2));
            Assert.That(getStringSequence[0], Is.EqualTo("Hello"));
            Assert.That(getStringSequence[1], Is.EqualTo("world"));
        }

        /// <summary>Verifies direct nested message properties return a stable managed wrapper.</summary>
        [Test]
        public void SetNested()
        {
            using var msg = new test_msgs.msg.Nested();
            test_msgs.msg.BasicTypes basic_types_msg = msg.Basic_types_value;
            Assert.That(basic_types_msg.Int32_value, Is.EqualTo(0));
            basic_types_msg.Int32_value = 25;
            Assert.That(basic_types_msg.Int32_value, Is.EqualTo(25));
            test_msgs.msg.BasicTypes basic_types_msg2 = msg.Basic_types_value;
            Assert.That(basic_types_msg2.Int32_value, Is.EqualTo(25));
        }

        /// <summary>Verifies nested sequence properties preserve nested generated messages and their string arrays.</summary>
        [Test]
        public void SetMultiNested()
        {
            using var msg = new test_msgs.msg.MultiNested();

            msg.Unbounded_sequence_of_unbounded_sequences = new test_msgs.msg.UnboundedSequences[3];
            using var setUnboundedSequences = new test_msgs.msg.UnboundedSequences();
            string[] string_array = new string[2];
            setUnboundedSequences.String_values = string_array;
            setUnboundedSequences.String_values[0] = "hello";

            msg.Unbounded_sequence_of_unbounded_sequences[0] = setUnboundedSequences;
            msg.Unbounded_sequence_of_unbounded_sequences[0].String_values[1] = "world";

            Assert.That(msg.Unbounded_sequence_of_unbounded_sequences.Length, Is.EqualTo(3));

            var getUnboundedOfUnbounded = msg.Unbounded_sequence_of_unbounded_sequences;

            Assert.That(getUnboundedOfUnbounded[0].String_values[0], Is.EqualTo("hello"));
            Assert.That(getUnboundedOfUnbounded[0].String_values[1], Is.EqualTo("world"));
        }

        // Contains Latin-1, CJK and a non-BMP character, so no legacy ANSI code page can represent all of it.
        internal const string NonAsciiText = "äöü 中文 \U0001F680";

        [DllImport("rosidl_runtime_c", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool rosidl_runtime_c__String__assign(IntPtr str, byte[] value);

        // rosidl_runtime_c__String layout: char *data; size_t size; size_t capacity.
        private static byte[] ReadNativeStringBytes(IntPtr nativeString)
        {
            IntPtr data = Marshal.ReadIntPtr(nativeString);
            long size = Marshal.ReadIntPtr(nativeString, IntPtr.Size).ToInt64();
            byte[] bytes = new byte[size];
            if (size > 0)
            {
                Marshal.Copy(data, bytes, 0, (int)size);
            }
            return bytes;
        }

        private static byte[] NulTerminatedUtf8(string value)
        {
            byte[] encoded = Encoding.UTF8.GetBytes(value);
            byte[] terminated = new byte[encoded.Length + 1];
            Array.Copy(encoded, terminated, encoded.Length);
            return terminated;
        }

        /// <summary>ROS 2 strings are UTF-8 on the wire; native storage must hold UTF-8 bytes on every runtime.</summary>
        [Test]
        public void NativeStringWriteStoresUtf8Bytes()
        {
            using var msg = new std_msgs.msg.String();
            msg.Data = NonAsciiText;

            msg.WriteNativeMessage();

            // std_msgs__msg__String starts with its rosidl_runtime_c__String data member.
            Assert.That(ReadNativeStringBytes(msg.Handle), Is.EqualTo(Encoding.UTF8.GetBytes(NonAsciiText)));
        }

        /// <summary>UTF-8 bytes written by native code must decode to the same managed text.</summary>
        [Test]
        public void NativeStringReadDecodesUtf8Bytes()
        {
            using var msg = new std_msgs.msg.String();
            Assert.That(rosidl_runtime_c__String__assign(msg.Handle, NulTerminatedUtf8(NonAsciiText)), Is.True);

            msg.ReadNativeMessage();

            Assert.That(msg.Data, Is.EqualTo(NonAsciiText));
        }

        /// <summary>Scalar, fixed-array and sequence string fields must round-trip non-ASCII text.</summary>
        [Test]
        public void NativeRoundtripPreservesNonAsciiStringFields()
        {
            using var strings = new test_msgs.msg.Strings();
            using var sequences = new test_msgs.msg.UnboundedSequences();
            using var arrays = new test_msgs.msg.Arrays();
            strings.String_value = NonAsciiText;
            sequences.String_values = new[] { NonAsciiText, "", "ascii" };
            // Fixed arrays of nested messages start with null elements; fill them so the write reaches the strings.
            for (int i = 0; i < arrays.String_values.Length; i++)
            {
                arrays.Basic_types_values[i] = new test_msgs.msg.BasicTypes();
                arrays.Constants_values[i] = new test_msgs.msg.Constants();
                arrays.Defaults_values[i] = new test_msgs.msg.Defaults();
            }
            arrays.String_values[0] = NonAsciiText;

            strings.WriteNativeMessage();
            sequences.WriteNativeMessage();
            arrays.WriteNativeMessage();
            strings.String_value = "";
            sequences.String_values = Array.Empty<string>();
            arrays.String_values[0] = "";
            strings.ReadNativeMessage();
            sequences.ReadNativeMessage();
            arrays.ReadNativeMessage();

            Assert.That(strings.String_value, Is.EqualTo(NonAsciiText));
            Assert.That(sequences.String_values, Is.EqualTo(new[] { NonAsciiText, "", "ascii" }));
            Assert.That(arrays.String_values, Is.EqualTo(new[] { NonAsciiText, "", "" }),
                "untouched fixed-array string elements are written as empty strings");
        }

        /// <summary>Embedded NUL would truncate a NUL-terminated ROS 2 string, so writes reject it.</summary>
        [Test]
        public void NativeWriteRejectsEmbeddedNul()
        {
            using var narrow = new std_msgs.msg.String();
            using var sequences = new test_msgs.msg.UnboundedSequences();
            using var wide = new test_msgs.msg.WStrings();
            narrow.Data = "ABC\0DEF";
            sequences.String_values = new[] { "ok", "A\0B" };
            wide.Wstring_value = "W\0X";

            var narrowError = Assert.Throws<InvalidOperationException>(() => narrow.WriteNativeMessage());
            var sequenceError = Assert.Throws<InvalidOperationException>(() => sequences.WriteNativeMessage());
            var wideError = Assert.Throws<InvalidOperationException>(() => wide.WriteNativeMessage());

            Assert.That(narrowError.Message, Does.Contain("data").And.Contain("NUL"));
            Assert.That(sequenceError.Message, Does.Contain("string_values[1]"));
            Assert.That(wideError.Message, Does.Contain("wstring_value"));
        }

        /// <summary>Text that is not valid UTF-16 cannot be encoded as UTF-8 and must not be replaced silently.</summary>
        [Test]
        public void NativeWriteRejectsUnpairedSurrogate()
        {
            using var msg = new std_msgs.msg.String();
            msg.Data = "bad \uD800 surrogate";

            var exception = Assert.Throws<InvalidOperationException>(() => msg.WriteNativeMessage());

            Assert.That(exception.Message, Does.Contain("data"));
        }

        /// <summary>A null scalar string must fail the write instead of leaving the previous native value in place.</summary>
        [Test]
        public void NativeWriteRejectsNullScalarString()
        {
            using var msg = new std_msgs.msg.String();
            msg.Data = "previous";
            msg.WriteNativeMessage();
            msg.Data = null;

            var exception = Assert.Throws<InvalidOperationException>(() => msg.WriteNativeMessage());

            Assert.That(exception.Message, Does.Contain("data"));
        }

        /// <summary>A null sequence or array string element must fail the write and name the field.</summary>
        [Test]
        public void NativeWriteRejectsNullStringElements()
        {
            using var sequences = new test_msgs.msg.UnboundedSequences();
            using var arrays = new test_msgs.msg.Arrays();
            sequences.String_values = new[] { "first", null };
            arrays.String_values[1] = null;

            var sequenceException = Assert.Throws<InvalidOperationException>(() => sequences.WriteNativeMessage());
            var arrayException = Assert.Throws<InvalidOperationException>(() => arrays.WriteNativeMessage());

            Assert.That(sequenceException.Message, Does.Contain("string_values"));
            Assert.That(arrayException.Message, Does.Contain("string_values"));
        }

        /// <summary>A null wide string must fail the write like a null narrow string.</summary>
        [Test]
        public void NativeWriteRejectsNullWString()
        {
            using var msg = new test_msgs.msg.WStrings();
            msg.Wstring_value = null;

            var exception = Assert.Throws<InvalidOperationException>(() => msg.WriteNativeMessage());

            Assert.That(exception.Message, Does.Contain("wstring_value"));
        }
    }
}
