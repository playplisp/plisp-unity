use super::*;
use std::ptr;

pub struct Inst(pub *mut Plisp);

impl Inst {
    pub fn new() -> Self {
        let mut p = ptr::null_mut();
        assert_eq!(unsafe { plisp_open(ptr::null(), &mut p) }, OK);
        Inst(p)
    }
    pub fn eval(&self, src: &str) -> Result<u32, String> {
        let mut out = 0;
        let st = unsafe { plisp_eval(self.0, src.as_ptr() as *const c_char, src.len(), &mut out) };
        if st == OK {
            Ok(out)
        } else {
            Err(format!("{st}: {}", self.error()))
        }
    }
    pub fn error(&self) -> String {
        unsafe { CStr::from_ptr(plisp_error(self.0)) }
            .to_string_lossy()
            .into_owned()
    }
    pub fn edn(&self, v: u32) -> String {
        let mut len = 0;
        unsafe { plisp_print_edn(self.0, v, ptr::null_mut(), 0, &mut len) };
        let mut buf = vec![0u8; len + 1];
        assert_eq!(
            unsafe {
                plisp_print_edn(
                    self.0,
                    v,
                    buf.as_mut_ptr() as *mut c_char,
                    buf.len(),
                    &mut len,
                )
            },
            OK
        );
        String::from_utf8(buf[..len].to_vec()).unwrap()
    }
    pub fn show(&self, src: &str) -> String {
        let v = self.eval(src).unwrap_or_else(|e| panic!("{src}: {e}"));
        self.edn(v)
    }
}

impl Drop for Inst {
    fn drop(&mut self) {
        unsafe { plisp_free(self.0) }
    }
}

#[test]
fn evaluates_and_prints() {
    let p = Inst::new();
    assert_eq!(p.show("(+ 1 2)"), "3");
    assert_eq!(p.show("(ns t.a) (defn f [x] (* x 2)) (f 21)"), "42");
}

#[test]
fn doubles_cross_both_ways() {
    let p = Inst::new();
    let mut v = 0;
    assert_eq!(unsafe { plisp_double(p.0, 0.1, &mut v) }, OK);
    assert_eq!(p.edn(v), "0.1");
    let mut k = -1;
    unsafe { plisp_kind_of(p.0, v, &mut k) };
    assert_eq!(k, K_DOUBLE);
    let r = p.eval("(/ 1 4)").unwrap();
    let mut x = 0.0;
    assert_eq!(unsafe { plisp_to_double(p.0, r, &mut x) }, OK);
    assert_eq!(x, 0.25);
    let r = p.eval("(* 1.5 2)").unwrap();
    assert_eq!(unsafe { plisp_to_double(p.0, r, &mut x) }, OK);
    assert_eq!(x, 3.0);
}

#[test]
fn collections_and_names() {
    let p = Inst::new();
    let m = p.eval("{:a [1 2 3] :b \"hi\"}").unwrap();
    let mut n = 0;
    assert_eq!(unsafe { plisp_count(p.0, m, &mut n) }, OK);
    assert_eq!(n, 2);
    let (mut k, mut v) = (0, 0);
    assert_eq!(unsafe { plisp_entry(p.0, m, 0, &mut k, &mut v) }, OK);
    let mut buf = [0 as c_char; 16];
    let mut len = 0;
    assert_eq!(
        unsafe { plisp_to_name(p.0, k, buf.as_mut_ptr(), 16, &mut len) },
        OK
    );
    assert_eq!(len, 1);
    let mut item = 0;
    assert_eq!(unsafe { plisp_nth(p.0, v, 2, &mut item) }, OK);
    let mut i = 0;
    assert_eq!(unsafe { plisp_to_int(p.0, item, &mut i) }, OK);
    assert_eq!(i, 3);
    assert_eq!(unsafe { plisp_to_int(p.0, m, &mut i) }, BAD_HANDLE);
}

extern "C" fn add_host(
    p: *mut Plisp,
    args: *const u32,
    n: usize,
    out: *mut u32,
    ud: *mut c_void,
) -> Status {
    let args = unsafe { std::slice::from_raw_parts(args, n) };
    let mut sum = unsafe { *(ud as *const i64) };
    for a in args {
        let mut i = 0;
        if unsafe { plisp_to_int(p, *a, &mut i) } != OK {
            let m = "add: integers only";
            unsafe { plisp_set_error(p, m.as_ptr() as *const c_char, m.len()) };
            return ERROR;
        }
        sum += i;
    }
    unsafe { plisp_int(p, sum, out) }
}

/// A host function that calls back into its own instance (re-entry, LIB1-T4).
extern "C" fn twice_host(
    p: *mut Plisp,
    args: *const u32,
    n: usize,
    out: *mut u32,
    _: *mut c_void,
) -> Status {
    let args = unsafe { std::slice::from_raw_parts(args, n) };
    let mut once = 0;
    let st = unsafe { plisp_call(p, args[0], &args[1], 1, &mut once) };
    if st != OK {
        return st;
    }
    unsafe { plisp_call(p, args[0], &once, 1, out) }
}

