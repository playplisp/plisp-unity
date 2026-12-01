using System;
using PLisp.Interop;
using UnityEngine;

namespace PLisp
{
    /// <summary>Unity's value types as vectors of doubles, and back (docs/design/unity-scripting.md §8).</summary>
    static class UnityValues
    {
        public static void Install(PlispInstance p)
        {
            p.ExtraToVal = ToVal;
            p.ExtraFromVal = FromVal;
        }

        static uint? ToVal(PlispInstance p, object o)
        {
            switch (o)
            {
                case Vector2 v: return p.Doubles(v.x, v.y);
                case Vector3 v: return p.Doubles(v.x, v.y, v.z);
                case Vector4 v: return p.Doubles(v.x, v.y, v.z, v.w);
                case Vector2Int v: return p.Vector(p.Int(v.x), p.Int(v.y));
                case Vector3Int v: return p.Vector(p.Int(v.x), p.Int(v.y), p.Int(v.z));
                case Quaternion q: return p.Doubles(q.x, q.y, q.z, q.w);
                case Color c: return p.Doubles(c.r, c.g, c.b, c.a);
                case Rect r: return p.Doubles(r.x, r.y, r.width, r.height);
                case UnityEngine.Object u when u == null: return 0; // destroyed
            }
            return null;
        }

        static (bool, object) FromVal(PlispInstance p, uint v, Type t)
        {
            if (t == typeof(Vector2)) { var d = Ds(p, v, 2); return (true, new Vector2((float)d[0], (float)d[1])); }
            if (t == typeof(Vector3)) { var d = Ds(p, v, 3); return (true, new Vector3((float)d[0], (float)d[1], (float)d[2])); }
            if (t == typeof(Vector4)) { var d = Ds(p, v, 4); return (true, new Vector4((float)d[0], (float)d[1], (float)d[2], (float)d[3])); }
            if (t == typeof(Quaternion))
            {
                var d = p.ToDoubles(v);
                // [x y z w], or Euler angles [x y z] in degrees
                return (true, d.Length == 3 ? Quaternion.Euler((float)d[0], (float)d[1], (float)d[2])
                                            : new Quaternion((float)d[0], (float)d[1], (float)d[2], (float)d[3]));
            }
            if (t == typeof(Color)) { var d = p.ToDoubles(v); return (true, new Color((float)d[0], (float)d[1], (float)d[2], d.Length > 3 ? (float)d[3] : 1f)); }
            if (t == typeof(Vector2Int)) { var d = Ds(p, v, 2); return (true, new Vector2Int((int)d[0], (int)d[1])); }
            if (t == typeof(Vector3Int)) { var d = Ds(p, v, 3); return (true, new Vector3Int((int)d[0], (int)d[1], (int)d[2])); }
            if (typeof(UnityEngine.Object).IsAssignableFrom(t) || t == typeof(object))
            {
                var o = p.ObjectOf(v);
                if (o is UnityEngine.Object u && u == null) return (true, null); // destroyed: nil
                if (o != null && t.IsInstanceOfType(o)) return (true, o);
                // a component wanted, a GameObject given (or the other way round)
                if (o is GameObject go && typeof(Component).IsAssignableFrom(t)) return (true, go.GetComponent(t));
                if (o is Component c && t == typeof(GameObject)) return (true, c.gameObject);
                if (o is Component c2 && t == typeof(Transform)) return (true, c2.transform);
            }
            return (false, null);
        }

        static double[] Ds(PlispInstance p, uint v, int n)
        {
            var d = p.ToDoubles(v);
            if (d.Length >= n) return d;
            var r = new double[n];
            Array.Copy(d, r, d.Length);
            return r;
        }
    }
}
