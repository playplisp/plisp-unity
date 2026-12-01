//! The C API of `plisp.h` (CADR-0225), the calls p'lisp for Unity uses, over calc-core.
//!
//! A stand-in. The LIB1 batch 2 C library implements the same header; when it is published this crate
//! re-exports it (the `plisp-capi` crate), and the C# side does not change. The double calls are CADR-0243's;
//! until calc-core has `Value::Double` (CADR-0237), a double crosses as an exact decimal from its shortest
//! text, and `plisp_to_double` also accepts decimals and ratios.
//!
//! Not here yet: interrupters, the heap cap, the package loader and `plisp_nrepl.h` (the C# side checks for
//! them and goes without).

#![allow(clippy::missing_safety_doc)]

mod rt;

use calc_core::{Value, host, value::Gc};
use rt::Runtime;
use std::cell::{Cell, RefCell};
use std::ffi::{CStr, CString, c_char, c_void};
use std::panic::{AssertUnwindSafe, catch_unwind};

pub type Status = i32;
pub const OK: Status = 0;
pub const ERROR: Status = 1;
pub const STEPS: Status = 2;
pub const NOMEM: Status = 4;
pub const BAD_HANDLE: Status = 5;
pub const PANIC: Status = 6;

pub const K_NIL: i32 = 0;
pub const K_BOOL: i32 = 1;
pub const K_INT: i32 = 2;
pub const K_STRING: i32 = 3;
pub const K_KEYWORD: i32 = 4;
pub const K_SYMBOL: i32 = 5;
pub const K_VECTOR: i32 = 6;
pub const K_MAP: i32 = 7;
pub const K_OTHER: i32 = 8;
/// CADR-0243. Until calc-core has `Value::Double`, a decimal or a ratio reads as this kind here.
pub const K_DOUBLE: i32 = 9;

#[repr(C)]
pub struct Config {
    pub step_budget: u32,
    pub heap_cap: usize,
}

pub type HostFn = extern "C" fn(*mut Plisp, *const u32, usize, *mut u32, *mut c_void) -> Status;

pub struct Plisp {
    rt: Runtime,
    handles: RefCell<Vec<Value>>,
    error: RefCell<CString>,
    /// Handles below this index belong to a caller outside the running host function.
    floor: Cell<usize>,
    host_depth: Cell<u32>,
    panicked: Cell<bool>,
}

impl Plisp {
    fn put(&self, v: Value) -> u32 {
        if matches!(v, Value::Nil) {
            return 0;
        }
        let mut h = self.handles.borrow_mut();
        h.push(v);
        (h.len() - 1) as u32
    }

    fn val(&self, h: u32) -> Option<Value> {
        self.handles.borrow().get(h as usize).cloned()
    }

    fn fail(&self, status: Status, msg: impl AsRef<str>) -> Status {
        let s = msg.as_ref().replace('\0', " ");
        *self.error.borrow_mut() = CString::new(s).unwrap_or_default();
        status
    }

    fn clear_error(&self) {
        *self.error.borrow_mut() = CString::default();
    }
}

/// Run `f` on a live instance, catching panics at the boundary.
unsafe fn with(p: *const Plisp, f: impl FnOnce(&Plisp) -> Status) -> Status {
    let Some(p) = (unsafe { p.as_ref() }) else {
        return BAD_HANDLE;
    };
    if p.panicked.get() {
        return PANIC;
    }
    match catch_unwind(AssertUnwindSafe(|| f(p))) {
        Ok(s) => s,
        Err(_) => {
            p.panicked.set(true);
            p.fail(
                PANIC,
                "p'lisp: an internal fault was caught; free this instance",
            )
        }
    }
}

unsafe fn text<'a>(s: *const c_char, len: usize) -> Option<&'a str> {
    if len == 0 {
        return Some("");
    }
    if s.is_null() {
        return None;
    }
    std::str::from_utf8(unsafe { std::slice::from_raw_parts(s as *const u8, len) }).ok()
}

