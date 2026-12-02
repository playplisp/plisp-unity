using System.IO;
using System.Net.Sockets;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace PLisp.Tests
{
    /// <summary>Edit mode in the real editor: execute-always scripts, the Inspector's values, and nREPL with no
    /// Play. Window > General > Test Runner > EditMode, or unity -batchmode -runTests -testPlatform EditMode.</summary>
    public class PlispEditModeTests
    {
        const string Spinner = @"
(ns test.spinner (:require [plisp.unity :as u]))
(def execute-always true)
(def ^{:export [:double {:min 0 :max 10}]} step 1)
(defn on-update [self state dt] (u/translate! self [(:step state) 0 0]) state)";

        GameObject go;

        [SetUp]
        public void SetUp() => PlispRuntime.Shutdown();

        [TearDown]
        public void TearDown()
        {
            if (go != null) Object.DestroyImmediate(go);
            PlispRuntime.Shutdown();
        }

        PlispBehaviour Spawn(string src, string ns)
        {
            go = new GameObject("Spinner");
            go.SetActive(false);
            var b = go.AddComponent<PlispBehaviour>();
            b.Script = PlispScript.Create(src, ns);
            go.SetActive(true);
            return b;
        }

        [Test]
        public void AnExecuteAlwaysScriptRunsWithoutPlay()
        {
            Assert.IsFalse(Application.isPlaying);
            var b = Spawn(Spinner, "test.spinner");
            Assert.IsTrue(PlispRuntime.EditorTick(0.016f));
            Assert.AreEqual(1f, b.transform.position.x, 1e-4);
            var step = PlispRuntime.Fields(b).Find(t => t.Name == "step");
            Assert.AreEqual(0.0, step.Min);
            Assert.AreEqual(10.0, step.Max);
            Assert.IsFalse(step.Overridden);
            PlispRuntime.SetField(b, "step", 3.0);
            PlispRuntime.EditorTick(0.016f);
            Assert.AreEqual(4f, b.transform.position.x, 1e-4);
            Assert.AreEqual("3.0", b.SavedField("step"), "an Inspector value is saved on this object");
            Assert.IsTrue(PlispRuntime.Fields(b).Find(t => t.Name == "step").Overridden);
        }

        [Test]
        public void AScriptWithoutExecuteAlwaysWaitsForPlay()
        {
            var b = Spawn("(ns test.still (:require [plisp.unity :as u])) (defn on-update [self state dt] (u/translate! self [1 0 0]) state)", "test.still");
            PlispRuntime.EditorTick(0.016f);
            Assert.AreEqual(0f, b.transform.position.x);
        }

        [Test]
        public void NreplEvaluatesIntoTheEditorWithoutPlay()
        {
            var b = Spawn(Spinner, "test.spinner");
            var portFile = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".nrepl-port");
            Assert.IsTrue(File.Exists(portFile), "the editor wrote .nrepl-port");
            int port = int.Parse(File.ReadAllText(portFile).Trim());
            using (var c = new TcpClient("127.0.0.1", port))
            {
                var s = c.GetStream();
                const string code = "(def step 5) (+ 1 2)";
                var msg = "d4:code" + Encoding.UTF8.GetByteCount(code) + ":" + code + "2:id1:12:ns12:test.spinner2:op4:evale";
                var bytes = Encoding.UTF8.GetBytes(msg);
                s.Write(bytes, 0, bytes.Length);
                var got = new StringBuilder();
                var buf = new byte[4096];
                var until = System.DateTime.Now.AddSeconds(10);
                while (System.DateTime.Now < until && !got.ToString().Contains("4:done"))
                {
                    PlispRuntime.EditorTick(0f);
                    while (c.Available > 0) got.Append(Encoding.UTF8.GetString(buf, 0, s.Read(buf, 0, buf.Length)));
                    System.Threading.Thread.Sleep(10);
                }
                StringAssert.Contains("5:value1:3", got.ToString());
            }
            var before = b.transform.position.x;
            PlispRuntime.EditorTick(0.016f);
            Assert.AreEqual(5f, b.transform.position.x - before, 1e-4, "a def changed over nREPL is the new default of an object that follows it");
        }
    }
}
