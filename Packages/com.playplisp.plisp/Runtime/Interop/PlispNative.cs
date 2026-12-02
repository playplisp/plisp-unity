// The C API of p'lisp (plisp.h and plisp_nrepl.h in the p'lisp repo), as P/Invoke declarations. Nothing
// here is Unity-specific, so the .NET tests compile this file as it is.
using System;
using System.Runtime.InteropServices;

namespace PLisp.Interop
{
    /// <summary>IL2CPP needs native callbacks marked with an attribute of this name.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class MonoPInvokeCallbackAttribute : Attribute
    {
        public MonoPInvokeCallbackAttribute(Type type) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PlispConfig
    {
        public uint StepBudget;
        public UIntPtr HeapCap;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int PlispFn(IntPtr p, IntPtr args, UIntPtr nargs, IntPtr outVal, IntPtr userdata);

    public static class Status
    {
        public const int Ok = 0, Error = 1, Steps = 2, Interrupted = 3, NoMem = 4, BadHandle = 5, Panic = 6;
    }

    public static class Kind
    {
        public const int Nil = 0, Bool = 1, Int = 2, String = 3, Keyword = 4, Symbol = 5, Vector = 6, Map = 7,
            Other = 8, Double = 9;
    }

    public static class PlispNative
    {
#if (UNITY_IOS || UNITY_WEBGL) && !UNITY_EDITOR
        const string Lib = "__Internal";
#else
        const string Lib = "plisp_capi";
#endif
        const CallingConvention C = CallingConvention.Cdecl;

        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_open(ref PlispConfig cfg, out IntPtr p);
        [DllImport(Lib, CallingConvention = C)] public static extern void plisp_free(IntPtr p);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_eval(IntPtr p, byte[] src, UIntPtr len, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_call(IntPtr p, uint fn, uint[] args, UIntPtr nargs, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern IntPtr plisp_error(IntPtr p);
        [DllImport(Lib, CallingConvention = C)] public static extern void plisp_set_error(IntPtr p, byte[] msg, UIntPtr len);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_register(IntPtr p, byte[] ns, byte[] name, PlispFn fn, IntPtr userdata);
        [DllImport(Lib, CallingConvention = C)] public static extern uint plisp_frame_push(IntPtr p);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_frame_pop(IntPtr p, uint frame);

        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_bool(IntPtr p, [MarshalAs(UnmanagedType.I1)] bool b, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_int(IntPtr p, long i, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_double(IntPtr p, double d, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_doubles(IntPtr p, double[] xs, UIntPtr n, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_string(IntPtr p, byte[] s, UIntPtr len, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_keyword(IntPtr p, byte[] s, UIntPtr len, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_symbol(IntPtr p, byte[] s, UIntPtr len, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_vector(IntPtr p, uint[] items, UIntPtr n, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_map(IntPtr p, uint[] kvs, UIntPtr npairs, out uint val);

        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_kind_of(IntPtr p, uint v, out int kind);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_to_bool(IntPtr p, uint v, [MarshalAs(UnmanagedType.I1)] out bool b);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_to_int(IntPtr p, uint v, out long i);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_to_double(IntPtr p, uint v, out double d);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_to_doubles(IntPtr p, uint v, double[] buf, UIntPtr cap, out UIntPtr n);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_to_string(IntPtr p, uint v, byte[] buf, UIntPtr cap, out UIntPtr len);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_to_name(IntPtr p, uint v, byte[] buf, UIntPtr cap, out UIntPtr len);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_count(IntPtr p, uint coll, out UIntPtr n);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_nth(IntPtr p, uint vec, UIntPtr i, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_get(IntPtr p, uint map, uint key, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_entry(IntPtr p, uint map, UIntPtr i, out uint key, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_read_edn(IntPtr p, byte[] s, UIntPtr len, out uint val);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_print_edn(IntPtr p, uint v, byte[] buf, UIntPtr cap, out UIntPtr len);

        // plisp_nrepl.h: present in the batch 2 C library only. Callers catch EntryPointNotFoundException.
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_nrepl_start(IntPtr p, ushort port, out IntPtr n);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_nrepl_port(IntPtr n, out ushort port);
        [DllImport(Lib, CallingConvention = C)] public static extern int plisp_nrepl_poll(IntPtr n, uint waitMs);
        [DllImport(Lib, CallingConvention = C)] public static extern void plisp_nrepl_stop(IntPtr n);
    }
}
