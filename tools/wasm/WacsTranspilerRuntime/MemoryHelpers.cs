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
using Wacs.Core.Runtime;
using Wacs.Core.Runtime.Types;
using Wacs.Core.Types;
using WasmOpCode = Wacs.Core.OpCodes.OpCode;
namespace Wacs.Transpiler.AOT.Emitters
{
public static class MemoryHelpers
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void BoundsCheck(MemoryInstance mem, long ea, int width)
        {
            if (ea < 0 || ea + width > (long)mem.ByteLength)
                throw new TrapException("out of bounds memory access");
        }

        // === i32 loads ===
        public static int LoadI32(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            return Unsafe.ReadUnaligned<int>(ref mem.RefAs<byte>((nuint)ea));
        }

        public static int LoadI32_8S(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            return (sbyte)mem.AsSpan((nuint)ea, 1)[0];
        }

        public static int LoadI32_8U(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            return mem.AsSpan((nuint)ea, 1)[0];
        }

        public static int LoadI32_16S(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            return Unsafe.ReadUnaligned<short>(ref mem.RefAs<byte>((nuint)ea));
        }

        public static int LoadI32_16U(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            return Unsafe.ReadUnaligned<ushort>(ref mem.RefAs<byte>((nuint)ea));
        }

        // === i64 loads ===
        public static long LoadI64(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            return Unsafe.ReadUnaligned<long>(ref mem.RefAs<byte>((nuint)ea));
        }

        public static long LoadI64_8S(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            return (sbyte)mem.AsSpan((nuint)ea, 1)[0];
        }

        public static long LoadI64_8U(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            return mem.AsSpan((nuint)ea, 1)[0];
        }

        public static long LoadI64_16S(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            return Unsafe.ReadUnaligned<short>(ref mem.RefAs<byte>((nuint)ea));
        }

        public static long LoadI64_16U(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            return Unsafe.ReadUnaligned<ushort>(ref mem.RefAs<byte>((nuint)ea));
        }

        public static long LoadI64_32S(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            return Unsafe.ReadUnaligned<int>(ref mem.RefAs<byte>((nuint)ea));
        }

        public static long LoadI64_32U(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            return (uint)Unsafe.ReadUnaligned<int>(ref mem.RefAs<byte>((nuint)ea));
        }

        // === float loads ===
        public static float LoadF32(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            return Unsafe.ReadUnaligned<float>(ref mem.RefAs<byte>((nuint)ea));
        }

        public static double LoadF64(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            return Unsafe.ReadUnaligned<double>(ref mem.RefAs<byte>((nuint)ea));
        }

