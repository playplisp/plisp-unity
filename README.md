# p'lisp for Unity

Write Unity game logic in [p'lisp](https://playplisp.com), a small Clojure, and change it while the game runs.

```clojure
(ns demo.ship
  (:require [plisp.unity :as u]))

(def speed 7)

(defn on-update [self state dt]
  (let [dir [(u/axis "Horizontal") (u/axis "Vertical") 0]]
    (u/translate! self (u/v* dir (* speed dt)))
    state))
```

Save the file while the game plays and the next frame runs the new code. Each object keeps its state.

**Status: early.** It runs in the Unity editor on desktop. Until the p'lisp runtime publishes its host-function
API, host calls cross as EDN text (the default build); `cargo build --features host` uses the direct path. Live eval from Calva or CIDER arrives with the next
native library. Mobile, consoles and the web come later.

## Try the demo

1. Build the native library for your machine (needs [Rust](https://rustup.rs)): `tools/build-native.sh`
2. Open the `Demo` folder in Unity Hub (Unity 2021.3 or newer).
3. The demo scene opens. Press Play and move the ship with the arrow keys. Dodge the rocks.
4. While it plays, open `Demo/Assets/Scripts/ship.plisp` in any editor. Change `speed` to `20`, or `spin` to
   `-720`, and save. The ship changes at once.
5. **Window > p'lisp > REPL** evaluates forms in the running game, for example
   `(plisp.unity/log "hello")`.

## How scripts work

A script is a namespace in a `.plisp` file. Add a **p'lisp Behaviour** component to a GameObject and drag the
file into its **Script** field. The component calls the functions the namespace defines, each with `self`, the
object's state map and any arguments, and keeps what they return as the next state:

| Function | Called |
|---|---|
| `(awake self state)`, `(start self state)` | Once, as Unity's `Awake` and `Start` |
| `(on-update self state dt)` | Every frame |
| `(on-fixed-update self state dt)`, `(on-late-update self state dt)` | Unity's `FixedUpdate`, `LateUpdate` |
| `(on-enable …)`, `(on-disable …)`, `(on-destroy …)` | As in Unity |
| `(on-trigger-enter-2d self state other)` and the other physics messages | When the object has a collider |
| Any function, from another script (`(u/send obj :on-hit)`) or C# (`behaviour.Call("on-hit")`) | On request |

The per-frame functions are `on-update` and friends, not `update`, so a script never hides
`clojure.core/update`. A missing function costs nothing. An error in one object is logged once; that object
pauses until you save its file again, and the rest of the game runs on.

## `plisp.unity`

| Call | Does |
|---|---|
| `(u/position obj)`, `(u/set-position! obj [x y z])`, `(u/translate! obj v)`, `(u/rotate! obj [x y z])`, `(u/rotation obj)`, `(u/scale! obj v)` | Transform |
| `(u/set-color! obj [r g b a])` | Sprite or material colour |
| `(u/axis "Horizontal")`, `(u/key? :space)`, `(u/key-down? :space)` | Input Manager |
| `(u/find "Ship")`, `(u/child obj "Rock")`, `(u/component obj "Rigidbody2D")`, `(u/add-component obj "AudioSource")` | Finding things |
| `(u/instantiate obj [x y z])`, `(u/active! obj true)`, `(u/destroy obj)` | Making and removing |
| `(u/call obj :method args…)`, `(u/call-static "UnityEngine.Mathf" :perlin-noise x y)`, `(u/get obj :prop)`, `(u/set! obj [:prop :x] v)` | Anything else, through reflection. `:move-towards` means `MoveTowards`, `:local-scale` means `localScale` |
| `(u/send obj :fn args…)`, `(u/emit self :name args…)` | Talk to another script, or raise `PlispBehaviour.Emitted` for C# |
| `(u/screen-bounds)`, `(u/random lo hi)`, `(u/time)`, `(u/log …)` | Helpers |
| `u/v+`, `u/v-`, `u/v*`, `u/dot`, `u/len`, `u/norm`, `u/clamp` | Vector maths on `[x y z]` |

Objects cross into p'lisp as `{:unity/id n}`. Vectors, quaternions and colours cross as vectors of numbers.

## Install in your own project

Package Manager > **Add package from git URL**:
`https://github.com/playplisp/plisp-unity.git?path=Packages/com.playplisp.plisp` (with a native library
built by `tools/build-native.sh` in `Runtime/Plugins/`). Release builds with the libraries included come
next.

## Layout

| Path | What |
|---|---|
| `Packages/com.playplisp.plisp` | The Unity package: Runtime (P/Invoke, `PlispBehaviour`, the runtime), Editor (importer, hot reload, REPL window) |
| `native/` | The native library `plisp`: p'lisp's C API (`plisp.h`) over the p'lisp runtime |
| `Demo/` | A small Unity project with the dodge demo |
| `tests/` | C# tests that run the package under plain .NET against stubs, with no Unity licence |

## Licence

MIT. See [LICENSE](LICENSE).