unsafe fn copy_out(s: &str, buf: *mut c_char, cap: usize, len: *mut usize) {
    if !len.is_null() {
        unsafe { *len = s.len() };
    }
    if cap == 0 || buf.is_null() {
        return;
    }
    let mut n = s.len().min(cap - 1);
    while !s.is_char_boundary(n) {
        n -= 1;
    }
    unsafe {
        std::ptr::copy_nonoverlapping(s.as_ptr(), buf as *mut u8, n);
        *buf.add(n) = 0;
    }
}

fn status_of(e: &rt::Fail) -> Status {
    match e {
        rt::Fail::Steps(_) => STEPS,
        rt::Fail::Error(_) => ERROR,
    }
}

// ---- Instances ------------------------------------------------------------------------------------------

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_open(cfg: *const Config, out: *mut *mut Plisp) -> Status {
    if out.is_null() {
        return ERROR;
    }
    let budget = unsafe { cfg.as_ref() }.map(|c| c.step_budget).unwrap_or(0);
    match catch_unwind(|| Runtime::new(budget)) {
        Ok(rt) => {
            let p = Box::new(Plisp {
                rt,
                handles: RefCell::new(vec![Value::Nil]),
                error: RefCell::new(CString::default()),
                floor: Cell::new(1),
                host_depth: Cell::new(0),
                panicked: Cell::new(false),
            });
            unsafe { *out = Box::into_raw(p) };
            OK
        }
        Err(_) => {
            unsafe { *out = std::ptr::null_mut() };
            ERROR
        }
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_open_error(buf: *mut c_char, cap: usize, len: *mut usize) -> Status {
    unsafe { copy_out("", buf, cap, len) };
    OK
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_free(p: *mut Plisp) {
    if p.is_null() {
        return;
    }
    if unsafe { &*p }.host_depth.get() > 0 {
        return;
    }
    drop(unsafe { Box::from_raw(p) });
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_eval(
    p: *mut Plisp,
    src: *const c_char,
    len: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        with(p, |p| {
            let Some(s) = text(src, len) else {
                return p.fail(ERROR, "plisp_eval: the source is not UTF-8");
            };
            match p.rt.load("eval", s) {
                Ok(v) => {
                    p.clear_error();
                    if !out.is_null() {
                        *out = p.put(v);
                    }
                    OK
                }
                Err(e) => p.fail(status_of(&e), e.message()),
            }
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_call(
    p: *mut Plisp,
    f: u32,
    args: *const u32,
    nargs: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        with(p, |p| {
            let Some(fv) = p.val(f) else {
                return p.fail(BAD_HANDLE, "plisp_call: stale function handle");
            };
            let hs: &[u32] = if nargs == 0 {
                &[]
            } else {
                std::slice::from_raw_parts(args, nargs)
            };
            let mut vs = Vec::with_capacity(nargs);
            for h in hs {
                match p.val(*h) {
                    Some(v) => vs.push(v),
                    None => return p.fail(BAD_HANDLE, "plisp_call: stale argument handle"),
                }
            }
            match p.rt.call(&fv, vs) {
                Ok(v) => {
                    p.clear_error();
                    if !out.is_null() {
                        *out = p.put(v);
                    }
                    OK
                }
                Err(e) => p.fail(status_of(&e), e.message()),
            }
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_error(p: *const Plisp) -> *const c_char {
    static EMPTY: &[u8] = b"\0";
    match unsafe { p.as_ref() } {
        Some(p) => p.error.borrow().as_ptr(),
        None => EMPTY.as_ptr() as *const c_char,
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_set_error(p: *mut Plisp, msg: *const c_char, len: usize) {
    if let Some(p) = unsafe { p.as_ref() } {
        let s = unsafe { text(msg, len) }.unwrap_or("a host function failed");
        p.fail(ERROR, s);
    }
}

// ---- Host functions -------------------------------------------------------------------------------------

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_register(
    p: *mut Plisp,
    ns: *const c_char,
    name: *const c_char,
    f: HostFn,
    userdata: *mut c_void,
) -> Status {
    unsafe {
        with(p, |pr| {
            if ns.is_null() || name.is_null() {
                return pr.fail(ERROR, "plisp_register: ns and name are required");
            }
            let (Ok(ns), Ok(name)) = (CStr::from_ptr(ns).to_str(), CStr::from_ptr(name).to_str())
            else {
                return pr.fail(ERROR, "plisp_register: ns and name must be UTF-8");
            };
            let raw = p as usize;
            let ud = userdata as usize;
            let hf: host::HostFn =
                Gc::new(move |args: &mut [Value]| call_host(raw as *mut Plisp, f, ud, args));
            match host::register(&pr.rt.env, ns, name, hf) {
                Ok(_) => OK,
                Err(e) => pr.fail(ERROR, e.to_string()),
            }
        })
    }
}

fn call_host(raw: *mut Plisp, f: HostFn, ud: usize, args: &[Value]) -> calc_core::Result<Value> {
    let p = unsafe { &*raw };
    let mark = p.handles.borrow().len();
    let hs: Vec<u32> = args.iter().map(|a| p.put(a.clone())).collect();
    let old_floor = p.floor.replace(p.handles.borrow().len());
    p.host_depth.set(p.host_depth.get() + 1);
    let mut out = 0u32;
    let st = f(raw, hs.as_ptr(), hs.len(), &mut out, ud as *mut c_void);
    p.host_depth.set(p.host_depth.get() - 1);
    p.floor.set(old_floor);
    let result = match st {
        OK => match p.val(out) {
            Some(v) => Ok(v),
            None => Err(calc_core::Error::Eval(
                "a host function returned a stale handle".into(),
            )),
        },
        _ => {
            let msg = p.error.borrow().to_string_lossy().into_owned();
            let msg = if msg.is_empty() {
                format!("a host function failed (status {st})")
            } else {
                msg
            };
            Err(calc_core::Error::Eval(msg))
        }
    };
    p.handles.borrow_mut().truncate(mark.max(1));
    result
}

// ---- Frames ---------------------------------------------------------------------------------------------

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_frame_push(p: *mut Plisp) -> u32 {
    match unsafe { p.as_ref() } {
        Some(p) => p.handles.borrow().len() as u32,
        None => 0,
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_frame_pop(p: *mut Plisp, f: u32) -> Status {
    unsafe {
        with(p, |p| {
            let len = p.handles.borrow().len();
            let f = f as usize;
            if f < p.floor.get().min(len).max(1) || f > len {
                return p.fail(BAD_HANDLE, "plisp_frame_pop: the frame is not live");
            }
            p.handles.borrow_mut().truncate(f);
            OK
        })
    }
}

// ---- Constructors ---------------------------------------------------------------------------------------

unsafe fn make(
    p: *mut Plisp,
    out: *mut u32,
    f: impl FnOnce(&Plisp) -> Result<Value, String>,
) -> Status {
    unsafe {
        with(p, |p| match f(p) {
            Ok(v) => {
                if !out.is_null() {
                    *out = p.put(v);
                }
                OK
            }
            Err(e) => p.fail(BAD_HANDLE, e),
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_bool(p: *mut Plisp, b: bool, out: *mut u32) -> Status {
    unsafe { make(p, out, |_| Ok(Value::Bool(b))) }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_int(p: *mut Plisp, i: i64, out: *mut u32) -> Status {
    unsafe { make(p, out, |_| Ok(Value::Int(i))) }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_double(p: *mut Plisp, x: f64, out: *mut u32) -> Status {
    unsafe { make(p, out, |_| rt::double(x)) }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_doubles(
    p: *mut Plisp,
    xs: *const f64,
    n: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        make(p, out, |_| {
            let xs: &[f64] = if n == 0 {
                &[]
            } else {
                std::slice::from_raw_parts(xs, n)
            };
            let items: Result<Vec<Value>, String> = xs.iter().map(|x| rt::double(*x)).collect();
            Value::vector(items?).map_err(|e| e.to_string())
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_string(
    p: *mut Plisp,
    s: *const c_char,
    len: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        make(p, out, |_| {
            text(s, len)
                .map(Value::string)
                .ok_or_else(|| "plisp_string: not UTF-8".to_string())
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_keyword(
    p: *mut Plisp,
    s: *const c_char,
    len: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        make(p, out, |_| {
            text(s, len)
                .map(Value::keyword)
                .ok_or_else(|| "plisp_keyword: not UTF-8".to_string())
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_symbol(
    p: *mut Plisp,
    s: *const c_char,
    len: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        make(p, out, |_| {
            text(s, len)
                .map(|t| Value::Symbol(Gc::from(t)))
                .ok_or_else(|| "plisp_symbol: not UTF-8".to_string())
        })
    }
}

unsafe fn vals(p: &Plisp, hs: *const u32, n: usize) -> Result<Vec<Value>, String> {
    let hs: &[u32] = if n == 0 {
        &[]
    } else {
        unsafe { std::slice::from_raw_parts(hs, n) }
    };
    hs.iter()
        .map(|h| p.val(*h).ok_or_else(|| "stale handle".to_string()))
        .collect()
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_vector(
    p: *mut Plisp,
    items: *const u32,
    n: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        make(p, out, |p| {
            Value::vector(vals(p, items, n)?).map_err(|e| e.to_string())
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_map(
    p: *mut Plisp,
    kvs: *const u32,
    npairs: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        make(p, out, |p| {
            let v = vals(p, kvs, npairs * 2)?;
            let pairs: Vec<(Value, Value)> =
                v.chunks(2).map(|c| (c[0].clone(), c[1].clone())).collect();
            Value::map(pairs).map_err(|e| e.to_string())
        })
    }
}

// ---- Accessors ------------------------------------------------------------------------------------------

unsafe fn read<T>(
    p: *const Plisp,
    v: u32,
    out: *mut T,
    f: impl FnOnce(&Value) -> Option<T>,
) -> Status {
    unsafe {
        with(p, |p| match p.val(v).as_ref().and_then(f) {
            Some(x) => {
                if !out.is_null() {
                    *out = x;
                }
                OK
            }
            None => p.fail(BAD_HANDLE, "wrong kind, or a stale handle"),
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_kind_of(p: *const Plisp, v: u32, out: *mut i32) -> Status {
    unsafe {
        read(p, v, out, |v| {
            Some(match v {
                Value::Nil => K_NIL,
                Value::Bool(_) => K_BOOL,
                Value::Int(_) => K_INT,
                Value::Str(_) => K_STRING,
                Value::Keyword(_) => K_KEYWORD,
                Value::Symbol(_) => K_SYMBOL,
                Value::Vector(_) => K_VECTOR,
                Value::Map(_) => K_MAP,
                Value::Decimal(_) | Value::Ratio(_) => K_DOUBLE,
                _ => K_OTHER,
            })
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_to_bool(p: *const Plisp, v: u32, out: *mut bool) -> Status {
    unsafe {
        read(p, v, out, |v| {
            if let Value::Bool(b) = v {
                Some(*b)
            } else {
                None
            }
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_to_int(p: *const Plisp, v: u32, out: *mut i64) -> Status {
    unsafe {
        read(p, v, out, |v| {
            if let Value::Int(i) = v {
                Some(*i)
            } else {
                None
            }
        })
    }
}

/// Any number as the nearest double (integers, big integers, ratios, decimals).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_to_double(p: *const Plisp, v: u32, out: *mut f64) -> Status {
    unsafe { read(p, v, out, rt::to_f64) }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_to_doubles(
    p: *const Plisp,
    v: u32,
    buf: *mut f64,
    cap: usize,
    n: *mut usize,
) -> Status {
    unsafe {
        with(p, |p| {
            let Some(Value::Vector(s)) = p.val(v) else {
                return p.fail(BAD_HANDLE, "plisp_to_doubles: not a vector");
            };
            let items = s.items();
            if !n.is_null() {
                *n = items.len();
            }
            if cap < items.len() {
                return p.fail(ERROR, "plisp_to_doubles: the buffer is too small");
            }
            for (i, x) in items.iter().enumerate() {
                match rt::to_f64(x) {
                    Some(d) => *buf.add(i) = d,
                    None => return p.fail(BAD_HANDLE, "plisp_to_doubles: an item is not a number"),
                }
            }
            OK
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_to_string(
    p: *const Plisp,
    v: u32,
    buf: *mut c_char,
    cap: usize,
    len: *mut usize,
) -> Status {
    unsafe {
        with(p, |p| match p.val(v) {
            Some(Value::Str(s)) => {
                copy_out(&s, buf, cap, len);
                OK
            }
            _ => p.fail(BAD_HANDLE, "plisp_to_string: not a string"),
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_to_name(
    p: *const Plisp,
    v: u32,
    buf: *mut c_char,
    cap: usize,
    len: *mut usize,
) -> Status {
    unsafe {
        with(p, |p| match p.val(v) {
            Some(Value::Keyword(s)) | Some(Value::Symbol(s)) => {
                copy_out(&s, buf, cap, len);
                OK
            }
            _ => p.fail(BAD_HANDLE, "plisp_to_name: not a keyword or a symbol"),
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_count(p: *const Plisp, coll: u32, n: *mut usize) -> Status {
    unsafe {
        read(p, coll, n, |v| match v {
            Value::Vector(s) => Some(s.items().len()),
            Value::Map(m) => Some(rt::entries(m).len()),
            _ => None,
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_nth(p: *mut Plisp, vec: u32, i: usize, out: *mut u32) -> Status {
    unsafe {
        with(p, |p| match p.val(vec) {
            Some(Value::Vector(s)) => match s.items().get(i).cloned() {
                Some(x) => {
                    if !out.is_null() {
                        *out = p.put(x);
                    }
                    OK
                }
                None => p.fail(ERROR, "plisp_nth: index out of range"),
            },
            _ => p.fail(BAD_HANDLE, "plisp_nth: not a vector"),
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_get(p: *mut Plisp, map: u32, key: u32, out: *mut u32) -> Status {
    unsafe {
        with(p, |p| match (p.val(map), p.val(key)) {
            (Some(Value::Map(m)), Some(k)) => {
                let v = rt::entries(&m)
                    .into_iter()
                    .find(|(ek, _)| rt::equiv(ek, &k))
                    .map(|e| e.1)
                    .unwrap_or(Value::Nil);
                if !out.is_null() {
                    *out = p.put(v);
                }
                OK
            }
            _ => p.fail(BAD_HANDLE, "plisp_get: not a map"),
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_entry(
    p: *mut Plisp,
    map: u32,
    i: usize,
    key: *mut u32,
    val: *mut u32,
) -> Status {
    unsafe {
        with(p, |p| match p.val(map) {
            Some(Value::Map(m)) => match rt::entries(&m).get(i).cloned() {
                Some((k, v)) => {
                    if !key.is_null() {
                        *key = p.put(k);
                    }
                    if !val.is_null() {
                        *val = p.put(v);
                    }
                    OK
                }
                None => p.fail(ERROR, "plisp_entry: index out of range"),
            },
            _ => p.fail(BAD_HANDLE, "plisp_entry: not a map"),
        })
    }
}

// ---- EDN ------------------------------------------------------------------------------------------------

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_read_edn(
    p: *mut Plisp,
    s: *const c_char,
    len: usize,
    out: *mut u32,
) -> Status {
    unsafe {
        with(p, |p| {
            let Some(t) = text(s, len) else {
                return p.fail(ERROR, "plisp_read_edn: not UTF-8");
            };
            match p.rt.load("eval", &format!("(quote {t}\n)")) {
                Ok(v) => {
                    if !out.is_null() {
                        *out = p.put(v);
                    }
                    OK
                }
                Err(e) => p.fail(ERROR, e.message()),
            }
        })
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn plisp_print_edn(
    p: *const Plisp,
    v: u32,
    buf: *mut c_char,
    cap: usize,
    len: *mut usize,
) -> Status {
    unsafe {
        with(p, |p| match p.val(v) {
            Some(v) => {
                copy_out(&calc_core::printer::print(&v), buf, cap, len);
                OK
            }
            None => p.fail(BAD_HANDLE, "plisp_print_edn: stale handle"),
        })
    }
}

#[cfg(test)]
mod tests;