        // === i32 stores ===
        public static void StoreI32(MemoryInstance mem, int addr, long offset, int value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), value);
        }

        public static void StoreI32_8(MemoryInstance mem, int addr, long offset, int value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            mem.AsSpan((nuint)ea, 1)[0] = (byte)value;
        }

        public static void StoreI32_16(MemoryInstance mem, int addr, long offset, int value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), (short)value);
        }

        // === i64 stores ===
        public static void StoreI64(MemoryInstance mem, int addr, long offset, long value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), value);
        }

        public static void StoreI64_8(MemoryInstance mem, int addr, long offset, long value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            mem.AsSpan((nuint)ea, 1)[0] = (byte)value;
        }

        public static void StoreI64_16(MemoryInstance mem, int addr, long offset, long value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), (short)value);
        }

        public static void StoreI64_32(MemoryInstance mem, int addr, long offset, long value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), (int)value);
        }

        // === float stores ===
        public static void StoreF32(MemoryInstance mem, int addr, long offset, float value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), value);
        }

        public static void StoreF64(MemoryInstance mem, int addr, long offset, double value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), value);
        }

        // ================================================================
        // SIMD memory operations
        // ================================================================

        // v128.load: load 16 bytes
        public static V128 LoadV128(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 16);
            return Unsafe.ReadUnaligned<V128>(ref mem.RefAs<byte>((nuint)ea));
        }

        // v128.store: store 16 bytes
        public static void StoreV128(MemoryInstance mem, int addr, long offset, V128 value)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 16);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), value);
        }

        // v128.load8x8_s: load 8 bytes, sign-extend each to i16
        public static V128 LoadV128_8x8S(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            return new V128(
                (short)(sbyte)mem.AsSpan((nuint)ea, 1)[0], (short)(sbyte)mem.AsSpan((nuint)ea+1, 1)[0],
                (short)(sbyte)mem.AsSpan((nuint)ea+2, 1)[0], (short)(sbyte)mem.AsSpan((nuint)ea+3, 1)[0],
                (short)(sbyte)mem.AsSpan((nuint)ea+4, 1)[0], (short)(sbyte)mem.AsSpan((nuint)ea+5, 1)[0],
                (short)(sbyte)mem.AsSpan((nuint)ea+6, 1)[0], (short)(sbyte)mem.AsSpan((nuint)ea+7, 1)[0]);
        }

        // v128.load8x8_u: load 8 bytes, zero-extend each to i16
        public static V128 LoadV128_8x8U(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            return new V128(
                (short)mem.AsSpan((nuint)ea, 1)[0], (short)mem.AsSpan((nuint)ea+1, 1)[0],
                (short)mem.AsSpan((nuint)ea+2, 1)[0], (short)mem.AsSpan((nuint)ea+3, 1)[0],
                (short)mem.AsSpan((nuint)ea+4, 1)[0], (short)mem.AsSpan((nuint)ea+5, 1)[0],
                (short)mem.AsSpan((nuint)ea+6, 1)[0], (short)mem.AsSpan((nuint)ea+7, 1)[0]);
        }

        // v128.load16x4_s: load 8 bytes as 4 i16, sign-extend to i32
        public static V128 LoadV128_16x4S(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            return new V128(
                (int)Unsafe.ReadUnaligned<short>(ref mem.RefAs<byte>((nuint)ea)),
                (int)Unsafe.ReadUnaligned<short>(ref mem.AsSpan((nuint)ea+2, 1)[0]),
                (int)Unsafe.ReadUnaligned<short>(ref mem.AsSpan((nuint)ea+4, 1)[0]),
                (int)Unsafe.ReadUnaligned<short>(ref mem.AsSpan((nuint)ea+6, 1)[0]));
        }

        // v128.load16x4_u
        public static V128 LoadV128_16x4U(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            return new V128(
                (int)Unsafe.ReadUnaligned<ushort>(ref mem.RefAs<byte>((nuint)ea)),
                (int)Unsafe.ReadUnaligned<ushort>(ref mem.AsSpan((nuint)ea+2, 1)[0]),
                (int)Unsafe.ReadUnaligned<ushort>(ref mem.AsSpan((nuint)ea+4, 1)[0]),
                (int)Unsafe.ReadUnaligned<ushort>(ref mem.AsSpan((nuint)ea+6, 1)[0]));
        }

        // v128.load32x2_s: load 8 bytes as 2 i32, sign-extend to i64
        public static V128 LoadV128_32x2S(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            return new V128(
                (long)Unsafe.ReadUnaligned<int>(ref mem.RefAs<byte>((nuint)ea)),
                (long)Unsafe.ReadUnaligned<int>(ref mem.AsSpan((nuint)ea+4, 1)[0]));
        }

        // v128.load32x2_u
        public static V128 LoadV128_32x2U(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            return new V128(
                (long)(uint)Unsafe.ReadUnaligned<int>(ref mem.RefAs<byte>((nuint)ea)),
                (long)(uint)Unsafe.ReadUnaligned<int>(ref mem.AsSpan((nuint)ea+4, 1)[0]));
        }

        // v128.load8_splat
        public static V128 LoadV128_8Splat(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            byte v = mem.AsSpan((nuint)ea, 1)[0];
            return new V128(v,v,v,v,v,v,v,v,v,v,v,v,v,v,v,v);
        }

        // v128.load16_splat
        public static V128 LoadV128_16Splat(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            ushort v = Unsafe.ReadUnaligned<ushort>(ref mem.RefAs<byte>((nuint)ea));
            return new V128(v,v,v,v,v,v,v,v);
        }

        // v128.load32_splat
        public static V128 LoadV128_32Splat(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            uint v = Unsafe.ReadUnaligned<uint>(ref mem.RefAs<byte>((nuint)ea));
            return new V128(v,v,v,v);
        }

        // v128.load64_splat
        public static V128 LoadV128_64Splat(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            ulong v = Unsafe.ReadUnaligned<ulong>(ref mem.RefAs<byte>((nuint)ea));
            return new V128(v,v);
        }

        // v128.load32_zero: load 4 bytes into lane 0, rest zero
        public static V128 LoadV128_32Zero(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            uint v = Unsafe.ReadUnaligned<uint>(ref mem.RefAs<byte>((nuint)ea));
            return new V128(v, 0u, 0u, 0u);
        }

        // v128.load64_zero: load 8 bytes into lane 0, rest zero
        public static V128 LoadV128_64Zero(MemoryInstance mem, int addr, long offset)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            ulong v = Unsafe.ReadUnaligned<ulong>(ref mem.RefAs<byte>((nuint)ea));
            return new V128(v, 0UL);
        }

        // v128.loadN_lane: load N bits from memory into a lane of existing v128
        public static V128 LoadV128_8Lane(MemoryInstance mem, int addr, long offset, V128 vec, byte lane)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            MV128 result = vec;
            result[(byte)lane] = mem.AsSpan((nuint)ea, 1)[0];
            return result;
        }

        public static V128 LoadV128_16Lane(MemoryInstance mem, int addr, long offset, V128 vec, byte lane)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            MV128 result = vec;
            result[(ushort)lane] = Unsafe.ReadUnaligned<ushort>(ref mem.RefAs<byte>((nuint)ea));
            return result;
        }

        public static V128 LoadV128_32Lane(MemoryInstance mem, int addr, long offset, V128 vec, byte lane)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            MV128 result = vec;
            result[(uint)lane] = Unsafe.ReadUnaligned<uint>(ref mem.RefAs<byte>((nuint)ea));
            return result;
        }

        public static V128 LoadV128_64Lane(MemoryInstance mem, int addr, long offset, V128 vec, byte lane)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            MV128 result = vec;
            result[(ulong)lane] = Unsafe.ReadUnaligned<ulong>(ref mem.RefAs<byte>((nuint)ea));
            return result;
        }

        // v128.storeN_lane: store a lane to memory
        public static void StoreV128_8Lane(MemoryInstance mem, int addr, long offset, V128 vec, byte lane)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 1);
            mem.AsSpan((nuint)ea, 1)[0] = vec[(byte)lane];
        }

        public static void StoreV128_16Lane(MemoryInstance mem, int addr, long offset, V128 vec, byte lane)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 2);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), vec[(ushort)lane]);
        }

        public static void StoreV128_32Lane(MemoryInstance mem, int addr, long offset, V128 vec, byte lane)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 4);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), vec[(uint)lane]);
        }

        public static void StoreV128_64Lane(MemoryInstance mem, int addr, long offset, V128 vec, byte lane)
        {
            long ea = (uint)addr + offset;
            BoundsCheck(mem, ea, 8);
            Unsafe.WriteUnaligned(ref mem.RefAs<byte>((nuint)ea), vec[(ulong)lane]);
        }

        // === memory.grow ===
        public static int MemoryGrow(ThinContext ctx, int memIdx, int deltaPages)
        {
            // Both framework and standalone use MemoryInstance.Grow() —
            // it resizes Data in place, visible to all sharing modules.
            var memInst = ctx.Memories[memIdx];
            long oldSize = memInst.Size;

            if (deltaPages < 0) return -1;
            if (deltaPages == 0) return (int)oldSize;

            if (!memInst.Grow(deltaPages))
                return -1;
            return (int)oldSize;
        }
    }
}
