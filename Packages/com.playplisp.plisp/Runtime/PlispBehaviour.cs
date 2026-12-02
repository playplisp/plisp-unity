using System;
using UnityEngine;

namespace PLisp
{
    /// <summary>Runs a p'lisp namespace on its GameObject. The namespace's functions (awake, start, on-update,
    /// on-fixed-update, on-late-update, on-enable, on-disable, on-destroy, the physics messages) are called with
    /// self, the object's state map and any arguments, and return the next state.</summary>
    [AddComponentMenu("p'lisp/p'lisp Behaviour")]
    /// <summary>Runs a .plisp script on this GameObject. In edit mode only a script with
    /// (def execute-always true) runs, as a C# script with [ExecuteAlways] does.</summary>
    [ExecuteAlways]
    public class PlispBehaviour : MonoBehaviour
    {
        [SerializeField] PlispScript script;

        public PlispScript Script { get => script; set => script = value; }

        /// <summary>Raised by (plisp.unity/emit self :name args...).</summary>
        public event Action<string, object[]> Emitted;

        internal void RaiseEmitted(string name, object[] args) => Emitted?.Invoke(name, args);

        /// <summary>Call one of the script's functions from C#: Call("on-hit", 3).</summary>
        public void Call(string fname, params object[] args) => PlispRuntime.Message(this, fname, args);

        /// <summary>The object's state map, printed (for debugging).</summary>
        public string State => PlispRuntime.StateOf(this);

        void Awake() => PlispRuntime.Add(this);
        void Start() => PlispRuntime.Message(this, "start");
        void OnEnable()
        {
            // After a script recompile in edit mode Unity calls OnEnable again but not Awake.
            PlispRuntime.Add(this);
            PlispRuntime.Message(this, "on-enable");
        }
        void OnDisable() => PlispRuntime.Message(this, "on-disable");
        void OnDestroy() => PlispRuntime.Remove(this);
    }

    /// <summary>Added only when a script defines 2D physics functions, so other objects pay nothing.</summary>
    [AddComponentMenu("")]
    public class PlispEvents2D : MonoBehaviour
    {
        void Send(string f, object arg)
        {
            foreach (var b in GetComponents<PlispBehaviour>()) PlispRuntime.Message(b, f, arg);
        }

        void OnTriggerEnter2D(Collider2D other) => Send("on-trigger-enter-2d", other.gameObject);
        void OnTriggerExit2D(Collider2D other) => Send("on-trigger-exit-2d", other.gameObject);
        void OnCollisionEnter2D(Collision2D c) => Send("on-collision-enter-2d", c.gameObject);
        void OnCollisionExit2D(Collision2D c) => Send("on-collision-exit-2d", c.gameObject);
    }

    /// <summary>The 3D twin of PlispEvents2D.</summary>
    [AddComponentMenu("")]
    public class PlispEvents3D : MonoBehaviour
    {
        void Send(string f, object arg)
        {
            foreach (var b in GetComponents<PlispBehaviour>()) PlispRuntime.Message(b, f, arg);
        }

        void OnTriggerEnter(Collider other) => Send("on-trigger-enter", other.gameObject);
        void OnTriggerExit(Collider other) => Send("on-trigger-exit", other.gameObject);
        void OnCollisionEnter(Collision c) => Send("on-collision-enter", c.gameObject);
        void OnCollisionExit(Collision c) => Send("on-collision-exit", c.gameObject);
    }
}
