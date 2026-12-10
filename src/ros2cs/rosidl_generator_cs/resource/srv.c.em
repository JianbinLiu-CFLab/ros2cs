@#######################################################################
@# Derived from RobotecAI rosidl_generator_cs templates, Apache-2.0.
@# Modifications Copyright (c) 2026 Jianbin Liu.
@#
@# Modifications by Jianbin Liu:
@#  - Audited generated service struct C template metadata for Jazzy generator maintenance.
@#  - Returned string assignment results so managed writes can reject null or failed assignments.
@#  - Exchanged long double fields as double with element-wise conversion instead of raw copies.
@#######################################################################
@#######################################################################
@# EmPy template for generating <srv>_s.c files
@#
@# Context:
@#  - package_name (string)
@#  - interface_path (Path relative to the directory named after the package)
@#  - service
@#  - message (IdlMessage, with structure containing names, types and members)
@#  - idl_type_to_c, value_to_c, idl_structure_type_to_c_typename - converting names, types and values from idl to c
@#######################################################################
@{
from rosidl_generator_c import idl_type_to_c
from rosidl_generator_c import idl_structure_type_to_c_typename
from rosidl_cmake import convert_camel_case_to_lower_case_underscore
from rosidl_parser.definition import BasicType
from rosidl_parser.definition import NamespacedType
from rosidl_parser.definition import NamedType
from rosidl_parser.definition import AbstractGenericString
from rosidl_parser.definition import AbstractString
from rosidl_parser.definition import AbstractWString
from rosidl_parser.definition import AbstractNestedType
from rosidl_parser.definition import AbstractSequence
from rosidl_parser.definition import Array
from rosidl_parser.definition import BoundedSequence
}@

@{
msg_typename = idl_structure_type_to_c_typename(message.structure.namespaced_type)
service_req = service.namespaced_type.name + "_Request"
include_path = "/".join(include_parts)
have_not_included_string = True
have_not_included_arrays = True
have_not_included_wstring = True

# EmPy evaluates these helpers without the template locals, so bind their dependencies as defaults.
def is_long_double(type_, _basic_type=BasicType):
    return isinstance(type_, _basic_type) and type_.typename == 'long double'

def c_bridge_type(type_, _is_long_double=is_long_double, _get_c_type=get_c_type, _basic_type=BasicType):
    # .NET has no long double, so bridge functions exchange long double values as double.
    if isinstance(type_, _basic_type) and type_.typename == 'char':
        return 'uint8_t'
    return 'double' if _is_long_double(type_) else _get_c_type(type_)
}@

#include <stdlib.h>
#include <stdio.h>
#include <assert.h>
#include <limits.h>
#include <stdbool.h>
#include <stdint.h>
#include <string.h>

#include <@(include_path).h>
#include <rosidl_runtime_c/visibility_control.h>

@[for member in message.structure.members]@
@[  if (isinstance(member.type, AbstractString) or \
       (isinstance(member.type, AbstractNestedType) and isinstance(member.type.value_type, AbstractString))) \
       and have_not_included_string]@
@{have_not_included_string = False}@
#include <rosidl_runtime_c/string.h>
#include <rosidl_runtime_c/string_functions.h>
@[  elif (isinstance(member.type, AbstractWString) or \
         (isinstance(member.type, AbstractNestedType) and isinstance(member.type.value_type, AbstractWString))) \
         and have_not_included_wstring]@
@{have_not_included_wstring = False}@
#include <rosidl_runtime_c/u16string.h>
#include <rosidl_runtime_c/u16string_functions.h>
@[  elif isinstance(member.type, AbstractNestedType) and \
         isinstance(member.type.value_type, BasicType) and have_not_included_arrays]@
@{have_not_included_arrays = False}@
#include <rosidl_runtime_c/primitives_sequence.h>
#include <rosidl_runtime_c/primitives_sequence_functions.h>
@[  elif isinstance(member.type, AbstractNestedType) and \
         isinstance(member.type.value_type, (NamedType, NamespacedType))]@
