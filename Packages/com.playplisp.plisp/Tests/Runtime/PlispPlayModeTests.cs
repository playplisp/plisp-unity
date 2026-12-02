using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PLisp.Tests
{
    /// <summary>The package in a real player loop with the real native library. Run them in a project that
    /// lists "com.playplisp.plisp" under "testables" (the repo's Demo project does): Window > General > Test
    /// Runner > PlayMode, or unity -batchmode -runTests -testPlatform PlayMode.</summary>
    public class PlispPlayModeTests
    {
        const string Mover = @"
(ns test.mover (:require [plisp.unity :as u]))
(def step [0.5 0 0])
(defn awake [self state] (assoc state :frames 0))
(defn on-update [self state dt]
  (u/translate! self step)
  (update state :frames inc))";

        readonly System.Collections.Generic.List<GameObject> made = new System.Collections.Generic.List<GameObject>();

        PlispBehaviour Spawn(string name, string src, string ns)
        {
            var go = new GameObject(name);
            made.Add(go);
            go.SetActive(false);
            var b = go.AddComponent<PlispBehaviour>();
            b.Script = PlispScript.Create(src, ns);
            go.SetActive(true);
            return b;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var go in made) if (go != null) Object.Destroy(go);
            made.Clear();
            PlispRuntime.Shutdown();
        }

        [Test]
        public void TheNativeLibraryLoadsAndEvaluates()
        {
            Assert.AreEqual("3", PlispRuntime.Eval("(+ 1 2)"));
        }

        [UnityTest]
        public IEnumerator AScriptMovesItsObjectEveryFrame()
        {
            var b = Spawn("Mover", Mover, "test.mover");
            yield return null;
            yield return null;
            yield return null;
            Assert.Greater(b.transform.position.x, 0.9f, "a decimal step [0.5 0 0] typed in the script moves the object");
            StringAssert.Contains(":frames", b.State);
        }

        [UnityTest]
        public IEnumerator ReloadingAScriptKeepsTheObjectsState()
        {
            var b = Spawn("Mover", Mover, "test.mover");
            yield return null;
            yield return null;
            PlispRuntime.Reload(PlispScript.Create(Mover.Replace("[0.5 0 0]", "[0 2 0]"), "test.mover"));
            var y = b.transform.position.y;
            yield return null;
            Assert.Greater(b.transform.position.y, y + 1.5f);
            StringAssert.DoesNotContain(":frames 0}", b.State);
        }
    }
}
