//! Host functions, two ways. With the `host` feature: calc-core's `host::register` (LIB1-T4), direct and fast.
//! Without it: calc-core's native-module hook (`plisp.native/call`), which every published calc-core has.
//! That hook's codec carries no decimals, so the arguments and the result cross as EDN text, and the var
//! `ns/name` is a small p'lisp function that prints its arguments and reads the answer back.

use crate::rt::Runtime;
use calc_core::{Value, value::Gc};

pub type HostFn = Gc<dyn Fn(&mut [Value]) -> calc_core::Result<Value>>;

#[cfg(feature = "host")]
pub fn register(rt: &Runtime, ns: &str, name: &str, f: HostFn) -> Result<(), String> {
    calc_core::host::register(&rt.env, ns, name, f)
        .map(|_| ())
        .map_err(|e| e.to_string())
}

#[cfg(not(feature = "host"))]
mod hook {
    use super::*;
    use calc_core::native::{self, NativeFail};
    use std::cell::RefCell;

    pub struct Entry {
        pub f: HostFn,
        pub env: calc_core::env::Env,
    }

    thread_local! {
        pub static FNS: RefCell<Vec<Entry>> = const { RefCell::new(Vec::new()) };
        static INSTALLED: std::cell::Cell<bool> = const { std::cell::Cell::new(false) };
    }

    fn fail(msg: impl Into<String>) -> NativeFail {
        NativeFail::Reason(msg.into())
    }

    /// Read EDN text as a value in `env` (quote it, so nothing runs).
    fn read(env: &calc_core::env::Env, text: &str) -> Result<Value, String> {
        let form =
            calc_core::reader::read(&format!("(quote {text}\n)")).map_err(|e| e.to_string())?;
        calc_core::eval::eval(&form, env).map_err(|e| e.to_string())
    }

    pub fn install() {
        if INSTALLED.with(|i| i.replace(true)) {
            return;
        }
        let hook: native::NativeHook = Gc::new(|module: &str, i: u16, bytes: &[u8]| {
            if module != "plisp.host" {
                return Err(NativeFail::Missing);
            }
            let argv = native::decode(bytes).map_err(|e| fail(e.to_string()))?;
            let text = match &argv {
                Value::Vector(s) => match s.items().first() {
                    Some(Value::Str(t)) => t.to_string(),
                    _ => return Err(fail("bad-arg")),
                },
                _ => return Err(fail("bad-arg")),
            };
            let (f, env) = FNS.with(|fns| {
                let fns = fns.borrow();
                fns.get(i as usize)
                    .map(|e| (e.f.clone(), e.env.clone()))
                    .ok_or_else(|| fail("no such host function"))
            })?;
            let mut args = match read(&env, &text).map_err(fail)? {
                Value::Vector(s) => s.items().to_vec(),
                _ => return Err(fail("bad-arg")),
            };
            let out = f(&mut args).map_err(|e| fail(e.to_string()))?;
            let mut bytes = Vec::new();
            native::encode(&Value::string(&calc_core::printer::print(&out)), &mut bytes)
                .map_err(|e| fail(e.to_string()))?;
            Ok(bytes)
        });
        native::set_host(Some(hook));
    }
}

#[cfg(not(feature = "host"))]
pub fn register(rt: &Runtime, ns: &str, name: &str, f: HostFn) -> Result<(), String> {
    hook::install();
    let i = hook::FNS.with(|fns| {
        let mut fns = fns.borrow_mut();
        fns.push(hook::Entry {
            f,
            env: rt.env.clone(),
        });
        fns.len() - 1
    });
    let src = format!(
        "(ns {ns}) (defn {name} [& args] (read-string (plisp.native/call :plisp.host {i} '{ns}/{name} [(pr-str (vec args))]))) (in-ns 'user)"
    );
    rt.load("host", &src)
        .map(|_| ())
        .map_err(|e| e.message().to_string())
}
