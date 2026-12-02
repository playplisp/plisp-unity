// Reflection with caches: methods, properties and fields by p'lisp name. Unity-free.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace PLisp.Interop
{
    public static class Reflect
    {
        const BindingFlags Inst = BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
        const BindingFlags Stat = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        static readonly Dictionary<(Type, string, bool), MethodInfo[]> methods = new Dictionary<(Type, string, bool), MethodInfo[]>();
        static readonly Dictionary<(Type, string, bool), MemberInfo> members = new Dictionary<(Type, string, bool), MemberInfo>();
        static readonly Dictionary<string, Type> types = new Dictionary<string, Type>();

        /// <summary>A type by full name ("UnityEngine.Rigidbody2D") or short name ("Rigidbody2D").</summary>
        public static Type FindType(string name)
        {
            if (types.TryGetValue(name, out var t)) return t;
            t = Type.GetType(name);
            if (t == null)
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type[] all;
                    try { all = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { all = e.Types.Where(x => x != null).ToArray(); }
                    foreach (var c in all)
                    {
                        if (c.FullName == name) { t = c; break; }
                        if (c.Name == name && c.IsPublic && (t == null || (c.Namespace ?? "").StartsWith("UnityEngine"))) t = c;
                    }
                    if (t != null && t.FullName == name) break;
                }
            }
            if (t == null) throw new ArgumentException("no type named " + name);
            types[name] = t;
            return t;
        }

        static MethodInfo[] Methods(Type t, string name, bool isStatic)
        {
            var key = (t, name, isStatic);
            if (methods.TryGetValue(key, out var ms)) return ms;
            var flags = isStatic ? Stat : Inst;
            string pascal = Names.Pascal(name), camel = Names.Camel(name);
            ms = t.GetMethods(flags).Where(m => !m.IsGenericMethodDefinition && (m.Name == pascal || m.Name == camel || m.Name == name)).ToArray();
            methods[key] = ms;
            return ms;
        }

        static MemberInfo Member(Type t, string name, bool isStatic)
        {
            var key = (t, name, isStatic);
            if (members.TryGetValue(key, out var m)) return m;
            var flags = isStatic ? Stat : Inst;
            foreach (var n in new[] { Names.Camel(name), Names.Pascal(name), name })
            {
                m = (MemberInfo)t.GetProperty(n, flags) ?? t.GetField(n, flags);
                if (m != null) break;
            }
            members[key] = m;
            return m;
        }

        /// <summary>Call obj.method (or a static method of type when obj is null) with p'lisp arguments.</summary>
        public static object Invoke(PlispInstance p, Type t, object obj, string name, uint[] args, int from)
        {
            int n = args.Length - from;
            var candidates = Methods(t, name, obj == null).Where(m => m.GetParameters().Length == n).ToArray();
            if (candidates.Length == 0)
                throw new MissingMethodException(t.Name + " has no " + (obj == null ? "static " : "") + "method " + Names.Pascal(name) + " taking " + n + " arguments");
            Exception last = null;
            foreach (var m in Order(p, candidates, args, from))
            {
                var ps = m.GetParameters();
                var values = new object[n];
                try
                {
                    for (int i = 0; i < n; i++) values[i] = p.FromVal(args[from + i], ps[i].ParameterType);
                }
                catch (Exception e) { last = e; continue; }
                return m.Invoke(obj, values);
            }
            throw new ArgumentException("no overload of " + Names.Pascal(name) + " takes these arguments" + (last != null ? " (" + last.Message + ")" : ""));
        }

        /// <summary>Overloads whose parameter kinds match the arguments come first.</summary>
        static IEnumerable<MethodInfo> Order(PlispInstance p, MethodInfo[] ms, uint[] args, int from)
        {
            if (ms.Length == 1) return ms;
            var kinds = new int[args.Length - from];
            for (int i = 0; i < kinds.Length; i++) kinds[i] = p.KindOf(args[from + i]);
            return ms.OrderByDescending(m => Score(m.GetParameters(), kinds));
        }

        static int Score(ParameterInfo[] ps, int[] kinds)
        {
            int s = 0;
            for (int i = 0; i < ps.Length; i++)
            {
                var t = ps[i].ParameterType;
                switch (kinds[i])
                {
                    case Kind.Int: s += t == typeof(int) || t == typeof(long) ? 3 : t == typeof(float) || t == typeof(double) ? 2 : 0; break;
                    case Kind.Double: s += t == typeof(float) || t == typeof(double) ? 3 : 0; break;
                    case Kind.String: s += t == typeof(string) ? 3 : 0; break;
                    case Kind.Bool: s += t == typeof(bool) ? 3 : 0; break;
                    case Kind.Keyword: s += t.IsEnum ? 3 : t == typeof(string) ? 1 : 0; break;
                    case Kind.Vector: s += t.IsValueType && !t.IsPrimitive ? 2 : t.IsArray ? 2 : 0; break;
                    case Kind.Map: s += !t.IsValueType ? 2 : 0; break;
                    case Kind.Nil: s += !t.IsValueType ? 1 : 0; break;
                }
            }
            return s;
        }

        public static object GetMember(object obj, Type t, string name)
        {
            var m = Member(t, name, obj == null) ?? throw new MissingMemberException(t.Name + " has no property or field " + Names.Camel(name));
            return m is PropertyInfo pi ? pi.GetValue(obj) : ((FieldInfo)m).GetValue(obj);
        }

        public static Type MemberType(object obj, Type t, string name)
        {
            var m = Member(t, name, obj == null) ?? throw new MissingMemberException(t.Name + " has no property or field " + Names.Camel(name));
            return m is PropertyInfo pi ? pi.PropertyType : ((FieldInfo)m).FieldType;
        }

        public static void SetMember(object obj, Type t, string name, object value)
        {
            var m = Member(t, name, obj == null) ?? throw new MissingMemberException(t.Name + " has no property or field " + Names.Camel(name));
            if (m is PropertyInfo pi) pi.SetValue(obj, value);
            else ((FieldInfo)m).SetValue(obj, value);
        }
    }
}
