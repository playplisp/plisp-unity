// One p'lisp instance, over the C API. Unity-free, so the .NET tests compile it as it is.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace PLisp.Interop
{
    public class PlispException : Exception
    {
        public readonly int Status;
        public PlispException(int status, string message) : base(message) { Status = status; }
    }

    /// <summary>A host function: the instance, the argument handles; returns a handle.</summary>
    public delegate uint HostFunction(PlispInstance p, uint[] args);

    public sealed class PlispInstance : IDisposable
    {
        public IntPtr Ptr { get; private set; }
        public readonly ObjectTable Objects;

        /// <summary>How C# values that are not plain data become p'lisp values; null = not handled.</summary>
        public Func<PlispInstance, object, uint?> ExtraToVal;
        /// <summary>How p'lisp values become a C# value of a given type; null result = not handled.</summary>
        public Func<PlispInstance, uint, Type, (bool ok, object value)> ExtraFromVal;

        readonly List<GCHandle> pins = new List<GCHandle>();
        static readonly PlispFn Trampoline = OnHostCall; // kept alive for the life of the program

        public PlispInstance(uint stepBudget = 0, string idKeyword = "unity/id")
        {
            var cfg = new PlispConfig { StepBudget = stepBudget, HeapCap = UIntPtr.Zero };
            int st = PlispNative.plisp_open(ref cfg, out var p);
            if (st != Status.Ok || p == IntPtr.Zero) throw new PlispException(st, "p'lisp: could not open an instance");
            Ptr = p;
            Objects = new ObjectTable(idKeyword);
        }

        public bool Disposed => Ptr == IntPtr.Zero;

        public void Dispose()
        {
            if (Ptr == IntPtr.Zero) return;
            PlispNative.plisp_free(Ptr);
            Ptr = IntPtr.Zero;
            foreach (var h in pins) if (h.IsAllocated) h.Free();
            pins.Clear();
            Objects.Clear();
        }

        // ---- errors -----------------------------------------------------------------------------------

        public string LastError()
        {
            var s = PlispNative.plisp_error(Ptr);
            return s == IntPtr.Zero ? "" : PtrToUtf8(s);
        }

        static string PtrToUtf8(IntPtr s)
        {
            int n = 0;
            while (Marshal.ReadByte(s, n) != 0) n++;
            var b = new byte[n];
            Marshal.Copy(s, b, 0, n);
            return Encoding.UTF8.GetString(b);
        }

        void Check(int st, string what)
        {
            if (st != Status.Ok) throw new PlispException(st, what + ": " + LastError());
        }

        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s ?? "");
        static byte[] CStr(string s) { var b = Encoding.UTF8.GetBytes(s + "\0"); return b; }
        static UIntPtr Len(int n) => (UIntPtr)(uint)n;

        // ---- eval and call ----------------------------------------------------------------------------

        public uint Eval(string src)
        {
            var b = Utf8(src);
            Check(PlispNative.plisp_eval(Ptr, b, Len(b.Length), out var v), "eval");
            return v;
        }

        public uint Call(uint fn, params uint[] args)
        {
            Check(PlispNative.plisp_call(Ptr, fn, args, Len(args.Length), out var v), "call");
            return v;
        }

        /// <summary>The function value of ns/name (nil when undefined).</summary>
        public uint Resolve(string qualified) =>
            Eval("(when-let [v (resolve '" + qualified + ")] @v)");

        public uint FramePush() => PlispNative.plisp_frame_push(Ptr);
        public void FramePop(uint f) => PlispNative.plisp_frame_pop(Ptr, f);

        // ---- host functions -----------------------------------------------------------------------------

        sealed class HostEntry
        {
            public PlispInstance Instance;
            public HostFunction Fn;
            public string Name;
        }

        public void Register(string ns, string name, HostFunction fn)
        {
            var h = GCHandle.Alloc(new HostEntry { Instance = this, Fn = fn, Name = ns + "/" + name });
            pins.Add(h);
            Check(PlispNative.plisp_register(Ptr, CStr(ns), CStr(name), Trampoline, GCHandle.ToIntPtr(h)), "register " + name);
        }

        [MonoPInvokeCallback(typeof(PlispFn))]
        static int OnHostCall(IntPtr p, IntPtr args, UIntPtr nargs, IntPtr outVal, IntPtr userdata)
        {
            HostEntry e;
            try { e = (HostEntry)GCHandle.FromIntPtr(userdata).Target; }
            catch { return Status.Error; }
            try
            {
                int n = (int)(uint)nargs;
                var a = new uint[n];
                for (int i = 0; i < n; i++) a[i] = (uint)Marshal.ReadInt32(args, i * 4);
                uint r = e.Fn(e.Instance, a);
                Marshal.WriteInt32(outVal, (int)r);
                return Status.Ok;
            }
            catch (Exception ex)
            {
                var inner = ex is System.Reflection.TargetInvocationException t && t.InnerException != null ? t.InnerException : ex;
                var msg = Utf8(e.Name + ": " + inner.Message);
                PlispNative.plisp_set_error(p, msg, Len(msg.Length));
                return Status.Error;
            }
        }

        // ---- values: C# to p'lisp -----------------------------------------------------------------------

        public uint Nil => 0;
        public uint Bool(bool b) { Check(PlispNative.plisp_bool(Ptr, b, out var v), "bool"); return v; }
        public uint Int(long i) { Check(PlispNative.plisp_int(Ptr, i, out var v), "int"); return v; }
        public uint Double(double d) { Check(PlispNative.plisp_double(Ptr, d, out var v), "double"); return v; }
        public uint Doubles(params double[] xs) { Check(PlispNative.plisp_doubles(Ptr, xs, Len(xs.Length), out var v), "doubles"); return v; }
        public uint String(string s) { var b = Utf8(s); Check(PlispNative.plisp_string(Ptr, b, Len(b.Length), out var v), "string"); return v; }
        public uint Keyword(string s) { var b = Utf8(s); Check(PlispNative.plisp_keyword(Ptr, b, Len(b.Length), out var v), "keyword"); return v; }
        public uint Symbol(string s) { var b = Utf8(s); Check(PlispNative.plisp_symbol(Ptr, b, Len(b.Length), out var v), "symbol"); return v; }
        public uint Vector(params uint[] items) { Check(PlispNative.plisp_vector(Ptr, items, Len(items.Length), out var v), "vector"); return v; }
        public uint Map(params uint[] kvs) { Check(PlispNative.plisp_map(Ptr, kvs, Len(kvs.Length / 2), out var v), "map"); return v; }
        public uint ReadEdn(string s) { var b = Utf8(s); Check(PlispNative.plisp_read_edn(Ptr, b, Len(b.Length), out var v), "read-edn"); return v; }

        /// <summary>Any C# value as a p'lisp value (CADR-0223 handles; objects as {:unity/id n}).</summary>
        public uint ToVal(object o)
        {
            switch (o)
            {
                case null: return 0;
                case bool b: return Bool(b);
                case int i: return Int(i);
                case long l: return Int(l);
                case short s: return Int(s);
                case byte by: return Int(by);
                case uint ui: return Int(ui);
                case float f: return Double(f);
                case double d: return Double(d);
                case string str: return String(str);
                case Enum en: return Keyword(Names.Kebab(en.ToString()));
                case PlispValue pv: return pv.Handle;
            }
            if (ExtraToVal != null) { var r = ExtraToVal(this, o); if (r.HasValue) return r.Value; }
            if (o is IDictionary dict)
            {
                var kvs = new List<uint>();
                foreach (DictionaryEntry e in dict) { kvs.Add(ToVal(e.Key)); kvs.Add(ToVal(e.Value)); }
                return Map(kvs.ToArray());
            }
            if (o is IEnumerable seq)
            {
                var items = new List<uint>();
                foreach (var x in seq) items.Add(ToVal(x));
                return Vector(items.ToArray());
            }
            return ObjectRef(o);
        }

        /// <summary>{:unity/id n} for an object kept in this instance's table.</summary>
        public uint ObjectRef(object o) => Map(Keyword(Objects.IdKeyword), Int(Objects.IdOf(o)));

        // ---- values: p'lisp to C# -----------------------------------------------------------------------

        public int KindOf(uint v) { Check(PlispNative.plisp_kind_of(Ptr, v, out var k), "kind-of"); return k; }
        public bool ToBool(uint v) { Check(PlispNative.plisp_to_bool(Ptr, v, out var b), "to-bool"); return b; }
        public long ToInt(uint v) { Check(PlispNative.plisp_to_int(Ptr, v, out var i), "to-int"); return i; }
        public double ToDouble(uint v)
        {
            if (PlispNative.plisp_to_double(Ptr, v, out var d) == Status.Ok) return d;
            // A number typed in a script (0.5) is an exact decimal (CADR-0237), and a ratio is exact too:
            // plisp_to_double refuses both, so read them from their printed form.
            if (TryParseNumber(Print(v), out d)) return d;
            throw new PlispException(Status.Error, "to-double: expected a number, got " + Print(v));
        }

        static bool TryParseNumber(string s, out double d)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var f = System.Globalization.NumberStyles.Float;
            s = s.TrimEnd('M', 'N');
            int slash = s.IndexOf('/');
            if (slash > 0 && double.TryParse(s.Substring(0, slash).TrimEnd('N'), f, inv, out var n)
                && double.TryParse(s.Substring(slash + 1), f, inv, out var q) && q != 0) { d = n / q; return true; }
            return double.TryParse(s, f, inv, out d);
        }

        public double[] ToDoubles(uint v)
        {
            var buf = new double[4];
            int st = PlispNative.plisp_to_doubles(Ptr, v, buf, Len(buf.Length), out var n);
            if (st == Status.Error && (int)(uint)n > buf.Length)
            {
                buf = new double[(int)(uint)n];
                st = PlispNative.plisp_to_doubles(Ptr, v, buf, Len(buf.Length), out n);
            }
            if (st != Status.Ok)
            {
                // A vector with an exact number in it ([0 0.5 0]): convert item by item.
                if (KindOf(v) != Kind.Vector) Check(st, "to-doubles: expected a vector of numbers");
                var items = new double[Count(v)];
                for (int i = 0; i < items.Length; i++) items[i] = ToDouble(Nth(v, i));
                return items;
            }
            if ((int)(uint)n == buf.Length) return buf;
            var r = new double[(int)(uint)n];
            Array.Copy(buf, r, r.Length);
            return r;
        }

        delegate int CopyOut(IntPtr p, uint v, byte[] buf, UIntPtr cap, out UIntPtr len);

        string Text(CopyOut f, uint v, string what)
        {
            var buf = new byte[64];
            Check(f(Ptr, v, buf, Len(buf.Length), out var len), what);
            int n = (int)(uint)len;
            if (n >= buf.Length)
            {
                buf = new byte[n + 1];
                Check(f(Ptr, v, buf, Len(buf.Length), out len), what);
            }
            return Encoding.UTF8.GetString(buf, 0, n);
        }

        public string ToStr(uint v) => Text(PlispNative.plisp_to_string, v, "to-string: expected a string");
        public string ToName(uint v) => Text(PlispNative.plisp_to_name, v, "to-name: expected a keyword or a symbol");
        public string Print(uint v) => Text(PlispNative.plisp_print_edn, v, "print");

        public int Count(uint coll) { Check(PlispNative.plisp_count(Ptr, coll, out var n), "count"); return (int)(uint)n; }
        public uint Nth(uint vec, int i) { Check(PlispNative.plisp_nth(Ptr, vec, Len(i), out var v), "nth"); return v; }
        public uint Get(uint map, uint key) { Check(PlispNative.plisp_get(Ptr, map, key, out var v), "get"); return v; }
        public (uint key, uint val) Entry(uint map, int i)
        {
            Check(PlispNative.plisp_entry(Ptr, map, Len(i), out var k, out var v), "entry");
            return (k, v);
        }

        /// <summary>The object behind {:unity/id n}, or null when v is not one (or the object is gone).</summary>
        public object ObjectOf(uint v)
        {
            if (v == 0 || KindOf(v) != Kind.Map) return null;
            var id = Get(v, Keyword(Objects.IdKeyword));
            if (id == 0 || KindOf(id) != Kind.Int) return null;
            return Objects.Get(ToInt(id));
        }

        /// <summary>A p'lisp value as a C# value of type t (object = the natural type).</summary>
        public object FromVal(uint v, Type t)
        {
            if (t == null) t = typeof(object);
            if (t == typeof(PlispValue)) return new PlispValue(v);
            if (ExtraFromVal != null)
            {
                var r = ExtraFromVal(this, v, t);
                if (r.ok) return r.value;
            }
            int k = KindOf(v);
            if (k == Kind.Nil) return t.IsValueType ? Activator.CreateInstance(t) : null;
            if (t == typeof(bool)) return k == Kind.Bool ? ToBool(v) : true;
            if (t == typeof(int)) return (int)ToInt(v);
            if (t == typeof(long)) return ToInt(v);
            if (t == typeof(float)) return (float)ToDouble(v);
            if (t == typeof(double)) return ToDouble(v);
            if (t == typeof(string)) return k == Kind.String ? ToStr(v) : (k == Kind.Keyword || k == Kind.Symbol) ? ToName(v) : Print(v);
            if (t.IsEnum)
            {
                var name = k == Kind.String ? ToStr(v) : ToName(v);
                return Enum.Parse(t, Names.Pascal(name), true);
            }
            if (t.IsArray && k == Kind.Vector)
            {
                var et = t.GetElementType();
                int n = Count(v);
                var arr = Array.CreateInstance(et, n);
                for (int i = 0; i < n; i++) arr.SetValue(FromVal(Nth(v, i), et), i);
                return arr;
            }
            switch (k)
            {
                case Kind.Bool: return ToBool(v);
                case Kind.Int: return ToInt(v);
                case Kind.Double: return ToDouble(v);
                case Kind.String: return ToStr(v);
                case Kind.Keyword:
                case Kind.Symbol: return ToName(v);
                case Kind.Vector:
                {
                    int n = Count(v);
                    var list = new List<object>(n);
                    for (int i = 0; i < n; i++) list.Add(FromVal(Nth(v, i), typeof(object)));
                    return list;
                }
                case Kind.Map:
                {
                    var o = ObjectOf(v);
                    if (o != null) return o;
                    int n = Count(v);
                    var d = new Dictionary<object, object>();
                    for (int i = 0; i < n; i++)
                    {
                        var (kk, vv) = Entry(v, i);
                        d[FromVal(kk, typeof(object))] = FromVal(vv, typeof(object));
                    }
                    return d;
                }
            }
            return Print(v);
        }
    }

    /// <summary>A raw handle, for a host function that wants the p'lisp value itself.</summary>
    public readonly struct PlispValue
    {
        public readonly uint Handle;
        public PlispValue(uint h) { Handle = h; }
    }

    /// <summary>Ids for C# objects, one per object for the life of the instance (reference identity).</summary>
    public sealed class ObjectTable
    {
        public readonly string IdKeyword;
        readonly Dictionary<long, object> byId = new Dictionary<long, object>();
        readonly Dictionary<object, long> ids = new Dictionary<object, long>(RefEq.Instance);
        long next = 1;

        public ObjectTable(string idKeyword) { IdKeyword = idKeyword; }

        public long IdOf(object o)
        {
            if (ids.TryGetValue(o, out var id)) return id;
            id = next++;
            ids[o] = id;
            byId[id] = o;
            return id;
        }

        public object Get(long id) => byId.TryGetValue(id, out var o) ? o : null;

        public void Release(long id)
        {
            if (byId.TryGetValue(id, out var o)) { byId.Remove(id); ids.Remove(o); }
        }

        public void Clear() { byId.Clear(); ids.Clear(); }

        sealed class RefEq : IEqualityComparer<object>
        {
            public static readonly RefEq Instance = new RefEq();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }
    }

    /// <summary>p'lisp's kebab-case names and C#'s names.</summary>
    public static class Names
    {
        /// <summary>:move-towards -> MoveTowards</summary>
        public static string Pascal(string kebab)
        {
            var sb = new StringBuilder(kebab.Length);
            bool up = true;
            foreach (var c in kebab)
            {
                if (c == '-' || c == '_') { up = true; continue; }
                if (c == '?' || c == '!') continue;
                sb.Append(up ? char.ToUpperInvariant(c) : c);
                up = false;
            }
            return sb.ToString();
        }

        /// <summary>:local-scale -> localScale</summary>
        public static string Camel(string kebab)
        {
            var p = Pascal(kebab);
            return p.Length == 0 ? p : char.ToLowerInvariant(p[0]) + p.Substring(1);
        }

        /// <summary>FixedUpdate -> fixed-update</summary>
        public static string Kebab(string pascal)
        {
            var sb = new StringBuilder(pascal.Length + 4);
            for (int i = 0; i < pascal.Length; i++)
            {
                var c = pascal[i];
                if (char.IsUpper(c))
                {
                    if (i > 0 && (char.IsLower(pascal[i - 1]) || (i + 1 < pascal.Length && char.IsLower(pascal[i + 1])))) sb.Append('-');
                    sb.Append(char.ToLowerInvariant(c));
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