#[test]
fn host_functions_work_and_fail_cleanly() {
    let p = Inst::new();
    let base: i64 = 100;
    let ns = c"host.t";
    assert_eq!(
        unsafe {
            plisp_register(
                p.0,
                ns.as_ptr(),
                c"add".as_ptr(),
                add_host,
                &base as *const i64 as *mut c_void,
            )
        },
        OK
    );
    assert_eq!(
        unsafe {
            plisp_register(
                p.0,
                ns.as_ptr(),
                c"twice".as_ptr(),
                twice_host,
                ptr::null_mut(),
            )
        },
        OK
    );
    assert_eq!(p.show("(host.t/add 1 2)"), "103");
    assert!(
        p.eval("(host.t/add :x)")
            .unwrap_err()
            .contains("integers only")
    );
    // A function value cannot cross as EDN text, so re-entry with one needs the `host` feature.
    #[cfg(feature = "host")]
    assert_eq!(p.show("(host.t/twice inc 5)"), "7");
    // the handle table does not grow across many calls
    let before = unsafe { &*p.0 }.handles.borrow().len();
    for _ in 0..100 {
        let f = unsafe { plisp_frame_push(p.0) };
        p.eval("(host.t/add 1 2)").unwrap();
        assert_eq!(unsafe { plisp_frame_pop(p.0, f) }, OK);
    }
    assert_eq!(unsafe { &*p.0 }.handles.borrow().len(), before);
}

#[test]
fn an_endless_loop_stops_and_the_instance_lives_on() {
    let mut p = ptr::null_mut();
    let cfg = Config {
        step_budget: 100_000,
        heap_cap: 0,
    };
    assert_eq!(unsafe { plisp_open(&cfg, &mut p) }, OK);
    let p = Inst(p);
    let src = "(loop [] (recur))";
    let mut out = 0;
    assert_eq!(
        unsafe { plisp_eval(p.0, src.as_ptr() as *const c_char, src.len(), &mut out) },
        STEPS
    );
    assert!(p.error().contains("step budget"));
    assert_eq!(p.show("(+ 1 1)"), "2");
}

#[test]
fn try_catch_and_resolve_work_as_the_unity_runtime_needs() {
    let p = Inst::new();
    assert_eq!(
        p.show("(try (throw (ex-info \"boom\" {})) (catch :default e (ex-message e)))"),
        "\"boom\""
    );
    assert_eq!(
        p.show("(ns t.r) (defn g [] 7) (ns user) (@(resolve (symbol \"t.r\" \"g\")))"),
        "7"
    );
    assert_eq!(p.show("(resolve (symbol \"t.r\" \"nope\"))"), "nil");
}

#[test]
fn double_arrays() {
    let p = Inst::new();
    let mut v = 0;
    assert_eq!(
        unsafe { plisp_doubles(p.0, [1.5, -2.0, 0.25].as_ptr(), 3, &mut v) },
        OK
    );
    assert_eq!(p.edn(v), "[1.5 -2 0.25]");
    let mut buf = [0.0; 2];
    let mut n = 0;
    assert_eq!(
        unsafe { plisp_to_doubles(p.0, v, buf.as_mut_ptr(), 2, &mut n) },
        ERROR
    );
    assert_eq!(n, 3);
    let mut buf = [0.0; 4];
    assert_eq!(
        unsafe { plisp_to_doubles(p.0, v, buf.as_mut_ptr(), 4, &mut n) },
        OK
    );
    assert_eq!(&buf[..3], &[1.5, -2.0, 0.25]);
    let e = p.eval("[1 :x]").unwrap();
    assert_eq!(
        unsafe { plisp_to_doubles(p.0, e, buf.as_mut_ptr(), 4, &mut n) },
        BAD_HANDLE
    );
}

#[test]
fn edn_reads_without_evaluating() {
    let p = Inst::new();
    let mut v = 0;
    let s = "(+ 1 2)";
    assert_eq!(
        unsafe { plisp_read_edn(p.0, s.as_ptr() as *const c_char, s.len(), &mut v) },
        OK
    );
    assert_eq!(p.edn(v), "(+ 1 2)");
}

const PRELUDE: &str =
    include_str!("../../Packages/com.playplisp.plisp/Runtime/Resources/plisp-unity.txt");

extern "C" fn sqrt_host(
    p: *mut Plisp,
    args: *const u32,
    _n: usize,
    out: *mut u32,
    _: *mut c_void,
) -> Status {
    let mut x = 0.0;
    unsafe { plisp_to_double(p, *args, &mut x) };
    unsafe { plisp_double(p, x.sqrt(), out) }
}