#include <@("/".join(member.type.value_type.namespaces))/detail/@(convert_camel_case_to_lower_case_underscore(member.type.value_type.name))__functions.h>
@[  end if]@
@[end for]@

@[for member in message.structure.members]@
@[  if isinstance(member.type, BasicType) or isinstance(member.type, AbstractGenericString)]@
ROSIDL_GENERATOR_C_EXPORT
@(c_bridge_type(member.type)) @(msg_typename)_native_read_field_@(member.name)(void *message_handle)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
@[    if  isinstance(member.type, AbstractGenericString)]@
  // Returned string pointers are borrowed and valid only until the field is written or the message is destroyed.
  return ros_message->@(member.name).data;
@[    else]@
  return ros_message->@(member.name);
@[    end if]@
}
@[  end if]@
@[end for]@


@[for member in message.structure.members]@
@[  if isinstance(member.type, BasicType) or isinstance(member.type, AbstractGenericString)]@
ROSIDL_GENERATOR_C_EXPORT
bool @(msg_typename)_native_write_field_@(member.name)(void *message_handle, @(c_bridge_type(member.type)) value)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
@[    if  isinstance(member.type, AbstractString)]@
  return rosidl_runtime_c__String__assign(
    &ros_message->@(member.name), value);
@[    elif isinstance(member.type, AbstractWString)]@
  return rosidl_runtime_c__U16String__assign(
    &ros_message->@(member.name), value);
@[    else]@
  ros_message->@(member.name) = value;
  return true;
@[    end if]@
}
@[  end if]@
@[end for]@

@[for member in message.structure.members]@
@[  if isinstance(member.type, AbstractNestedType) and isinstance(member.type.value_type, BasicType)]@
ROSIDL_GENERATOR_C_EXPORT
bool @(msg_typename)_native_write_field_@(member.name)(@(c_bridge_type(member.type.value_type)) *value, int size, void *message_handle)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
  if (size < 0)
    return false;
@[    if isinstance(member.type, Array)]@
  if (size != @(member.type.size))
    return false;
  @(get_c_type(member.type.value_type)) *dest = ros_message->@(member.name);
@[    elif isinstance(member.type, AbstractSequence)]@
@[      if isinstance(member.type, BoundedSequence)]@
  if ((size_t)size > @(member.type.maximum_size))
    return false;
@[      end if]@
  size_t previous_sequence_size = ros_message->@(member.name).size;
  size_t previous_sequence_capacity = ros_message->@(member.name).capacity;
  bool size_changed = previous_sequence_size != (size_t)size;
  if (size_changed && previous_sequence_capacity != 0)
  {
    // Supports reusing the same native message by releasing the old sequence before reinitializing.
    rosidl_runtime_c__@(get_primitive_sequence_name(member.type.value_type))__Sequence__fini(&ros_message->@(member.name));
  }
  if (size_changed)
  {
    if (size == 0)
    {
      ros_message->@(member.name).data = NULL;
      ros_message->@(member.name).size = 0;
      ros_message->@(member.name).capacity = 0;
    }
    else if (!rosidl_runtime_c__@(get_primitive_sequence_name(member.type.value_type))__Sequence__init(&ros_message->@(member.name), size))
      return false;
  }
  @(get_c_type(member.type.value_type)) *dest = ros_message->@(member.name).data;
@[    end if]@
  if (size == 0)
    return true;
@[    if is_long_double(member.type.value_type)]@
  // Managed values are double; convert each element instead of copying a narrower buffer.
  for (int i = 0; i < size; ++i)
    dest[i] = (long double)value[i];
@[    else]@
  memcpy(dest, value, sizeof(@(get_c_type(member.type.value_type)))*size);
@[    end if]@
  return true;
}
@[  end if]@
@[end for]@

