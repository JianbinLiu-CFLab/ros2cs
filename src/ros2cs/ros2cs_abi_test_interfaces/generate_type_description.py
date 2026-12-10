# Copyright (c) 2026 Jianbin Liu.
# SPDX-License-Identifier: Apache-2.0

import argparse

from rosidl_generator_type_description import FIELD_VALUE_TYPE_NAMES, generate_type_hash


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--generator-arguments-file', required=True)
    args = parser.parse_args()

    # Some ROSIDL versions bind LONG_DOUBLE to 'long', while the parser emits 'long double'.
    FIELD_VALUE_TYPE_NAMES.setdefault('long double', 'FIELD_TYPE_LONG_DOUBLE')
    generate_type_hash(args.generator_arguments_file)
