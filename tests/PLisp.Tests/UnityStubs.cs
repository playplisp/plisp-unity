// The few UnityEngine types the package's Runtime touches, so its C# compiles and runs under plain .NET on
// Linux CI with no Unity licence (docs/design/unity-scripting.md §14). Behaviour is the minimum the tests need.
using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityEngine
{
    public class Object
    {
        internal bool destroyed;
        public string name = "";
        public static bool operator ==(Object a, Object b)
        {
            bool an = ReferenceEquals(a, null) || a.destroyed, bn = ReferenceEquals(b, null) || b.destroyed;
            if (an || bn) return an && bn;
            return ReferenceEquals(a, b);
        }
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object o) => ReferenceEquals(this, o);
        public override int GetHashCode() => base.GetHashCode();
        public static void Destroy(Object o)
        {
            if (o is GameObject g) { foreach (var c in g.components.ToArray()) Destroy(c); }
            else if (o is MonoBehaviour mb && !mb.destroyed) mb.Invoke("OnDestroy");
            o.destroyed = true;
        }
        public static T Instantiate<T>(T o) where T : Object => (T)Clone(o);
        public static T Instantiate<T>(T o, Vector3 pos, Quaternion rot) where T : Object { var c = (T)Clone(o); if (c is GameObject g) g.transform.position = pos; return c; }
        static Object Clone(Object o)
        {
            var src = (GameObject)o;
            var g = new GameObject(src.name + "(Clone)");
            g.transform.position = src.transform.position;
            foreach (var c in src.components.OfType<MonoBehaviour>())
            {
                var copy = (MonoBehaviour)g.AddComponentQuiet(c.GetType());
                foreach (var f in c.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                    if (f.DeclaringType == c.GetType()) f.SetValue(copy, f.GetValue(c));
            }
            g.Activate();
            return g;
        }
    }

    public class ScriptableObject : Object
    {
        public static T CreateInstance<T>() where T : ScriptableObject, new() => new T();
    }

    public class TextAsset : Object { public string text = ""; }

    public class Component : Object
    {
        public GameObject gameObject;
        public Transform transform => gameObject.transform;
        public Component GetComponent(Type t) => gameObject.GetComponent(t);
        public T GetComponent<T>() where T : class => gameObject.GetComponent<T>();
        public T[] GetComponents<T>() where T : class => gameObject.GetComponents<T>();
    }

    public class Behaviour : Component { }

    public class MonoBehaviour : Behaviour
    {
        internal void Invoke(string m)
        {
            var mi = GetType().GetMethod(m, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            mi?.Invoke(this, null);
        }
    }

    public enum Space { World, Self }

    public class Transform : Component
    {
        public Vector3 position;
        public Vector3 eulerAngles;
        public Vector3 localScale = new Vector3(1, 1, 1);
        public Quaternion rotation;
        internal List<Transform> children = new List<Transform>();
        public void Translate(Vector3 d, Space s) { position = position + d; }
        public void Rotate(Vector3 d, Space s) { eulerAngles = eulerAngles + d; }
        public Transform Find(string n) => children.FirstOrDefault(c => c.gameObject.name == n);
    }

    public class GameObject : Object
    {
        internal static readonly List<GameObject> all = new List<GameObject>();
        internal readonly List<Component> components = new List<Component>();
        public Transform transform;
        public bool activeSelf = true;
        public GameObject(string n = "GameObject")
        {
            name = n;
            transform = new Transform { gameObject = this };
            components.Add(transform);
            all.Add(this);
        }
        public static GameObject Find(string n) => all.FirstOrDefault(g => !g.destroyed && g.activeSelf && g.name == n);
        public Component GetComponent(Type t) => components.FirstOrDefault(c => !c.destroyed && t.IsInstanceOfType(c));
        public T GetComponent<T>() where T : class => components.FirstOrDefault(c => !c.destroyed && c is T) as T;
        public T[] GetComponents<T>() where T : class => components.Where(c => !c.destroyed).OfType<T>().ToArray();
        internal Component AddComponentQuiet(Type t)
        {
            var c = (Component)Activator.CreateInstance(t);
            c.gameObject = this;
            components.Add(c);
            return c;
        }
        internal void Activate()
        {
            if (!activeSelf) return;
            foreach (var mb in components.OfType<MonoBehaviour>().ToArray()) { mb.Invoke("Awake"); mb.Invoke("OnEnable"); }
        }
        public Component AddComponent(Type t)
        {
            var c = AddComponentQuiet(t);
            if (activeSelf && c is MonoBehaviour mb) { mb.Invoke("Awake"); mb.Invoke("OnEnable"); }
            return c;
        }
        public T AddComponent<T>() where T : Component => (T)AddComponent(typeof(T));
        public void SetActive(bool on)
        {
            if (on == activeSelf) return;
            activeSelf = on;
            if (on) Activate();
        }
    }

    public struct Vector2 { public float x, y; public Vector2(float x, float y) { this.x = x; this.y = y; } }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public override string ToString() => $"({x}, {y}, {z})";
    }
    public struct Vector4 { public float x, y, z, w; public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; } }
    public struct Vector2Int { public int x, y; public Vector2Int(int x, int y) { this.x = x; this.y = y; } }
    public struct Vector3Int { public int x, y, z; public Vector3Int(int x, int y, int z) { this.x = x; this.y = y; this.z = z; } }
    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static Quaternion Euler(float x, float y, float z) => new Quaternion(x, y, z, 0);
    }
    public struct Color { public float r, g, b, a; public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; } }
    public struct Rect { public float x, y, width, height; }

    public class Material { public Color color; }
    public class Renderer : Component
    {
        public Material material = new Material();
        public MaterialPropertyBlock block;
        public void GetPropertyBlock(MaterialPropertyBlock b) { }
        public void SetPropertyBlock(MaterialPropertyBlock b) => block = b;
    }
    public class MaterialPropertyBlock
    {
        public readonly Dictionary<string, Color> colors = new Dictionary<string, Color>();
        public void SetColor(string name, Color c) => colors[name] = c;
    }
    public sealed class ExecuteAlways : Attribute { }
    public class SpriteRenderer : Renderer { public Color color; }
    public class Camera : Component
    {
        public static Camera main;
        public Vector3 ViewportToWorldPoint(Vector3 v) => new Vector3(v.x * 16 - 8, v.y * 10 - 5, 0);
    }
    public class Collider2D : Component { }
    public class Collision2D { public GameObject gameObject; }
    public class Collider : Component { }
    public class Collision { public GameObject gameObject; }

    public static class Time { public static float time, deltaTime = 0.016f, fixedDeltaTime = 0.02f; }
    public enum KeyCode { None, Space, A, D, S, W, LeftArrow, RightArrow, UpArrow, DownArrow, Return, LeftControl, RightControl }
    public static class Input
    {
        public static readonly Dictionary<string, float> Axes = new Dictionary<string, float>();
        public static float GetAxis(string n) => Axes.TryGetValue(n, out var v) ? v : 0;
        public static bool GetKey(KeyCode k) => false;
        public static bool GetKeyDown(KeyCode k) => false;
    }
    public static class Random { public static float Range(float a, float b) => a; }

    public static class Debug
    {
        public static readonly List<string> Logs = new List<string>();
        public static void Log(object m) => Logs.Add("log: " + m);
        public static void Log(object m, Object ctx) => Log(m);
        public static void LogWarning(object m) => Logs.Add("warn: " + m);
        public static void LogWarning(object m, Object ctx) => LogWarning(m);
        public static void LogError(object m) => Logs.Add("error: " + m);
        public static void LogError(object m, Object ctx) => LogError(m);
    }

    public static class Application
    {
        public static bool isEditor = false;
        public static bool isPlaying = true;
        public static string dataPath = "/tmp/plisp-tests/Assets";
        public static event Action quitting;
        public static void Quit() => quitting?.Invoke();
    }

    public static class Resources
    {
        public static string PreludePath;
        public static T Load<T>(string path) where T : Object
        {
            if (path == "plisp-unity" && typeof(T) == typeof(TextAsset))
                return new TextAsset { text = System.IO.File.ReadAllText(PreludePath) } as T;
            return null;
        }
    }

    public sealed class SerializeField : Attribute { }
    public sealed class TextAreaAttribute : Attribute { public TextAreaAttribute(int a, int b) { } }
    public sealed class AddComponentMenu : Attribute { public AddComponentMenu(string s) { } }
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute { public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType t) { } }
}