@[for member in message.structure.members]@
@[  if isinstance(member.type, AbstractNestedType) and isinstance(member.type.value_type, BasicType)]@
ROSIDL_GENERATOR_C_EXPORT
@(get_c_type(member.type.value_type)) *@(msg_typename)_native_read_field_@(member.name)(int *size, void *message_handle)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
@[    if isinstance(member.type, Array)]@
  *size = @(member.type.size);
  return ros_message->@(member.name);
@[    elif isinstance(member.type, AbstractSequence)]@
  if (ros_message->@(member.name).size > INT_MAX)
  {
    *size = -1;
    return NULL;
  }
  *size = (int)ros_message->@(member.name).size;
  return ros_message->@(member.name).data;
@[    end if]@
}
@[    if is_long_double(member.type.value_type)]@

// Managed code cannot read long double storage directly; copy it out element by element as double.
ROSIDL_GENERATOR_C_EXPORT
bool @(msg_typename)_native_copy_field_@(member.name)(double *values, int size, void *message_handle)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
@[      if isinstance(member.type, Array)]@
  if (size != @(member.type.size))
    return false;
  const long double *source = ros_message->@(member.name);
@[      elif isinstance(member.type, AbstractSequence)]@
  if (size < 0 || (size_t)size != ros_message->@(member.name).size)
    return false;
  const long double *source = ros_message->@(member.name).data;
@[      end if]@
  for (int i = 0; i < size; ++i)
    values[i] = (double)source[i];
  return true;
}
@[    end if]@
@[  end if]@
@[end for]@

@[for member in message.structure.members]@
@[  if isinstance(member.type, AbstractNestedType) and isinstance(member.type.value_type, AbstractGenericString)]@
ROSIDL_GENERATOR_C_EXPORT
bool @(msg_typename)_native_write_field_@(member.name)(@(get_c_type(member.type.value_type)) value, int index, void *message_handle)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
@[    if isinstance(member.type, Array)]@
  if (index < 0 || index >= @(member.type.size))
      return false;
@[      if isinstance(member.type.value_type, AbstractString)]@
  return rosidl_runtime_c__String__assign(&ros_message->@(member.name)[index], value);
@[      elif isinstance(member.type.value_type, AbstractWString)]@
  return rosidl_runtime_c__U16String__assign(&ros_message->@(member.name)[index], value);
@[      end if]@
@[    elif isinstance(member.type, AbstractSequence)]@
  // Sequence element writes require @(msg_typename)_native_init_sequence_@(member.name) to run first.
  if (index < 0 || (size_t)index >= ros_message->@(member.name).size)
      return false;
@[      if isinstance(member.type.value_type, AbstractString)]@
  return rosidl_runtime_c__String__assign(&ros_message->@(member.name).data[index], value);
@[      elif isinstance(member.type.value_type, AbstractWString)]@
  return rosidl_runtime_c__U16String__assign(&ros_message->@(member.name).data[index], value);
@[      end if]@
@[    end if]@
}
@[  end if]@
@[end for]@

@[for member in message.structure.members]@
@[  if isinstance(member.type, AbstractNestedType) and isinstance(member.type.value_type, AbstractGenericString)]@
ROSIDL_GENERATOR_C_EXPORT
@(get_c_type(member.type.value_type)) @(msg_typename)_native_read_field_@(member.name)(int index, void *message_handle)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
@[    if isinstance(member.type, Array)]@
  if (index < 0 || index >= @(member.type.size))
      return NULL;
  // Returned string pointers are borrowed and valid only until the field is written or the message is destroyed.
  return ros_message->@(member.name)[index].data;
@[    elif isinstance(member.type, AbstractSequence)]@
  if (index < 0 || (size_t)index >= ros_message->@(member.name).size)
      return NULL;
  // Returned string pointers are borrowed and valid only until the field is written or the message is destroyed.
  return ros_message->@(member.name).data[index].data;
@[    end if]@
}
@[  end if]@
@[end for]@

