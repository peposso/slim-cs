using UnityEngine;
using UnityEngine.Scripting;

namespace SlimCs.PerfTests
{
    /// <summary>
    /// Delegate-strategy invoker instantiations the Vector3 workload uses. Referencing them here makes IL2CPP
    /// compile specialized code; without it they run as fully-shared generics. Never executed.
    /// </summary>
    [Preserve]
    static class AotHints
    {
        [Preserve]
        static void Hints()
        {
            AotHint.SF2<Vector3, Vector3, Vector3>(); // op_Addition
            AotHint.SF2<Vector3, float, Vector3>();   // op_Multiply(Vector3, float)
            AotHint.SF0<Vector3>();                   // get_zero
            // method-pointer invokers, shape-shared (SlimBindings.ShareInvokerShapes, default): also cover DlcVec
            AotHint.PSF2<SlimCs.Abi.F3, SlimCs.Abi.F3, SlimCs.Abi.F3>();
            AotHint.PSF2<SlimCs.Abi.F3, float, SlimCs.Abi.F3>();
            AotHint.PSF0<SlimCs.Abi.F3>();
            // method-pointer invokers, exact native type args (ShareInvokerShapes = false)
            AotHint.PSF2<Vector3, Vector3, Vector3>();
            AotHint.PSF2<Vector3, float, Vector3>();
            AotHint.PSF0<Vector3>();
            AotHint.PVA3<float, float, float>();      // Vector3..ctor(float, float, float)
        }
    }
}