namespace UnityEngine.PlayerLoop
{
    public struct Update { }
    public struct FixedUpdate { }
    public struct PreLateUpdate { }
}

namespace UnityEngine.LowLevel
{
    public struct PlayerLoopSystem
    {
        public delegate void UpdateFunction();
        public Type type;
        public PlayerLoopSystem[] subSystemList;
        public UpdateFunction updateDelegate;
    }

    public static class PlayerLoop
    {
        static PlayerLoopSystem current = new PlayerLoopSystem
        {
            subSystemList = new[]
            {
                new PlayerLoopSystem { type = typeof(UnityEngine.PlayerLoop.FixedUpdate), subSystemList = new PlayerLoopSystem[0] },
                new PlayerLoopSystem { type = typeof(UnityEngine.PlayerLoop.Update), subSystemList = new PlayerLoopSystem[0] },
                new PlayerLoopSystem { type = typeof(UnityEngine.PlayerLoop.PreLateUpdate), subSystemList = new PlayerLoopSystem[0] },
            }
        };
        public static PlayerLoopSystem GetCurrentPlayerLoop() => current;
        public static void SetPlayerLoop(PlayerLoopSystem s) => current = s;

        /// <summary>Test helper: run one frame of every inserted system.</summary>
        public static void RunFrame()
        {
            foreach (var phase in current.subSystemList)
                foreach (var s in phase.subSystemList) s.updateDelegate?.Invoke();
        }

        public static int Count(Type t) => current.subSystemList.Sum(p => p.subSystemList.Count(s => s.type == t));
    }
}