@[for member in message.structure.members]@
@[if isinstance(member.type, (NamedType, NamespacedType))]
@{
n_type = get_c_type(member.type.name) if isinstance(member.type, NamedType) else idl_structure_type_to_c_typename(member.type)
}
ROSIDL_GENERATOR_C_EXPORT
void * @(msg_typename)_native_get_nested_message_handle_@(member.name)(void *message_handle)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
  @(n_type) *nested_message = &(ros_message->@(member.name));
  // Returned nested message pointers are borrowed from the parent message and must not be freed.
  return (void *)nested_message;
}
@[end if]@
@[end for]@

@[for member in message.structure.members]@
@[  if isinstance(member.type, AbstractNestedType) and isinstance(member.type.value_type, (NamedType, NamespacedType, AbstractGenericString))]@
@{
n_type = get_c_type(member.type.value_type.name) if isinstance(member.type.value_type, (NamedType)) else idl_structure_type_to_c_typename(member.type.value_type) if isinstance(member.type.value_type, NamespacedType) else idl_type_to_c(member.type.value_type)
}
@[    if isinstance(member.type.value_type, (NamedType, NamespacedType))]@
ROSIDL_GENERATOR_C_EXPORT
void * @(msg_typename)_native_get_nested_message_handle_@(member.name)(void *message_handle, int index)
{
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
@[    if isinstance(member.type, Array)]@
  if (index < 0 || index >= @(member.type.size))
    return NULL;
  @(n_type) *nested_message = &(ros_message->@(member.name)[index]);
@[    elif isinstance(member.type, AbstractSequence)]@
  if (index < 0 || (size_t)index >= ros_message->@(member.name).size)
    return NULL;
  @(n_type) *nested_message = &(ros_message->@(member.name).data[index]);
@[    end if]@
  // Returned nested message pointers are borrowed from the parent message and must not be freed.
  return (void *)nested_message;
}
@[    end if]@

ROSIDL_GENERATOR_C_EXPORT
int @(msg_typename)_native_get_array_size_@(member.name)(void *message_handle)
{
@[    if isinstance(member.type, Array)]@
  (void)message_handle;  // Fixed-size arrays do not need the parent handle to report their IDL size.
  return @(member.type.size);
@[    elif isinstance(member.type, AbstractSequence)]@
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
  if (ros_message->@(member.name).size > INT_MAX)
    return -1;
  return (int)ros_message->@(member.name).size;
@[    end if]@
}

ROSIDL_GENERATOR_C_EXPORT
bool @(msg_typename)_native_init_sequence_@(member.name)(void *message_handle, int size)
{
  if (size < 0)
    return false;
@[    if isinstance(member.type, Array)]@
  // Arrays are fixed-size in IDL; the managed template still calls this for a uniform write path.
  (void)message_handle;
  if (size != @(member.type.size))
    return false;
  return true;
@[    else]@
  @(msg_typename) *ros_message = (@(msg_typename) *)message_handle;
@[      if isinstance(member.type, BoundedSequence)]@
  if ((size_t)size > @(member.type.maximum_size))
    return false;
@[      end if]@
  size_t previous_sequence_size = ros_message->@(member.name).size;
  size_t previous_sequence_capacity = ros_message->@(member.name).capacity;
  bool size_changed = previous_sequence_size != (size_t)size;
  if (size_changed && previous_sequence_capacity != 0)
  {
    @(n_type)__Sequence__fini(&ros_message->@(member.name)); // Supports same message reuse.
  }
  if (size_changed)
  {
    if (size == 0)
    {
      ros_message->@(member.name).data = NULL;
      ros_message->@(member.name).size = 0;
      ros_message->@(member.name).capacity = 0;
    }
    else if (!@(n_type)__Sequence__init(&ros_message->@(member.name), size))
      return false;
  }
  return true;
@[    end if]@
}
@[  end if]@
@[end for]@

