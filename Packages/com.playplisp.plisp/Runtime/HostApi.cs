using System;
using System.Linq;
using System.Text;
using PLisp.Interop;
using UnityEngine;

namespace PLisp
{
    /// <summary>The host functions of plisp.unity (docs/design/unity-scripting.md §9). Reflection for every
    /// type, plus fast natives for the calls a game makes every frame.</summary>
    static class HostApi
    {
        public const string Ns = "plisp.unity";

        public static void RegisterAll(PlispInstance p)
        {
            void R(string name, HostFunction f) => p.Register(Ns, name, f);

            R("log", (q, a) => { Debug.Log(Join(q, a)); return 0; });
            R("sqrt", (q, a) => q.Double(Math.Sqrt(q.ToDouble(Arg(a, 0, "sqrt")))));
            R("random", (q, a) => q.Double(UnityEngine.Random.Range((float)q.ToDouble(Arg(a, 0, "random")), (float)q.ToDouble(Arg(a, 1, "random")))));
            R("time", (q, a) => q.Double(Time.time));
            R("dt", (q, a) => q.Double(Time.deltaTime));

            // reflection
            R("call", (q, a) =>
            {
                var o = Obj(q, Arg(a, 0, "call"), "call");
                return q.ToVal(Reflect.Invoke(q, o.GetType(), o, q.ToName(Arg(a, 1, "call")), a, 2));
            });
            R("call-static", (q, a) =>
            {
                var t = Reflect.FindType(NameOf(q, Arg(a, 0, "call-static")));
                return q.ToVal(Reflect.Invoke(q, t, null, q.ToName(Arg(a, 1, "call-static")), a, 2));
            });
            R("get", (q, a) => q.ToVal(GetPath(q, Obj(q, Arg(a, 0, "get"), "get"), Path(q, Arg(a, 1, "get")))));
            R("set!", (q, a) => { SetPath(q, Obj(q, Arg(a, 0, "set!"), "set!"), Path(q, Arg(a, 1, "set!")), Arg(a, 2, "set!")); return 0; });

            // objects
            R("component", (q, a) =>
            {
                var go = Go(q, Arg(a, 0, "component"), "component");
                var c = go.GetComponent(Reflect.FindType(NameOf(q, Arg(a, 1, "component"))));
                return c == null ? 0 : q.ToVal(c);
            });
            R("add-component", (q, a) =>
                q.ToVal(Go(q, Arg(a, 0, "add-component"), "add-component").AddComponent(Reflect.FindType(NameOf(q, Arg(a, 1, "add-component"))))));
            R("go", (q, a) => q.ToVal(Go(q, Arg(a, 0, "go"), "go")));
            R("transform", (q, a) => q.ToVal(Go(q, Arg(a, 0, "transform"), "transform").transform));
            R("find", (q, a) => { var g = GameObject.Find(q.ToStr(Arg(a, 0, "find"))); return g == null ? 0 : q.ToVal(g); });
            R("child", (q, a) =>
            {
                var t = Go(q, Arg(a, 0, "child"), "child").transform.Find(q.ToStr(Arg(a, 1, "child")));
                return t == null ? 0 : q.ToVal(t.gameObject);
            });
            R("instantiate", (q, a) =>
            {
                var src = Go(q, Arg(a, 0, "instantiate"), "instantiate");
                var copy = a.Length > 1
                    ? UnityEngine.Object.Instantiate(src, (Vector3)q.FromVal(a[1], typeof(Vector3)), src.transform.rotation)
                    : UnityEngine.Object.Instantiate(src);
                return q.ToVal(copy);
            });
            R("active!", (q, a) => { Go(q, Arg(a, 0, "active!"), "active!").SetActive(q.ToBool(Arg(a, 1, "active!"))); return 0; });
            R("destroy", (q, a) => { var o = q.ObjectOf(Arg(a, 0, "destroy")) as UnityEngine.Object; if (o != null) UnityEngine.Object.Destroy(o is Component c && !(o is Transform) && c is PlispBehaviour ? c.gameObject : o); return 0; });
            R("release", (q, a) =>
            {
                var id = q.Get(Arg(a, 0, "release"), q.Keyword(q.Objects.IdKeyword));
                if (id != 0) q.Objects.Release(q.ToInt(id));
                return 0;
            });

            // input (the Input Manager)
            R("axis", (q, a) => q.Double(Keys.Axis(q.ToStr(Arg(a, 0, "axis")))));
            R("key?", (q, a) => q.Bool(Keys.Held(Key(q, Arg(a, 0, "key?")))));
            R("key-down?", (q, a) => q.Bool(Keys.Pressed(Key(q, Arg(a, 0, "key-down?")))));

            // fast natives: Transform and colour, no reflection
            R("position", (q, a) => q.ToVal(Tr(q, Arg(a, 0, "position")).position));
            R("set-position!", (q, a) => { Tr(q, Arg(a, 0, "set-position!")).position = V3(q, Arg(a, 1, "set-position!")); return 0; });
            R("translate!", (q, a) => { Tr(q, Arg(a, 0, "translate!")).Translate(V3(q, Arg(a, 1, "translate!")), Space.World); return 0; });
            R("rotation", (q, a) => q.ToVal(Tr(q, Arg(a, 0, "rotation")).eulerAngles));
            R("set-rotation!", (q, a) => { Tr(q, Arg(a, 0, "set-rotation!")).eulerAngles = V3(q, Arg(a, 1, "set-rotation!")); return 0; });
            R("rotate!", (q, a) => { Tr(q, Arg(a, 0, "rotate!")).Rotate(V3(q, Arg(a, 1, "rotate!")), Space.Self); return 0; });
            R("scale!", (q, a) => { Tr(q, Arg(a, 0, "scale!")).localScale = V3(q, Arg(a, 1, "scale!")); return 0; });
            R("set-color!", (q, a) =>
            {
                var go = Go(q, Arg(a, 0, "set-color!"), "set-color!");
                var c = (Color)q.FromVal(Arg(a, 1, "set-color!"), typeof(Color));
                var sr = go.GetComponent<SpriteRenderer>();
                if (sr != null) sr.color = c;
                else
                {
                    var r = go.GetComponent<Renderer>();
                    if (r != null && Application.isPlaying) r.material.color = c;
                    else if (r != null)
                    {
                        // In edit mode, r.material would copy the material into the scene each call.
                        var block = new MaterialPropertyBlock();
                        r.GetPropertyBlock(block);
                        block.SetColor("_Color", c);
                        block.SetColor("_BaseColor", c);
                        r.SetPropertyBlock(block);
                    }
                }
                return 0;
            });
            R("screen-bounds", (q, a) =>
            {
                var cam = Camera.main;
                if (cam == null) return 0;
                var lo = cam.ViewportToWorldPoint(new Vector3(0, 0, -cam.transform.position.z));
                var hi = cam.ViewportToWorldPoint(new Vector3(1, 1, -cam.transform.position.z));
                return q.Doubles(lo.x, lo.y, hi.x, hi.y);
            });

            // between scripts and C#
            R("send", (q, a) =>
            {
                var b = Go(q, Arg(a, 0, "send"), "send").GetComponent<PlispBehaviour>();
                if (b != null) PlispRuntime.Message(b, q.ToName(Arg(a, 1, "send")), a.Skip(2).Cast<object>().ToArray());
                return 0;
            });
            R("set-field!", (q, a) =>
            {
                var b = Go(q, Arg(a, 0, "set-field!"), "set-field!").GetComponent<PlispBehaviour>();
                if (b != null) PlispRuntime.SetFieldFromCode(b, (string)q.FromVal(Arg(a, 1, "set-field!"), typeof(string)), Arg(a, 2, "set-field!"));
                return 0;
            });
            R("emit", (q, a) =>
            {
                var b = Go(q, Arg(a, 0, "emit"), "emit").GetComponent<PlispBehaviour>();
                if (b != null) b.RaiseEmitted(q.ToName(Arg(a, 1, "emit")), a.Skip(2).Select(x => q.FromVal(x, typeof(object))).ToArray());
                return 0;
            });
        }

