Vendored from https://github.com/Akeit0/YukataScript (MIT), Assets/YS/Runtime.
Patches (IL2CPP in Unity 6000.3 crashes on function-pointer array fields):
- VirtualMachine.InstructionArray and DelegateLibrary.DelegatePtrArray stored as IntPtr[] and cast to delegate* at call sites.
- DelegateLibrary.Add(MethodData, delegate*<void>) now stores the pointer (original bug).