fn unity() -> Inst {
    let p = Inst::new();
    assert_eq!(
        unsafe {
            plisp_register(
                p.0,
                c"plisp.unity".as_ptr(),
                c"sqrt".as_ptr(),
                sqrt_host,
                ptr::null_mut(),
            )
        },
        OK
    );
    p.eval(PRELUDE).unwrap();
    p
}

#[test]
fn the_unity_runtime_steps_every_object_and_keeps_state() {
    let p = unity();
    p.eval(
        "(ns game.counter)
         (defn awake [self state] (assoc state :n 0))
         (defn on-update [self state dt] (update state :n + dt))
         (defn on-hit [self state k] (assoc state :hit k))",
    )
    .unwrap();
    assert_eq!(
        p.show("(plisp.unity.rt/add! 1 \"game.counter\" {:unity/id 1} {:speed 2})"),
        "nil"
    );
    assert_eq!(
        p.show("(plisp.unity.rt/add! 2 \"game.counter\" {:unity/id 2} {})"),
        "nil"
    );
    assert_eq!(p.show("(plisp.unity.rt/step \"on-update\" 1)"), "[]");
    assert_eq!(p.show("(plisp.unity.rt/step \"on-update\" 0.5)"), "[]");
    assert_eq!(p.show("(plisp.unity.rt/step \"on-fixed-update\" 1)"), "[]");
    assert_eq!(p.show("(plisp.unity.rt/message! 1 \"on-hit\" [:x])"), "nil");
    assert_eq!(
        p.show("(plisp.unity.rt/state-of 1)"),
        "{:speed 2, :n 1.5, :hit :x}"
    );
    assert_eq!(
        p.show("(plisp.unity.rt/defines? \"game.counter\" \"on-late-update\")"),
        "false"
    );
    assert_eq!(p.show("(plisp.unity.rt/remove! 2)"), "nil");
    assert_eq!(p.show("(count @plisp.unity.rt/objects)"), "1");
}

#[test]
fn one_broken_object_does_not_stop_the_others_and_a_reload_revives_it() {
    let p = unity();
    p.eval("(ns game.bad) (defn on-update [self state dt] (assoc state :x (/ 1 (:d state))))")
        .unwrap();
    p.eval("(ns game.good) (defn on-update [self state dt] (update state :n (fnil inc 0)))")
        .unwrap();
    p.eval("(plisp.unity.rt/add! 1 \"game.bad\" {:unity/id 1} {:d 0})")
        .unwrap();
    p.eval("(plisp.unity.rt/add! 2 \"game.good\" {:unity/id 2} {})")
        .unwrap();
    let errs = p.show("(plisp.unity.rt/step \"on-update\" 1)");
    assert!(errs.starts_with("[\"game.bad/on-update: "), "{errs}");
    assert_eq!(p.show("(plisp.unity.rt/step \"on-update\" 1)"), "[]");
    assert_eq!(p.show("(:n (plisp.unity.rt/state-of 2))"), "2");
    p.eval("(ns game.bad) (defn on-update [self state dt] (assoc state :x 1))")
        .unwrap();
    p.eval("(plisp.unity.rt/reloaded! \"game.bad\")").unwrap();
    assert_eq!(p.show("(plisp.unity.rt/step \"on-update\" 1)"), "[]");
    assert_eq!(p.show("(:x (plisp.unity.rt/state-of 1))"), "1");
}

#[test]
fn vector_helpers() {
    let p = unity();
    assert_eq!(p.show("(plisp.unity/v+ [1 2] [3 4])"), "[4 6]");
    assert_eq!(p.show("(plisp.unity/v* [1 2] 0.5)"), "[0.5 1]");
    assert_eq!(p.show("(plisp.unity/len [3 4])"), "5");
}

/// Loads a script from inside a call, the way u/instantiate loads the clone's script mid-frame. The Unity
/// runtime ends each script with `(in-ns '<previous>)`: without it the suspended caller loses its own
/// namespace and its globals stop resolving (a calc-core quirk, reported upstream).
extern "C" fn load_host(p: *mut Plisp, _: *const u32, _: usize, out: *mut u32, _: *mut c_void) -> Status {
    let src = "(ns t.b) (def q 1) (in-ns (quote t.a))";
    unsafe { plisp_eval(p, src.as_ptr() as *const c_char, src.len(), out) }
}

#[test]
fn a_script_loaded_during_a_call_keeps_the_callers_namespace() {
    let p = Inst::new();
    unsafe { plisp_register(p.0, c"host.l".as_ptr(), c"load".as_ptr(), load_host, ptr::null_mut()) };
    assert_eq!(p.show("(ns t.a) (def z (atom 1)) (defn g [] (host.l/load) @z) (ns user) (t.a/g)"), "1");
    assert_eq!(p.show("t.b/q"), "1");
}
