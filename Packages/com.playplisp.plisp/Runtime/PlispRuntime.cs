using System;
using System.Collections.Generic;
using System.IO;
using PLisp.Interop;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace PLisp
{
    /// <summary>The p'lisp instance of the running game: one per play session, on the main thread
    /// (docs/design/unity-scripting.md §7, §10, §13).</summary>
    public static class PlispRuntime
    {
        /// <summary>Steps per crossing before an endless loop is stopped.</summary>
        public static uint StepBudget = 5_000_000;
        /// <summary>Open an nREPL server on 127.0.0.1 while playing in the editor (needs the batch 2 library).</summary>
        public static bool NreplInEditor = true;
        public static ushort NreplPort = 7888;

        static PlispInstance inst;
        static uint step, add, message, remove, reloaded, defines;
        static readonly Dictionary<string, PlispScript> loaded = new Dictionary<string, PlispScript>();
        static readonly Dictionary<PlispBehaviour, long> ids = new Dictionary<PlispBehaviour, long>();
        static readonly List<PlispBehaviour> pending = new List<PlispBehaviour>();
        static int crossing;
        static IntPtr nrepl;
        static bool loopInstalled;

        public static bool Running => inst != null && !inst.Disposed;
        public static PlispInstance Instance => Ensure();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            // With "Enter Play Mode Options" and no domain reload, statics survive between plays.
            Shutdown();
        }

        static PlispInstance Ensure()
        {
            if (Running) return inst;
            inst = new PlispInstance(StepBudget);
            UnityValues.Install(inst);
            HostApi.RegisterAll(inst);
            var prelude = Resources.Load<TextAsset>("plisp-unity");
            if (prelude == null) throw new InvalidOperationException("p'lisp: Resources/plisp-unity.txt is missing from the package");
            inst.Eval(prelude.text);
            step = inst.Resolve("plisp.unity.rt/step");
            add = inst.Resolve("plisp.unity.rt/add!");
            message = inst.Resolve("plisp.unity.rt/message!");
            remove = inst.Resolve("plisp.unity.rt/remove!");
            reloaded = inst.Resolve("plisp.unity.rt/reloaded!");
            defines = inst.Resolve("plisp.unity.rt/defines?");
            InstallPlayerLoop();
            Application.quitting += Shutdown;
            StartNrepl();
            return inst;
        }

        /// <summary>Close the instance. Called on leaving play mode and before a domain reload: native
        /// callbacks into this domain must not outlive it.</summary>
        public static void Shutdown()
        {
            Application.quitting -= Shutdown;
            StopNrepl();
            RemovePlayerLoop();
            if (inst != null) inst.Dispose();
            inst = null;
            loaded.Clear();
            ids.Clear();
            pending.Clear();
            crossing = 0;
        }

        // ---- scripts --------------------------------------------------------------------------------------

        static void Load(PlispScript s)
        {
            if (loaded.TryGetValue(s.Namespace, out var had) && had == s) return;
            Eval(s.Source, s.name + ".plisp");
            loaded[s.Namespace] = s;
        }

        /// <summary>Evaluate a script again in the running game (hot reload). State maps stay.</summary>
        public static void Reload(PlispScript s)
        {
            if (!Running || s == null || string.IsNullOrEmpty(s.Namespace)) return;
            if (!loaded.ContainsKey(s.Namespace)) return; // nothing uses it yet
            try
            {
                Eval(s.Source, s.name + ".plisp");
                loaded[s.Namespace] = s;
                Cross(() => inst.Call(reloaded, inst.String(s.Namespace)));
                Debug.Log("p'lisp: reloaded " + s.Namespace);
            }
            catch (PlispException e) { Debug.LogError("p'lisp: " + s.name + ".plisp: " + e.Message); }
        }

        /// <summary>Evaluate text in the game's instance and print the result (the REPL window uses it).</summary>
        public static string Eval(string src, string where = "repl")
        {
            var p = Ensure();
            var f = p.FramePush();
            try { return p.Print(p.Eval(src)); }
            finally { p.FramePop(f); }
        }

        // ---- objects --------------------------------------------------------------------------------------

        /// <summary>Register a behaviour with the runtime. PlispBehaviour does this itself as it wakes; the editor
        /// calls it for objects already in a scene. Does nothing if it is registered already.</summary>
        public static void Add(PlispBehaviour b)
        {
            if (Running && ids.ContainsKey(b)) return;
            if (b.Script == null)
            {
                if (Application.isPlaying) Debug.LogWarning("p'lisp: " + b.name + " has a PlispBehaviour with no script", b);
                return;
            }
            if (string.IsNullOrEmpty(b.Script.Namespace)) { Debug.LogError("p'lisp: " + b.Script.name + ".plisp has no (ns ...) form", b); return; }
            var p = Ensure();
            // An object made during a crossing (u/instantiate in on-update) whose script is new waits until the
            // crossing ends: loading runs an `ns` form, and an `ns` inside a running call leaves the suspended
            // caller in the wrong namespace (calc-core keeps a namespace that a call entered).
            if (crossing > 0 && !(loaded.TryGetValue(b.Script.Namespace, out var had) && had == b.Script))
            {
                if (!pending.Contains(b)) pending.Add(b);
                return;
            }
            try { Load(b.Script); }
            catch (PlispException e) { Debug.LogError("p'lisp: " + b.Script.name + ".plisp: " + e.Message, b); return; }
            // In edit mode only scripts with (def execute-always true) run, as [ExecuteAlways] C# scripts do.
            if (!Application.isPlaying)
            {
                bool always = false;
                Cross(() => { always = inst.ToBool(inst.Call(inst.Resolve("plisp.unity.rt/edit?"), inst.String(b.Script.Namespace))); });
                if (!always) return;
            }
            long id = p.Objects.IdOf(b);
            ids[b] = id;
            Cross(() => Report(p.Call(add, p.Int(id), p.String(b.Script.Namespace), p.ObjectRef(b), p.Map()), b));
            if (Defines(b, "on-trigger-enter-2d", "on-trigger-exit-2d", "on-collision-enter-2d", "on-collision-exit-2d"))
                if (b.GetComponent<PlispEvents2D>() == null) b.gameObject.AddComponent<PlispEvents2D>();
            if (Defines(b, "on-trigger-enter", "on-trigger-exit", "on-collision-enter", "on-collision-exit"))
                if (b.GetComponent<PlispEvents3D>() == null) b.gameObject.AddComponent<PlispEvents3D>();
        }

        static bool Defines(PlispBehaviour b, params string[] fs)
        {
            foreach (var f in fs)
            {
                bool yes = false;
                Cross(() => { yes = inst.ToBool(inst.Call(defines, inst.String(b.Script.Namespace), inst.String(f))); });
                if (yes) return true;
            }
            return false;
        }

        internal static void Remove(PlispBehaviour b)
        {
            pending.Remove(b);
            if (!Running || !ids.TryGetValue(b, out var id)) return;
            ids.Remove(b);
            Cross(() => Report(inst.Call(remove, inst.Int(id)), b));
            inst.Objects.Release(id);
        }

        /// <summary>Call the object's function fname with C# or p'lisp (uint handle) arguments.</summary>
        public static void Message(PlispBehaviour b, string fname, params object[] args)
        {
            if (!Running || !ids.TryGetValue(b, out var id)) return;
            Cross(() =>
            {
                var hs = new uint[args.Length];
                for (int i = 0; i < args.Length; i++) hs[i] = args[i] is uint h ? h : inst.ToVal(args[i]);
                Report(inst.Call(message, inst.Int(id), inst.String(fname), inst.Vector(hs)), b);
            });
        }

        /// <summary>One of a script's values for the Inspector: Value is long, double, bool or double[]. Min and
        /// Max come from an :export schema on the def, such as (def ^{:export [:double {:min 0 :max 30}]} speed 7).</summary>
        public class Tunable
        {
            public string Name;
            public object Value;
            public double? Min, Max;
        }

        /// <summary>The script's numbers, booleans and small number vectors (its public defs).</summary>
        public static List<Tunable> Tunables(PlispBehaviour b)
        {
            var r = new List<Tunable>();
            if (!Running || b == null || b.Script == null || !ids.ContainsKey(b)) return r;
            Cross(() =>
            {
                var v = inst.Call(inst.Resolve("plisp.unity.rt/tunables"), inst.String(b.Script.Namespace));
                int n = inst.Count(v);
                for (int i = 0; i < n; i++)
                {
                    var row = inst.Nth(v, i);
                    var x = inst.Nth(row, 1);
                    var k = inst.KindOf(x);
                    object val = k == Kind.Bool ? inst.ToBool(x)
                        : k == Kind.Vector ? inst.ToDoubles(x)
                        : k == Kind.Int ? inst.ToInt(x) : (object)inst.ToDouble(x);
                    var lo = inst.Nth(row, 2);
                    var hi = inst.Nth(row, 3);
                    r.Add(new Tunable
                    {
                        Name = inst.ToStr(inst.Nth(row, 0)),
                        Value = val,
                        Min = inst.KindOf(lo) == Kind.Nil ? (double?)null : inst.ToDouble(lo),
                        Max = inst.KindOf(hi) == Kind.Nil ? (double?)null : inst.ToDouble(hi),
                    });
                }
            });
            return r;
        }

        /// <summary>Change one of the script's defs in the running game (the Inspector uses it).</summary>
        public static void Tune(PlispBehaviour b, string name, object value)
        {
            if (!Running || b == null || b.Script == null) return;
            Cross(() => Report(inst.Call(inst.Resolve("plisp.unity.rt/tune!"), inst.String(b.Script.Namespace),
                inst.String(name), inst.ToVal(value)), b));
        }

        public static string StateOf(PlispBehaviour b)
        {
            if (!Running || !ids.TryGetValue(b, out var id)) return "";
            return Eval("(plisp.unity.rt/state-of " + id + ")");
        }

        /// <summary>One crossing into p'lisp, with its handles released after.</summary>
        static void Cross(Action a)
        {
            var f = inst.FramePush();
            crossing++;
            try { a(); }
            catch (PlispException e) { Debug.LogError("p'lisp: " + e.Message); }
            finally
            {
                crossing--;
                if (Running) inst.FramePop(f);
            }
            if (crossing == 0 && pending.Count > 0 && Running)
            {
                var now = pending.ToArray();
                pending.Clear();
                foreach (var b in now) if (b != null && !ids.ContainsKey(b)) Add(b);
            }
        }

        static void Report(uint err, UnityEngine.Object ctx)
        {
            if (err == 0) return;
            if (inst.KindOf(err) == Kind.String) Debug.LogError("p'lisp: " + inst.ToStr(err), ctx);
        }

        // ---- the player loop: one crossing per phase -------------------------------------------------------

        struct PlispUpdate { }
        struct PlispFixedUpdate { }
        struct PlispLateUpdate { }

        static void Step(string phase, float dt)
        {
            // In edit mode the editor drives on-update itself (EditorTick), at its own pace.
            if (!Application.isPlaying) return;
            StepNow(phase, dt);
        }

        static void StepNow(string phase, float dt)
        {
            if (!Running || ids.Count == 0) return;
            Cross(() =>
            {
                var errs = inst.Call(step, inst.String(phase), inst.Double(dt));
                int n = inst.Count(errs);
                for (int i = 0; i < n; i++) Debug.LogError("p'lisp: " + inst.ToStr(inst.Nth(errs, i)));
            });
        }

        /// <summary>Edit mode: the editor calls this from EditorApplication.update. Serves nREPL and runs
        /// on-update for the execute-always scripts. Returns true when any script ran, so the editor repaints.</summary>
        public static bool EditorTick(float dt)
        {
            if (Application.isPlaying || !Running) return false;
            PollNrepl();
            if (ids.Count == 0) return false;
            StepNow("on-update", dt);
            return true;
        }

        /// <summary>Open the instance in the editor without playing, for live eval and execute-always scripts.</summary>
        public static void StartInEditor()
        {
            if (Application.isPlaying) return;
            try { Ensure(); }
            catch (Exception e) { Debug.LogWarning("p'lisp: could not start in the editor: " + e.Message); }
        }

        static void OnUpdate()
        {
            PollNrepl();
            Step("on-update", Time.deltaTime);
        }

        static void OnFixedUpdate() => Step("on-fixed-update", Time.fixedDeltaTime);
        static void OnLateUpdate() => Step("on-late-update", Time.deltaTime);

        static void InstallPlayerLoop()
        {
            if (loopInstalled) return;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            Insert(ref loop, typeof(Update), typeof(PlispUpdate), OnUpdate);
            Insert(ref loop, typeof(FixedUpdate), typeof(PlispFixedUpdate), OnFixedUpdate);
            Insert(ref loop, typeof(PreLateUpdate), typeof(PlispLateUpdate), OnLateUpdate);
            PlayerLoop.SetPlayerLoop(loop);
            loopInstalled = true;
        }

        static void RemovePlayerLoop()
        {
            if (!loopInstalled) return;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            Strip(ref loop);
            PlayerLoop.SetPlayerLoop(loop);
            loopInstalled = false;
        }

        static void Insert(ref PlayerLoopSystem loop, Type phase, Type mine, PlayerLoopSystem.UpdateFunction fn)
        {
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                if (loop.subSystemList[i].type != phase) continue;
                var subs = new List<PlayerLoopSystem>(loop.subSystemList[i].subSystemList ?? new PlayerLoopSystem[0]);
                subs.Add(new PlayerLoopSystem { type = mine, updateDelegate = fn });
                loop.subSystemList[i].subSystemList = subs.ToArray();
                return;
            }
        }

        static void Strip(ref PlayerLoopSystem loop)
        {
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                var subs = loop.subSystemList[i].subSystemList;
                if (subs == null) continue;
                loop.subSystemList[i].subSystemList = Array.FindAll(subs, s =>
                    s.type != typeof(PlispUpdate) && s.type != typeof(PlispFixedUpdate) && s.type != typeof(PlispLateUpdate));
            }
        }

        // ---- nREPL (plisp_nrepl.h, batch 2) -----------------------------------------------------------------

        static string PortFile => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", ".nrepl-port");

        static void StartNrepl()
        {
            if (!Application.isEditor || !NreplInEditor) return;
            try
            {
                if (PlispNative.plisp_nrepl_start(inst.Ptr, NreplPort, out nrepl) != Status.Ok)
                {
                    Debug.LogWarning("p'lisp: nREPL did not start on port " + NreplPort + ": " + inst.LastError());
                    nrepl = IntPtr.Zero;
                    return;
                }
                PlispNative.plisp_nrepl_port(nrepl, out var port);
                File.WriteAllText(PortFile, port.ToString());
                Debug.Log("p'lisp: nREPL on 127.0.0.1:" + port + ". Connect Calva or CIDER to it.");
            }
            catch (EntryPointNotFoundException)
            {
                nrepl = IntPtr.Zero;
                Debug.Log("p'lisp: this native library has no nREPL yet. Hot reload works: save a .plisp file while playing.");
            }
        }

        static void PollNrepl()
        {
            if (nrepl == IntPtr.Zero) return;
            var f = inst.FramePush();
            try { PlispNative.plisp_nrepl_poll(nrepl, 0); }
            finally { if (Running) inst.FramePop(f); }
        }

        static void StopNrepl()
        {
            if (nrepl == IntPtr.Zero) return;
            try { PlispNative.plisp_nrepl_stop(nrepl); } catch (EntryPointNotFoundException) { }
            nrepl = IntPtr.Zero;
        }
    }
}
