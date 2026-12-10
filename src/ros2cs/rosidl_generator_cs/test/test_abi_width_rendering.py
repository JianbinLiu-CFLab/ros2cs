# Copyright (c) 2026 Jianbin Liu.
#
# Licensed under the Apache License, Version 2.0 (the "License");
# you may not use this file except in compliance with the License.
# You may obtain a copy of the License at
#
#    http://www.apache.org/licenses/LICENSE-2.0
#
# Unless required by applicable law or agreed to in writing, software
# distributed under the License is distributed on an "AS IS" BASIS,
# WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
# See the License for the specific language governing permissions and
# limitations under the License.

"""Render the real templates for IDL char and long double members.

IDL char is one byte natively but System.Char is two bytes, and long double is
wider than double on some ABIs (16 bytes on Linux x86_64). Generated code must
never copy these buffers with the managed element width.
"""

import importlib.util
import json
import pathlib
import re
import sys
import tempfile
import unittest


PACKAGE_ROOT = pathlib.Path(__file__).resolve().parents[1]

MESSAGE_IDL = """
module abi_probe {
  module msg {
    struct WidthProbe {
      char scalar_char;
      long double scalar_long_double;
      char char_array[3];
      sequence<char> char_sequence;
      long double long_double_array[2];
      sequence<long double> long_double_sequence;
      sequence<long double, 4> bounded_long_double;
    };
  };
};
"""

SERVICE_IDL = """
module abi_probe {
  module srv {
    struct WidthService_Request {
      sequence<long double> values;
      sequence<char> chars;
    };
    struct WidthService_Response {
      long double total;
    };
  };
};
"""


def load_generator():
    module_name = "generate_cs_impl_abi_width_under_test"
    spec = importlib.util.spec_from_file_location(
        module_name, PACKAGE_ROOT / "rosidl_generator_cs" / "generate_cs_impl.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules[module_name] = module
    try:
        spec.loader.exec_module(module)
        return module
    finally:
        sys.modules.pop(module_name, None)


class AbiWidthRenderingTest(unittest.TestCase):

    @classmethod
    def setUpClass(cls):
        cls._temp_dir = tempfile.TemporaryDirectory()
        root = pathlib.Path(cls._temp_dir.name)
        idl_root = root / "idl"
        (idl_root / "msg").mkdir(parents=True)
        (idl_root / "srv").mkdir(parents=True)
        (idl_root / "msg" / "WidthProbe.idl").write_text(MESSAGE_IDL, encoding="utf-8")
        (idl_root / "srv" / "WidthService.idl").write_text(SERVICE_IDL, encoding="utf-8")
        output_dir = root / "out"
        arguments = {
            "package_name": "abi_probe",
            "output_dir": str(output_dir),
            "template_dir": str(PACKAGE_ROOT / "resource"),
            "idl_tuples": [
                "{0}:msg/WidthProbe.idl".format(idl_root),
                "{0}:srv/WidthService.idl".format(idl_root),
            ],
            "target_dependencies": [],
        }
        arguments_file = root / "arguments.json"
        arguments_file.write_text(json.dumps(arguments), encoding="utf-8")

        load_generator().generate_cs(str(arguments_file), [], "DotNetCore")

        def read(relative):
            return (output_dir / relative).read_text(encoding="utf-8")

        cls.msg_c = read("msg/width_probe_s.c")
        cls.msg_cs = read("msg/width_probe.cs")
        cls.srv_c = read("srv/width_service_s.c")
        cls.srv_cs = read("srv/width_service.cs")

    @classmethod
    def tearDownClass(cls):
        cls._temp_dir.cleanup()

    def test_long_double_scalars_cross_the_bridge_as_double(self):
        self.assertRegex(
            self.msg_c,
            r"\bdouble abi_probe__msg__WidthProbe_native_read_field_scalar_long_double\(void \*message_handle\)")
        self.assertIn(
            "abi_probe__msg__WidthProbe_native_write_field_scalar_long_double(void *message_handle, double value)",
            self.msg_c)
        self.assertRegex(
            self.srv_c,
            r"\bdouble abi_probe__srv__WidthService_Response_native_read_field_total\(void \*message_handle\)")
        self.assertNotRegex(self.msg_c + self.srv_c, r"long double \w+_native_read_field_\w+\(void \*message_handle\)")
        self.assertNotRegex(self.msg_c + self.srv_c, r"_native_write_field_\w+\(void \*message_handle, long double value\)")

    def test_long_double_array_writes_convert_each_element(self):
        for c_source in (self.msg_c, self.srv_c):
            self.assertNotIn("sizeof(long double)", c_source)
            self.assertNotRegex(c_source, r"_native_write_field_\w+\(long double \*value")
        for member in ("long_double_array", "long_double_sequence", "bounded_long_double"):
            with self.subTest(member=member):
                self.assertIn(
                    "abi_probe__msg__WidthProbe_native_write_field_{0}(double *value, int size,".format(member),
                    self.msg_c)
        self.assertIn("dest[i] = (long double)value[i];", self.msg_c)
        self.assertIn("dest[i] = (long double)value[i];", self.srv_c)

    def test_long_double_sequences_use_rosidl_c_symbols(self):
        for c_source in (self.msg_c, self.srv_c):
            self.assertIn("rosidl_runtime_c__long_double__Sequence__init", c_source)
            self.assertIn("rosidl_runtime_c__long_double__Sequence__fini", c_source)
            self.assertNotIn("rosidl_runtime_c__long double__Sequence", c_source)

    def test_long_double_array_reads_use_native_copy(self):
        for member in ("long_double_array", "long_double_sequence", "bounded_long_double"):
            with self.subTest(member=member):
                self.assertIn(
                    "bool abi_probe__msg__WidthProbe_native_copy_field_{0}(double *values, int size,".format(member),
                    self.msg_c)
                self.assertIn(
                    '"abi_probe__msg__WidthProbe_native_copy_field_{0}"'.format(member), self.msg_cs)
                self.assertIn("native_copy_field_{0}(".format(member), self.msg_cs)
        self.assertIn("abi_probe__srv__WidthService_Request_native_copy_field_values(double *values", self.srv_c)
        self.assertIn('"abi_probe__srv__WidthService_Request_native_copy_field_values"', self.srv_cs)
        for cs_source in (self.msg_cs, self.srv_cs):
            # A long double field must never be filled by Marshal.Copy from native storage.
            self.assertNotRegex(cs_source, r"Marshal\.Copy\(pArr, (Long_double|Bounded_long_double|Values)\w*,")

    def test_char_arrays_are_copied_through_bytes(self):
        for cs_source in (self.msg_cs, self.srv_cs):
            self.assertNotRegex(cs_source, r"Marshal\.Copy\(pArr, (Char|Chars)\w*,")
            self.assertRegex(cs_source, r"byte\[\] __Char\w* = new byte\[arraySize\];")
            self.assertRegex(cs_source, r"Marshal\.Copy\(pArr, __Char\w*, start, arraySize\);")
            self.assertRegex(cs_source, r"= \(char\)\(__Char\w*\[i\]\);")


if __name__ == "__main__":
    unittest.main()
