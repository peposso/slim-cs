using System;
using System.Collections.Generic;
using System.Reflection;

namespace SlimCs
{
    internal sealed partial class Compiler
    {
        /// <summary>
        /// List&lt;T&gt;.Count and list[i] (T 4 / 8 bytes or a reference) as VM ops reading the list's _size / _items fields at
        /// offsets measured once per list type; false (a regular call) when the layout cannot be found.
        /// ops: [dst, receiver].
        /// </summary>
        bool ListRead(MethodBase method, List<int> ops, int[] argOps)
        {
            var dt = method.DeclaringType;
            if (dt == null || !dt.IsGenericType || dt.GetGenericTypeDefinition() != typeof(List<>) || ops.Count != 2) return false;
            bool cnt = method.Name == "get_Count" && argOps.Length == 0;
            if (!cnt && !(method.Name == "get_Item" && argOps.Length == 1)) return false;
            var (items, size) = ListLayout(dt);
            if (size < 0) return false;
            if (cnt) { Emit(Op.LdListCnt, ops[0], ops[1], size); return true; }
            if (items < 0) return false;
            int op = ElemOps(dt.GetGenericArguments()[0]).Ld;
            op = op == Op.LdElem4 ? Op.LdList4 : op == Op.LdElem8 ? Op.LdList8 : op == Op.LdElemRef ? Op.LdListRef : -1;
            if (op < 0) return false;
            _code.Add(ExtOp(op)); _code.Add(ops[0]); _code.Add(ops[1]); _code.Add(argOps[0]); _code.Add(items); _code.Add(size);
            return true;
        }

        static readonly Dictionary<Type, (int, int)> ListLayouts = new Dictionary<Type, (int, int)>();

        internal static (int Items, int Size) ListLayout(Type lt)
        {
            lock (ListLayouts)
            {
                if (ListLayouts.TryGetValue(lt, out var r)) return r;
                return ListLayouts[lt] = ProbeList(lt);
            }
        }

        static (int, int) ProbeList(Type lt)
        {
#if SLIMCS
            return (-1, -1); // (no raw memory)
#else
            try
            {
                const BindingFlags f = BindingFlags.NonPublic | BindingFlags.Instance;
                var fi = lt.GetField("_items", f); var fs = lt.GetField("_size", f);
                if (fi == null || fs == null || fs.FieldType != typeof(int)) return (-1, -1);
                int size = SlimBindings.ClassFieldOffset(lt, fs);
                var l = Activator.CreateInstance(lt, 3)!;
                object arr = fi.GetValue(l)!;
                int items = SlimBindings.UnityFieldOffset(fi);
                ref byte p = ref Boxes.Payload(l);
                for (int i = 0; items < 0 && i < 64; i += IntPtr.Size)
                    if (ReferenceEquals(System.Runtime.CompilerServices.Unsafe.As<byte, object>(ref System.Runtime.CompilerServices.Unsafe.Add(ref p, i)), arr)) { items = i; break; }
                return (items, size);
            }
            catch (Exception) { return (-1, -1); }
#endif
        }
    }
}