        // ---- helpers ------------------------------------------------------------------------------------

        static uint Arg(uint[] a, int i, string f)
        {
            if (i >= a.Length) throw new ArgumentException("needs at least " + (i + 1) + " arguments");
            return a[i];
        }

        static string NameOf(PlispInstance q, uint v) =>
            q.KindOf(v) == Kind.String ? q.ToStr(v) : q.ToName(v);

        static string Join(PlispInstance q, uint[] a)
        {
            var sb = new StringBuilder();
            foreach (var x in a)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(q.KindOf(x) == Kind.String ? q.ToStr(x) : q.Print(x));
            }
            return sb.ToString();
        }

        static object Obj(PlispInstance q, uint v, string f)
        {
            var o = q.ObjectOf(v);
            if (o == null || (o is UnityEngine.Object u && u == null))
                throw new ArgumentException("expected a live object ({:unity/id n}), got " + q.Print(v));
            return o;
        }

        static GameObject Go(PlispInstance q, uint v, string f)
        {
            switch (Obj(q, v, f))
            {
                case GameObject g: return g;
                case Component c: return c.gameObject;
                default: throw new ArgumentException("expected a GameObject or a component, got " + q.Print(v));
            }
        }

        static Transform Tr(PlispInstance q, uint v) => Go(q, v, "transform").transform;

        static Vector3 V3(PlispInstance q, uint v) => (Vector3)q.FromVal(v, typeof(Vector3));

