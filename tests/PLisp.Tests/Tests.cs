using System;
using System.IO;
using System.Linq;
using PLisp;
using PLisp.Interop;
using UnityEngine;
using UnityEngine.LowLevel;
using Xunit;

// Every test here shares one native library and PlispRuntime's statics, so they run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PLisp.Tests
{
    public class InstanceTests
    {
        [Fact]
        public void EvaluatesAndPrints()
        {
            using var p = new PlispInstance();
            Assert.Equal("3", p.Print(p.Eval("(+ 1 2)")));
        }

        [Fact]
        public void ValuesCrossBothWays()
        {
            using var p = new PlispInstance();
            UnityValuesShim.Install(p);
            var v = p.ToVal(new Vector3(1.5f, -2f, 0.25f));
            Assert.Equal("[1.5 -2.0 0.25]", p.Print(v));
            var back = (Vector3)p.FromVal(v, typeof(Vector3));
            Assert.Equal(-2f, back.y);
            Assert.Equal("{:a 1, :b [\"x\" :y]}", p.Print(p.Eval("{:a 1 :b [\"x\" :y]}")));
            Assert.Equal(KeyCode.LeftArrow, p.FromVal(p.Keyword("left-arrow"), typeof(KeyCode)));
            Assert.Equal(":left-arrow", p.Print(p.ToVal(KeyCode.LeftArrow)));
            var obj = new object();
            var r = p.ToVal(obj);
            Assert.Same(obj, p.ObjectOf(r));
        }

        [Fact]
        public void HostFunctionErrorsBecomeScriptErrors()
        {
            using var p = new PlispInstance();
            p.Register("t", "boom", (q, a) => throw new InvalidOperationException("no"));
            p.Register("t", "add", (q, a) => q.Int(a.Sum(x => q.ToInt(x))));
            Assert.Equal("6", p.Print(p.Eval("(t/add 1 2 3)")));
            var e = Assert.Throws<PlispException>(() => p.Eval("(t/boom)"));
            Assert.Contains("t/boom: no", e.Message);
            Assert.Equal("\"caught\"", p.Print(p.Eval("(try (t/boom) (catch :default e \"caught\"))")));
        }

        [Fact]
        public void Names()
        {
            Assert.Equal("MoveTowards", Interop.Names.Pascal("move-towards"));
            Assert.Equal("localScale", Interop.Names.Camel("local-scale"));
            Assert.Equal("fixed-update", Interop.Names.Kebab("FixedUpdate"));
            Assert.Equal("left-arrow", Interop.Names.Kebab("LeftArrow"));
        }
    }

    public class Thing
    {
        public int hits;
        public Vector3 where;
        public int Hit(int n) => hits += n;
        public string Hit(string s) => "hit " + s;
        public static int Twice(int x) => x * 2;
    }

    public class ReflectTests
    {
        [Fact]
        public void CallsGetsAndSetsByKebabName()
        {
            using var p = new PlispInstance();
            UnityValuesShim.Install(p);
            HostApiShim.Register(p);
            var t = new Thing();
            p.Register("t", "thing", (q, a) => q.ToVal(t));
            Assert.Equal("3", p.Print(p.Eval("(plisp.unity/call (t/thing) :hit 3)")));
            Assert.Equal("\"hit me\"", p.Print(p.Eval("(plisp.unity/call (t/thing) :hit \"me\")")));
            p.Eval("(plisp.unity/set! (t/thing) [:where :y] 4.5)");
            Assert.Equal(4.5f, t.where.y);
            Assert.Equal("[0.0 4.5 0.0]", p.Print(p.Eval("(plisp.unity/get (t/thing) :where)")));
            Assert.Equal("14", p.Print(p.Eval("(plisp.unity/call-static \"PLisp.Tests.Thing\" :twice 7)")));
        }
    }

    public class RuntimeTests : IDisposable
    {
        static readonly string Prelude = Path.Combine(AppContext.BaseDirectory, "../../../../../Packages/com.playplisp.plisp/Runtime/Resources/plisp-unity.txt");

        public RuntimeTests()
        {
            Resources.PreludePath = Path.GetFullPath(Prelude);
            UnityEngine.Debug.Logs.Clear();
            Input.Axes.Clear();
        }

        public void Dispose() => PlispRuntime.Shutdown();

        static PlispBehaviour Spawn(string name, string src)
        {
            var go = new GameObject(name) { activeSelf = false };
            var b = go.AddComponent<PlispBehaviour>();
            b.Script = PlispScript.Create(src, PlispScript.ReadNamespace(src));
            b.Script.name = name;
            go.SetActive(true);
            b.SendMessageStart();
            return b;
        }

        const string Mover = @"
(ns demo.mover
  (:require [plisp.unity :as u]))
(def speed 2)
(defn awake [self state] (assoc state :frames 0))
(defn on-update [self state dt]
  (u/translate! self [(* speed (u/axis ""Horizontal"")) 0 0])
  (update state :frames inc))";

        [Fact]
        public void ABehaviourMovesEachFrameAndKeepsItsState()
        {
            var b = Spawn("Ship", Mover);
            Input.Axes["Horizontal"] = 1;
            PlayerLoop.RunFrame();
            PlayerLoop.RunFrame();
            Assert.Equal(4f, b.transform.position.x);
            Assert.Equal("{:frames 2}", b.State);
            Assert.DoesNotContain(UnityEngine.Debug.Logs, l => l.StartsWith("error"));
        }

        [Fact]
        public void HotReloadChangesCodeAndKeepsState()
        {
            var b = Spawn("Ship", Mover);
            Input.Axes["Horizontal"] = 1;
            PlayerLoop.RunFrame();
            var changed = Mover.Replace("(def speed 2)", "(def speed 10)");
            var s2 = PlispScript.Create(changed, "demo.mover");
            s2.name = "Ship";
            PlispRuntime.Reload(s2);
            PlayerLoop.RunFrame();
            Assert.Equal(12f, b.transform.position.x);
            Assert.Equal("{:frames 2}", b.State);
        }

        [Fact]
        public void ABrokenScriptLogsOnceAndOthersRunOn()
        {
            Spawn("Bad", "(ns demo.bad) (defn on-update [self state dt] (/ 1 0))");
            var good = Spawn("Ship", Mover);
            Input.Axes["Horizontal"] = 1;
            PlayerLoop.RunFrame();
            PlayerLoop.RunFrame();
            Assert.Single(UnityEngine.Debug.Logs, l => l.StartsWith("error") && l.Contains("demo.bad/on-update"));
            Assert.Equal(4f, good.transform.position.x);
        }

        [Fact]
        public void ASpawnerInstantiatesScriptedObjectsFromInsideAFrame()
        {
            var rock = new GameObject("Rock") { activeSelf = false };
            var rb = rock.AddComponent<PlispBehaviour>();
            rb.Script = PlispScript.Create("(ns demo.rock (:require [plisp.unity :as u])) (defn on-update [self state dt] (u/translate! self [0 -1 0]) state)", "demo.rock");
            var spawner = Spawn("Spawner", @"
(ns demo.spawner (:require [plisp.unity :as u]))
(defn set-template [self state t] (assoc state :template t))
(defn on-update [self state dt]
  (when-let [t (:template state)]
    (let [r (u/instantiate t [0 5 0])]
      (u/active! r true)))
  state)");
            PlispRuntime.Message(spawner, "set-template", rock);
            PlayerLoop.RunFrame();
            PlayerLoop.RunFrame();
            var clones = GameObject.all.Where(g => g.name == "Rock(Clone)" && !g.destroyed).ToList();
            Assert.Equal(2, clones.Count);
            Assert.True(!UnityEngine.Debug.Logs.Any(l => l.StartsWith("error")), string.Join("\n", UnityEngine.Debug.Logs));
            Assert.Equal(4f, clones[0].transform.position.y); // spawned at 5, moved one frame
        }

        [Fact]
        public void SendCallsAnotherScriptWithOnlyTheArgumentsGiven()
        {
            var ship = Spawn("SendTarget", "(ns demo.target) (defn on-hit [self state] (update state :hits (fnil inc 0))) (defn on-update [self state dt] state)");
            Spawn("Rock", "(ns demo.sender (:require [plisp.unity :as u])) (defn on-update [self state dt] (u/send (u/find \"SendTarget\") :on-hit) state)");
            PlayerLoop.RunFrame();
            Assert.True(!UnityEngine.Debug.Logs.Any(l => l.StartsWith("error")), string.Join("\n", UnityEngine.Debug.Logs));
            Assert.Equal("{:hits 1}", ship.State);
        }

        const string Field = @"
(ns demo.field (:require [plisp.unity :as u]))
(def ^{:export [:double {:min 0 :max 30}]} speed 2)
(def spin -90)
(defn on-update [self state dt]
  (u/translate! self [(:speed state) 0 0])
  state)";

        static PlispRuntime.FieldRow Row(PlispBehaviour b, string name) => PlispRuntime.Fields(b).Single(t => t.Name == name);

        [Fact]
        public void AnExportedDefIsAFieldOfEachObjectWithASlider()
        {
            var b = Spawn("FieldA", Field);
            var rows = PlispRuntime.Fields(b);
            Assert.Single(rows); // spin has no :export, so it is not a field
            Assert.Equal(2.0, Convert.ToDouble(rows[0].Value));
            Assert.Equal(0, rows[0].Min);
            Assert.Equal(30, rows[0].Max);
            Assert.False(rows[0].Overridden);
            Assert.Contains(":speed 2", b.State);
        }

        [Fact]
        public void TheInspectorChangesOneObjectOnlyAndSavesItsValue()
        {
            var a = Spawn("FieldA", Field);
            var b = Spawn("FieldB", Field);
            PlispRuntime.SetField(a, "speed", 10.0);
            PlayerLoop.RunFrame();
            Assert.Equal(10f, a.transform.position.x);
            Assert.Equal(2f, b.transform.position.x);
            Assert.True(Row(a, "speed").Overridden);
            Assert.False(Row(b, "speed").Overridden);
            Assert.Equal("10.0", a.SavedField("speed"));
            Assert.Null(b.SavedField("speed"));
            PlispRuntime.RevertField(a, "speed");
            Assert.Null(a.SavedField("speed"));
            Assert.Equal(2.0, Convert.ToDouble(Row(a, "speed").Value));
        }

        [Fact]
        public void ASavedValueIsTheObjectsStartingState()
        {
            var go = new GameObject("FieldSaved") { activeSelf = false };
            var b = go.AddComponent<PlispBehaviour>();
            b.Script = PlispScript.Create(Field, "demo.field");
            b.SaveField("speed", "5");
            go.SetActive(true);
            b.SendMessageStart();
            PlayerLoop.RunFrame();
            Assert.Equal(5f, b.transform.position.x);
            Assert.True(Row(b, "speed").Overridden);
        }

        [Fact]
        public void ANewDefaultReachesObjectsThatFollowItButNotChangedOnes()
        {
            var plain = Spawn("FieldA", Field);
            var own = Spawn("FieldB", Field);
            var lives = Spawn("Lives", "(ns demo.lives) (def ^{:export [:int {:min 0 :max 9}]} lives 3) (defn on-hit [self state] (update state :lives dec)) (defn on-update [self state dt] state)");
            PlispRuntime.SetField(own, "speed", 7.0);
            PlispRuntime.Message(lives, "on-hit");
            PlispRuntime.Eval("(+ 1 2)");
            PlayerLoop.RunFrame();
            Assert.Contains(":lives 2", lives.State); // an eval that changes no def touches no field
            PlispRuntime.Eval("(ns demo.field) (def ^{:export [:double {:min 0 :max 30}]} speed 4)");
            PlispRuntime.Eval("(ns demo.lives) (def ^{:export [:int {:min 0 :max 9}]} lives 5)");
            PlayerLoop.RunFrame();
            Assert.Equal(2f + 4f, plain.transform.position.x);
            Assert.Equal(14f, own.transform.position.x);
            Assert.Contains(":lives 2", lives.State); // the script changed it: game state, kept
        }

        [Fact]
        public void SetFieldFromAScriptIsLikeTheInspector()
        {
            var b = Spawn("FieldSetTarget", Field);
            Spawn("Setter", "(ns demo.setter (:require [plisp.unity :as u])) (defn on-update [self state dt] (when-not (:done state) (u/set-field! (u/find \"FieldSetTarget\") :speed 9)) (assoc state :done true))");
            PlayerLoop.RunFrame();
            Assert.True(!UnityEngine.Debug.Logs.Any(l => l.StartsWith("error")), string.Join("\n", UnityEngine.Debug.Logs));
            PlayerLoop.RunFrame();
            Assert.Equal("9", b.SavedField("speed"));
            Assert.True(Row(b, "speed").Overridden);
            Assert.Contains(":speed 9", b.State);
        }

        [Fact]
        public void SetFieldOnItselfInAMessageIsKept()
        {
            var b = Spawn("SelfSet", "(ns demo.selfset (:require [plisp.unity :as u])) (def ^{:export [:double]} speed 2) (defn on-boost [self state] (u/set-field! self :speed 20) state) (defn on-update [self state dt] state)");
            PlispRuntime.Message(b, "on-boost");
            Assert.True(!UnityEngine.Debug.Logs.Any(l => l.StartsWith("error")), string.Join("\n", UnityEngine.Debug.Logs));
            Assert.Contains(":speed 20", b.State);
            var row = Row(b, "speed");
            Assert.True(row.Overridden);
            Assert.Equal("double", row.Type);
        }

        [Fact]
        public void SavedFieldsKeepTheirOrderWhenAValueChanges()
        {
            var b = new GameObject("Order").AddComponent<PlispBehaviour>();
            b.SaveField("spin", "1"); b.SaveField("alpha", "2"); b.SaveField("spin", "3");
            Assert.Equal(new[] { "alpha", "spin" }, b.SavedFields.Select(f => f.name).ToArray());
            Assert.Equal("3", b.SavedField("spin"));
        }

        [Fact]
        public void InEditModeOnlyExecuteAlwaysScriptsRunAndTheEditorDrivesThem()
        {
            Application.isPlaying = false;
            try
            {
                var still = Spawn("EditStill", "(ns demo.still (:require [plisp.unity :as u])) (def ^{:export [:double]} step 2) (defn on-update [self state dt] (u/translate! self [1 0 0]) state)");
                var always = Spawn("EditAlways", "(ns demo.always (:require [plisp.unity :as u])) (def execute-always true) (def ^{:export [:double {:min 0 :max 5}]} step 1) (defn on-update [self state dt] (u/translate! self [(:step state) 0 0]) state)");
                PlayerLoop.RunFrame(); // the player loop does nothing in edit mode
                Assert.Equal(0f, always.transform.position.x);
                Assert.True(PlispRuntime.EditorTick(0.016f));
                Assert.Equal(1f, always.transform.position.x);
                Assert.Equal(0f, still.transform.position.x);
                Assert.Equal(2.0, Convert.ToDouble(Row(still, "step").Value)); // a field shows without running
                Assert.DoesNotContain(PlispRuntime.Fields(always), t => t.Name == "execute-always");
                PlispRuntime.SetField(always, "step", 3.0);
                PlispRuntime.EditorTick(0.016f);
                Assert.Equal(4f, always.transform.position.x);
                Assert.Equal("1", PlispRuntime.Eval("demo.always/step")); // the def stays the default
                Assert.Equal("3.0", always.SavedField("step"));
            }
            finally { Application.isPlaying = true; }
        }

        [Fact]
        public void ShutdownRemovesThePlayerLoopSteps()
        {
            Spawn("Ship", Mover);
            PlispRuntime.Shutdown();
            Assert.False(PlispRuntime.Running);
            Input.Axes["Horizontal"] = 1;
            PlayerLoop.RunFrame(); // nothing runs, nothing throws
        }
    }

    static class Ext
    {
        public static void SendMessageStart(this PlispBehaviour b) =>
            typeof(PlispBehaviour).GetMethod("Start", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(b, null);
    }

    // UnityValues and HostApi are internal to the package; reach them by reflection.
    static class UnityValuesShim
    {
        public static void Install(PlispInstance p) =>
            typeof(PlispRuntime).Assembly.GetType("PLisp.UnityValues").GetMethod("Install").Invoke(null, new object[] { p });
    }

    static class HostApiShim
    {
        public static void Register(PlispInstance p) =>
            typeof(PlispRuntime).Assembly.GetType("PLisp.HostApi").GetMethod("RegisterAll").Invoke(null, new object[] { p });
    }
}
