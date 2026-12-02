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

**Status: early.** It runs in the Unity editor and in desktop players on Windows, macOS and Linux, with
Unity 2021.3 or newer. Mobile, consoles and the web come later.

## Try it in five minutes

1. In Unity Hub, make a new project (any template), or open one you have.
2. **Window > Package Manager**, then **+ > Add package from git URL**, and paste:
   `https://github.com/playplisp/plisp-unity.git#upm`
3. In the Package Manager, select **p'lisp**, open **Samples**, and click **Import** next to **Dodge**.
   The Dodge scene builds itself and opens.
4. Press **Play**. Steer the ship with the arrow keys and dodge the rocks.
5. While it plays, open `Assets/Samples/p'lisp/<version>/Dodge/Scripts/ship.plisp` in any editor. Change
   `speed` to `20`, or `spin` to `-720`, and save. The ship changes at once and keeps its state.
6. **Window > p'lisp > REPL** evaluates forms in the running game, for example
   `(plisp.unity/log "hello")`.

### Live eval from your editor

While the game plays in the editor, p'lisp listens for nREPL on 127.0.0.1 only and writes the port to
`.nrepl-port` in the project folder. In VS Code with Calva, run **Connect to a running REPL server in your
project** and pick **Generic**; in Emacs, `M-x cider-connect-clj`. Evaluate
`(in-ns 'demo.ship) (def speed 20)` and the ship speeds up on the next frame.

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

### Fields in the Inspector

A def with an `:export` schema is a field of each object that runs the script, like a public field of a C#
script:

```clojure
(def ^{:export [:double {:min 0 :max 30}]} speed 7)   ; a slider from 0 to 30

(defn on-update [self state dt]
  (u/translate! self [(* (:speed state) dt) 0 0])
  state)
```

- The def is the default. The script reads this object's value from its state: `(:speed state)`.
- A value you set in the Inspector belongs to that object only. It shows in bold, is saved with the scene or
  prefab, and works with Undo. The revert button goes back to the default.
- In Play, the Inspector shows and changes the live game value. As with any Unity field, changes made in Play
  are undone when Play stops.
- A new default (you edit the def and save, or eval it over nREPL) reaches every object that has no value of
  its own and has not changed the value itself. A value the game changed, such as lives going from 3 to 2,
  stays.
- `(u/set-field! obj :speed 20)` sets an object's field from code, like the Inspector does.
- Plain defs without `:export` stay private to the script and do not show in the Inspector.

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
| `(u/set-field! obj :speed 20)` | Give one object its own value for a field, as the Inspector does |
| `(u/screen-bounds)`, `(u/random lo hi)`, `(u/time)`, `(u/log …)` | Helpers |
| `u/v+`, `u/v-`, `u/v*`, `u/dot`, `u/len`, `u/norm`, `u/clamp` | Vector maths on `[x y z]` |

Objects cross into p'lisp as `{:unity/id n}`. Vectors, quaternions and colours cross as vectors of numbers.

## Install a fixed version

The `#upm` URL follows the latest release. To pin one, use its tag:
`https://github.com/playplisp/plisp-unity.git#upm/v0.1.1`. Releases carry p'lisp's C library prebuilt for
Windows (x86_64), macOS (Apple Silicon and Intel) and Linux (x86_64).

## Working on the package

| Path | What |
|---|---|
| `Packages/com.playplisp.plisp` | The Unity package: Runtime (P/Invoke, `PlispBehaviour`, the runtime), Editor (importer, hot reload, REPL window), Play Mode tests, and the Dodge sample in `Samples~` |
| `tools/build-native.sh` | Builds p'lisp's C library (`plisp-capi` from [playplisp/plisp](https://github.com/playplisp/plisp), at the revision in `tools/PLISP_REV`) for your machine into `Runtime/Plugins/`. Needs Rust and git |
| `Demo/` | A Unity project that uses the package from this folder. Import the Dodge sample to try it; its Play Mode tests run from **Window > General > Test Runner** |
| `tests/` | C# tests that run the package under plain .NET against UnityEngine stubs, with no Unity licence |
| `.github/workflows/release.yml` | A tag `vX.Y.Z` builds the libraries for all three systems and publishes the `upm` branch |

## Licence

MIT. See [LICENSE](LICENSE).

## Support p'lisp

If p'lisp is useful to you, you can support it on Ko-fi: https://ko-fi.com/playplisp