        static KeyCode Key(PlispInstance q, uint v)
        {
            var name = NameOf(q, v);
            if (name.Length == 1 && char.IsLetter(name[0])) name = name.ToUpperInvariant();
            return (KeyCode)Enum.Parse(typeof(KeyCode), Names.Pascal(name), true);
        }

        static string[] Path(PlispInstance q, uint v)
        {
            if (q.KindOf(v) == Kind.Vector)
            {
                var n = q.Count(v);
                var r = new string[n];
                for (int i = 0; i < n; i++) r[i] = NameOf(q, q.Nth(v, i));
                return r;
            }
            return new[] { NameOf(q, v) };
        }

        static object GetPath(PlispInstance q, object o, string[] path)
        {
            foreach (var name in path)
            {
                if (o == null) return null;
                o = Reflect.GetMember(o, o.GetType(), name);
            }
            return o;
        }

        /// <summary>Set the last member of a path. Structs on the way (position, then x) are copied, changed and
        /// written back, as C# itself requires.</summary>
        static void SetPath(PlispInstance q, object o, string[] path, uint value)
        {
            if (path.Length == 1)
            {
                Reflect.SetMember(o, o.GetType(), path[0], q.FromVal(value, Reflect.MemberType(o, o.GetType(), path[0])));
                return;
            }
            var inner = Reflect.GetMember(o, o.GetType(), path[0]);
            if (inner == null) throw new NullReferenceException(path[0] + " is null");
            SetPath(q, inner, path.Skip(1).ToArray(), value); // inner is a boxed copy when it is a struct
            if (inner.GetType().IsValueType) Reflect.SetMember(o, o.GetType(), path[0], inner);
        }
    }

    /// <summary>Keyboard input that works with either input setting. A Unity 6 project set to the Input System
    /// package only throws from UnityEngine.Input, so then it reads UnityEngine.InputSystem.Keyboard.current
    /// by reflection (the package is optional, so this assembly does not reference it).</summary>
    static class Keys
    {
        static bool? legacy;
        static System.Reflection.PropertyInfo current, keyIndexer, isPressed, wasPressed;

        static bool Legacy()
        {
            if (legacy.HasValue) return legacy.Value;
            try { Input.GetKey(KeyCode.Space); legacy = true; }
            catch (InvalidOperationException) { legacy = false; }
            return legacy.Value;
        }

        static object Control(KeyCode k)
        {
            if (current == null)
            {
                var kb = Type.GetType("UnityEngine.InputSystem.Keyboard, Unity.InputSystem");
                if (kb == null) return null;
                current = kb.GetProperty("current");
                keyIndexer = kb.GetProperty("Item", new[] { Type.GetType("UnityEngine.InputSystem.Key, Unity.InputSystem") });
                var ctl = Type.GetType("UnityEngine.InputSystem.Controls.ButtonControl, Unity.InputSystem");
                isPressed = ctl.GetProperty("isPressed");
                wasPressed = ctl.GetProperty("wasPressedThisFrame");
            }
            var board = current.GetValue(null);
            if (board == null) return null;
            var keyType = keyIndexer.GetIndexParameters()[0].ParameterType;
            var name = KeyName(k);
            if (!Enum.IsDefined(keyType, name)) return null;
            return keyIndexer.GetValue(board, new[] { Enum.Parse(keyType, name) });
        }

        static string KeyName(KeyCode k)
        {
            var n = k.ToString();
            if (n.StartsWith("Alpha")) return "Digit" + n.Substring(5);
            switch (k)
            {
                case KeyCode.UpArrow: return "UpArrow";
                case KeyCode.DownArrow: return "DownArrow";
                case KeyCode.LeftArrow: return "LeftArrow";
                case KeyCode.RightArrow: return "RightArrow";
                case KeyCode.Return: return "Enter";
                case KeyCode.LeftControl: return "LeftCtrl";
                case KeyCode.RightControl: return "RightCtrl";
            }
            return n;
        }

        public static bool Held(KeyCode k)
        {
            if (Legacy()) return Input.GetKey(k);
            var c = Control(k);
            return c != null && (bool)isPressed.GetValue(c);
        }

        public static bool Pressed(KeyCode k)
        {
            if (Legacy()) return Input.GetKeyDown(k);
            var c = Control(k);
            return c != null && (bool)wasPressed.GetValue(c);
        }

        public static float Axis(string name)
        {
            if (Legacy()) return Input.GetAxis(name);
            bool h = name == "Horizontal";
            if (!h && name != "Vertical") return 0;
            float plus = Held(h ? KeyCode.RightArrow : KeyCode.UpArrow) || Held(h ? KeyCode.D : KeyCode.W) ? 1 : 0;
            float minus = Held(h ? KeyCode.LeftArrow : KeyCode.DownArrow) || Held(h ? KeyCode.A : KeyCode.S) ? 1 : 0;
            return plus - minus;
        }
    }
}
