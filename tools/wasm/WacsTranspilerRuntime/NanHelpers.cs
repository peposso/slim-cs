// Copyright 2025 Kelvin Nishikawa
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
// Extracted from Wacs.Transpiler.Lib (see NOTICE.md).

using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Wacs.Core.Instructions;
using Wacs.Core.Instructions.Numeric;
using Wacs.Core.Utilities;
using WasmOpCode = Wacs.Core.OpCodes.OpCode;
namespace Wacs.Transpiler.AOT.Emitters
{
public static class NanHelpers
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float CanonicalizeF32(float v)
        {
            if (!float.IsNaN(v)) return v;
            // Set quiet bit (bit 22) via memory reinterpret to avoid FPU canonicalization
            var span = MemoryMarshal.CreateSpan(ref v, 1);
            var bits = MemoryMarshal.Cast<float, int>(span);
            bits[0] |= 0x00400000; // set quiet NaN bit
            return v;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double CanonicalizeF64(double v)
        {
            if (!double.IsNaN(v)) return v;
            var span = MemoryMarshal.CreateSpan(ref v, 1);
            var bits = MemoryMarshal.Cast<double, long>(span);
            bits[0] |= 0x0008000000000000L; // set quiet NaN bit
            return v;
        }
    }
}
