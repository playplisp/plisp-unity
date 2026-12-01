//! A thin adapter over calc-core, the same shape as the Godot plugin's: one environment, a step budget
//! counted per outermost call, and number conversions.

use calc_core::{Error, Value, env::Env, eval, reader, value::Gc, value::MapData};
use num_bigint::BigInt;
use std::cell::Cell;

/// Steps one outermost call may take when the host sets no budget.
pub const DEFAULT_STEP_BUDGET: u32 = 5_000_000;

pub enum Fail {
    Steps(String),
    Error(String),
}

impl Fail {
    pub fn message(&self) -> &str {
        match self {
            Fail::Steps(s) | Fail::Error(s) => s,
        }
    }
}

pub struct Runtime {
    pub env: Env,
    polls: Gc<Cell<u32>>,
    budget_hit: Gc<Cell<bool>>,
    budget: u32,
    depth: Cell<u32>,
}

impl Runtime {
    pub fn new(step_budget: u32) -> Self {
        let budget = if step_budget == 0 {
            DEFAULT_STEP_BUDGET
        } else {
            step_budget
        };
        let env = Env::with_prelude();
        let polls: Gc<Cell<u32>> = Gc::new(Cell::new(0));
        let budget_hit: Gc<Cell<bool>> = Gc::new(Cell::new(false));
        let (p, hit, limit) = (polls.clone(), budget_hit.clone(), (budget / 256).max(1));
        env.set_hooks(
            Gc::new(move || {
                p.set(p.get() + 1);
                if p.get() > limit {
                    hit.set(true);
                    true
                } else {
                    false
                }
            }),
            Gc::new(|| {}),
        );
        Runtime {
            env,
            polls,
            budget_hit,
            budget,
            depth: Cell::new(0),
        }
    }

    fn enter(&self) {
        if self.depth.get() == 0 {
            self.polls.set(0);
            self.budget_hit.set(false);
        }
        self.depth.set(self.depth.get() + 1);
    }

    fn leave(&self) {
        self.depth.set(self.depth.get() - 1);
    }

    fn explain(&self, e: Error) -> Fail {
        if self.budget_hit.get() {
            Fail::Steps(format!(
                "stopped after {} steps (the step budget); is there an endless loop?",
                self.budget
            ))
        } else {
            Fail::Error(e.to_string())
        }
    }

    /// Evaluate every top-level form of `src`, in order. Returns the last value.
    pub fn load(&self, file: &str, src: &str) -> Result<Value, Fail> {
        self.enter();
        let r = (|| {
            let mut last = Value::Nil;
            for form in calc_core::clojure_app::top_level_forms(src) {
                calc_core::mem::rearm();
                let f = reader::read(form).map_err(|e| self.explain(e))?;
                last = eval::eval(&f, &self.env).map_err(|e| self.explain(e))?;
            }
            Ok(last)
        })();
        self.leave();
        r.map_err(|e| match e {
            Fail::Error(m) if file != "eval" => Fail::Error(format!("{file}: {m}")),
            other => other,
        })
    }

    /// Call a function value with arguments.
    pub fn call(&self, f: &Value, mut args: Vec<Value>) -> Result<Value, Fail> {
        self.enter();
        calc_core::mem::rearm();
        let r = eval::Cx::new(&self.env)
            .call(f, &mut args)
            .map_err(|e| self.explain(e));
        self.leave();
        r
    }
}

pub fn entries(m: &Gc<MapData>) -> Vec<(Value, Value)> {
    m.entries().to_vec()
}

pub fn equiv(a: &Value, b: &Value) -> bool {
    a.equiv(b)
}

/// A double as p'lisp holds it today: a whole number as an integer, anything else as the exact decimal of
/// its shortest text (`0.1` stays `0.1`). Infinities and NaN are refused until `Value::Double` exists.
pub fn double(x: f64) -> Result<Value, String> {
    if !x.is_finite() {
        return Err(format!("plisp_double: {x} has no p'lisp value yet"));
    }
    if x == x.trunc() && x.abs() < 9.0e15 {
        return Ok(Value::Int(x as i64));
    }
    let s = format!("{x}");
    let (int, frac) = s.split_once('.').unwrap_or((&s, ""));
    let digits: BigInt = format!("{int}{frac}")
        .parse()
        .map_err(|_| format!("plisp_double: cannot read {s}"))?;
    Value::decimal(digits, frac.len() as i64, false).map_err(|e| e.to_string())
}

/// Any p'lisp number as the nearest double.
pub fn to_f64(v: &Value) -> Option<f64> {
    match v {
        Value::Int(i) => Some(*i as f64),
        Value::BigInt(_) | Value::Ratio(_) | Value::Decimal(_) => {
            let s = calc_core::printer::print(v);
            if let Some((n, d)) = s.split_once('/') {
                Some(n.trim_end_matches('N').parse::<f64>().ok()? / d.parse::<f64>().ok()?)
            } else {
                s.trim_end_matches('M')
                    .trim_end_matches('N')
                    .parse::<f64>()
                    .ok()
            }
        }
        _ => None,
    }
}
