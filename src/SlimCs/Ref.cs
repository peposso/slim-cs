#if !SLIMCS // shared with the runtime: a script compiler uses the host's
namespace SlimCs
{
    /// <summary>The cell of a script function's `out` / `ref` parameter x (the parameter x`r; the body uses x`r.Value).
    /// The caller makes one per call and copies Value back after it (Compiler.ExpandRefArgs).</summary>
    public sealed class Ref<T>
    {
        public T Value = default!;
    }
}
#endif
