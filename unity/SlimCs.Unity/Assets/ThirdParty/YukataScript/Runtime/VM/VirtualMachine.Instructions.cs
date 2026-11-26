#if !UNITY_EDITOR&&ENABLE_IL2CPP
#define AOT
#endif


using System;

namespace YS.VM {
    public enum Instructions:byte {
        Action,
        Action1,
        Action2,
        Action3,
        Action4,
        Action5,
        Action6,
        MethodInfoInvoke,
        Copy,
        Read8,
        Read16,
        Read32,
        Read64,
        CopyObject,
        IsNull,
        Return,
        Break,
        BreakIf,
        Continue,
        InfiniteLoop,
        ForEach,
        If,
        IfElse,
        Else,
        AwaitableVoidPattern,
        CustomAwaiter,
        IntRange,
        IntArithmetic,
        FloatArithmetic,
        DoubleArithmetic,
        Boxing,
        IntToFloat,
        IntToDouble,
        FloatToDouble,
    }
    public unsafe partial  class VirtualMachine {
        static IntPtr[] InstructionArray; // SlimCs patch: was delegate*<VirtualMachine, void>[] (IL2CPP 6000.3 crashes on fn-ptr array fields)

        static VirtualMachine() {
            InitInstructions();
        }
        static void InitInstructions() {
#if AOT
            InstructionArray=new IntPtr[] {
                (IntPtr)(delegate*<VirtualMachine, void>)&Action,
                (IntPtr)(delegate*<VirtualMachine, void>)&Action1,
                (IntPtr)(delegate*<VirtualMachine, void>)&Action2,
                (IntPtr)(delegate*<VirtualMachine, void>)&Action3,
                (IntPtr)(delegate*<VirtualMachine, void>)&Action4,
                (IntPtr)(delegate*<VirtualMachine, void>)&Action5,
                (IntPtr)(delegate*<VirtualMachine, void>)&Action6,
                (IntPtr)(delegate*<VirtualMachine, void>)&MethodInfoInvoke,
                (IntPtr)(delegate*<VirtualMachine, void>)&Copy,
                (IntPtr)(delegate*<VirtualMachine, void>)&Read8,
                (IntPtr)(delegate*<VirtualMachine, void>)&Read16,
                (IntPtr)(delegate*<VirtualMachine, void>)&Read32,
                (IntPtr)(delegate*<VirtualMachine, void>)&Read64,
                (IntPtr)(delegate*<VirtualMachine, void>)&CopyObject,
                (IntPtr)(delegate*<VirtualMachine, void>)&IsNull,
                (IntPtr)(delegate*<VirtualMachine, void>)&Return,
                (IntPtr)(delegate*<VirtualMachine, void>)&Break,
                (IntPtr)(delegate*<VirtualMachine, void>)&BreakIf,
                (IntPtr)(delegate*<VirtualMachine, void>)&Continue,
                (IntPtr)(delegate*<VirtualMachine, void>)&InfiniteLoop,
                (IntPtr)(delegate*<VirtualMachine, void>)&ForEach,
                (IntPtr)(delegate*<VirtualMachine, void>)&If,
                (IntPtr)(delegate*<VirtualMachine, void>)&IfElse,
                (IntPtr)(delegate*<VirtualMachine, void>)&Else,
                (IntPtr)(delegate*<VirtualMachine, void>)&AwaitableVoidPattern,
                (IntPtr)(delegate*<VirtualMachine, void>)&CustomAwaiter,
                (IntPtr)(delegate*<VirtualMachine, void>)&IntRange,
                (IntPtr)(delegate*<VirtualMachine, void>)&IntArithmetic,
                (IntPtr)(delegate*<VirtualMachine, void>)&FloatArithmetic,
                (IntPtr)(delegate*<VirtualMachine, void>)&DoubleArithmetic,
                (IntPtr)(delegate*<VirtualMachine, void>)&Boxing,
                (IntPtr)(delegate*<VirtualMachine, void>)&IntToFloat,
                (IntPtr)(delegate*<VirtualMachine, void>)&IntToDouble,
                (IntPtr)(delegate*<VirtualMachine, void>)&FloatToDouble,
            };
#else
             InstructionArray=new IntPtr[] {
                (IntPtr)GetFunctionPtr(Action),
                (IntPtr)GetFunctionPtr(Action1),
                (IntPtr)GetFunctionPtr(Action2),
                (IntPtr)GetFunctionPtr(Action3),
                (IntPtr)GetFunctionPtr(Action4),
                (IntPtr)GetFunctionPtr(Action5),
                (IntPtr)GetFunctionPtr(Action6),
                (IntPtr)GetFunctionPtr(MethodInfoInvoke),
                (IntPtr)GetFunctionPtr(Copy),
                (IntPtr)GetFunctionPtr(Read8),
                (IntPtr)GetFunctionPtr(Read16),
                (IntPtr)GetFunctionPtr(Read32),
                (IntPtr)GetFunctionPtr(Read64),
                (IntPtr)GetFunctionPtr(CopyObject),
                (IntPtr)GetFunctionPtr(IsNull),
                (IntPtr)GetFunctionPtr(Return),
                (IntPtr)GetFunctionPtr(Break),
                (IntPtr)GetFunctionPtr(BreakIf),
                (IntPtr)GetFunctionPtr(Continue),
                (IntPtr)GetFunctionPtr(InfiniteLoop),
                (IntPtr)GetFunctionPtr(ForEach),
                (IntPtr)GetFunctionPtr(If),
                (IntPtr)GetFunctionPtr(IfElse),
                (IntPtr)GetFunctionPtr(Else),
                (IntPtr)GetFunctionPtr(AwaitableVoidPattern),
                (IntPtr)GetFunctionPtr(CustomAwaiter),
                (IntPtr)GetFunctionPtr(IntRange),
                (IntPtr)GetFunctionPtr(IntArithmetic),
                (IntPtr)GetFunctionPtr(FloatArithmetic),
                (IntPtr)GetFunctionPtr(DoubleArithmetic),
                (IntPtr)GetFunctionPtr(Boxing),
                (IntPtr)GetFunctionPtr(IntToFloat),
                (IntPtr)GetFunctionPtr(IntToDouble),
                 (IntPtr)GetFunctionPtr(FloatToDouble),
            };
#endif
        }
        /// <summary>
        /// This method is to avoid to get slower function pointer on mono.
        /// </summary>
        /// <param name="action"></param>
        /// <returns></returns>
        static delegate*<VirtualMachine, void> GetFunctionPtr(Action<VirtualMachine> action) {
            return (delegate*<VirtualMachine, void>)action.Method.MethodHandle.GetFunctionPointer();
        }

    }
}