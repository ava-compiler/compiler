# Ava — Language Design

> **Status:** Draft 0.45 — high-level design, project identity, and cross-cutting semantics settled (276 decisions). 0.1.0 is the first release.
> **Project:** Ava
> **License:** Apache License 2.0 (`Apache-2.0`), copyright 2026 The Ava Project Authors; full text in `LICENSE`.
> **Last updated:** 2026-12-28
> **Decision owner:** The project owner. A choice becomes a decision only after the owner explicitly approves it.

## 1. Purpose

This document is the single source of truth for the language and compiler design. It records approved decisions, open topics, and the order in which remaining choices will be made.

Proposals are recommendations only. Nothing marked open or proposed is a commitment.

## 2. Guiding goals

- **Simple to use.** One coherent language for normal work; low-level complexity is opt-in and clearly contained.
- **Very fast.** Both runtime performance and compile speed matter, with runtime performance first.
- **Built for systems and games.** Native code, predictable performance, and direct control where needed.
- **Familiar to C# developers.** C#-style syntax and concepts, independently evaluated rather than preserved for compatibility.
- **Safe by default.** Null dereferences, use-after-free, data races, and out-of-bounds access are excluded from safe code; `unsafe` is the explicit boundary for manual control.

## 3. Accepted decisions

| ID | Area | Decision | Date |
|----|------|----------|------|
| D1 | Performance priority | **Both runtime and compile speed, runtime first.** | 2026-12-27 |
| D2 | Primary domain | **Systems and games.** | 2026-12-27 |
| D3 | Bootstrap implementation | First compiler written in **C#**. | 2026-12-27 |
| D4 | Code generation | **Custom backend**: own lowering, optimization, and machine-code generation. No LLVM, QBE, or Cranelift. | 2026-12-27 |
| D5 | C# relationship | **C#-style syntax and familiar concepts, independently designed.** C# source compatibility is not a goal. | 2026-12-27 |
| D6 | Memory management | **Hybrid:** tracing GC for ordinary objects plus explicit control for performance-critical code. | 2026-12-27 |
| D7 | Explicit memory control | **Safe managed layer + `unsafe` boundary + scoped arenas.** `unsafe` unlocks raw pointers, manual allocation/free, arenas, and FFI. | 2026-12-27 |
| D8 | Generics | **Hybrid compilation:** specialize for value-type arguments; share code across reference-type arguments. | 2026-12-27 |
| D9 | Error handling | **Panics + `Result<T, E>`**, with `?`-style propagation; panics for bugs; no exceptions. | 2026-12-27 |
| D10 | Reference nullability | **Non-nullable by default**; `T?` with flow-sensitive checking; safe code cannot dereference null. | 2026-12-27 |
| D11 | First target platform | **Linux x86-64 first**, then Windows x86-64, then other OS/architecture pairs. | 2026-12-27 |
| D12 | Backend delivery pipeline | Backend **emits assembly text** and invokes the **system assembler and linker**. | 2026-12-27 |
| D13 | Execution model | **AOT first; runtime codegen later.** Backend kept reusable for a future JIT/hot-reload tool. | 2026-12-27 |
| D14 | Concurrency model | **OS threads + `async`/`await` + structured tasks**; I/O scheduler; task groups, channels, and synchronization in the standard library. | 2026-12-27 |
| D15 | Runtime implementation | **Minimal C/assembly bootstrap runtime**, migrated to the new language as the compiler matures. | 2026-12-27 |
| D16 | Linux runtime dependency | **Dynamic system libc.** | 2026-12-27 |
| D17 | Type and object foundation | **C#-style nominal:** `class` (GC reference, single inheritance), `struct` (value), `interface`, `enum`; no multiple class inheritance. | 2026-12-27 |
| D18 | Data-race rule | **Safe code cannot cause data races.** Unsynchronized sharing is confined to `unsafe`. | 2026-12-27 |
| D19 | GC target | **Precise generational moving GC**, compacting, high allocation throughput, low pauses; stack maps, safepoints, write barriers, and pinning/handles for `unsafe`/FFI. | 2026-12-27 |
| D20 | Code organization | **Namespaces + project/workspace files + package manager from v1**, including dependency resolution and versioning. | 2026-12-27 |
| D21 | Syntax character | **Curated modern C#**; individual features approved via D27. | 2026-12-27 |
| D22 | Race-freedom mechanism | **Thread-safety capabilities + capture checks**; shared mutation uses locks, atomics, channels, or `unsafe`. No ownership system. | 2026-12-27 |
| D23 | Mutability defaults | **Mutable by default + explicit readonly.** `readonly` fields/locals, `const`, and class/struct-level `readonly` for deeply immutable values. | 2026-12-27 |
| D24 | Toolchain/ABI contract | **System V AMD64 ABI + GNU `as` + `cc` linker driver.** Build-time requirements: binutils and a C compiler driver. | 2026-12-27 |
| D25 | Standard library scope | **Lean systems/games core:** core types, OS access, concurrency, TCP/UDP, basic encoding, testing. No GUI, audio, graphics, HTTP framework, or database layer. | 2026-12-27 |
| D26 | First working milestone | **Thin native vertical slice** with test and benchmark harnesses; no GC, generics, or async yet. | 2026-12-27 |
| D27 | Initial syntax features | **Included:** `var`, properties, expression-bodied members, pattern matching, tuples/destructuring, lambdas/closures, attributes. **Deferred:** operator overloading, string interpolation/null operators, method overloading, records/`with`, extension methods, top-level statements, iterators/`yield`, default interface methods. | 2026-12-27 |
| D28 | Panic behavior | **Abort immediately.** No stack unwinding, destructors, or cleanup handlers run; the OS reclaims process resources. | 2026-12-27 |
| D29 | Self-hosting path | **Design for self-hosting; rewrite after stabilization.** Self-hosting is a goal, not a v1 requirement. | 2026-12-27 |
| D30 | Package distribution | **Federated/decentralized packages** identified by URLs/namespaces and fetched from publishers; no central registry authority. | 2026-12-27 |
| D31 | Assembly syntax | **Intel syntax** for GNU `as` under `.intel_syntax noprefix`. | 2026-12-27 |
| D32 | Function values | **Built-in function types** (e.g., `(int, int) -> int`); lambdas target them. No named delegates or events initially. | 2026-12-27 |
| D33 | Inheritance and dispatch | **C#-style defaults:** classes inheritable unless `sealed`; methods non-virtual by default; `virtual`, `abstract`, `override` opt in. | 2026-12-27 |
| D34 | Constructors | **Primary constructors and constructor overloading included.** | 2026-12-27 |
| D35 | Generic constraints | **Interface constraints** in v1, plus the built-in requirements introduced by D70; class/struct/`new()` constraints deferred. | 2026-12-27 |
| D36 | Default visibility | **C#-style defaults:** members `private`; top-level types internal to their package (D81); explicit `private`, `protected`, `internal`, `public`. | 2026-12-27 |
| D37 | Pattern forms | **Included:** type tests + binding, constant/literal, null/non-null, property, positional/tuple, relational patterns, `when` guards. **Deferred:** logical (`and`/`or`/`not`) and list/slice patterns. | 2026-12-27 |
| D38 | Property forms | **Auto-properties + full accessors.** No `init`, object initializers, `required`, or indexers in v1. | 2026-12-27 |
| D39 | Closure capture | **By reference to hoisted variables (C#-style)**; per-iteration loop capture; mutable captures follow capability rules. | 2026-12-27 |
| D40 | Entry point | **Unique static `Main` method in a class**, no parameters or `string[] args`, returning `void`, `int`, `Result<(), E>`, or the async forms introduced by D72. | 2026-12-27 |
| D41 | IR strategy | **Layered SSA IR:** typed HIR → SSA mid-level IR → machine IR. Initial optimizations: constant folding, copy propagation, DCE, simple inlining. | 2026-12-27 |
| D42 | `?` propagation | **Same-type propagation for `Result` and `Option`.** No implicit error conversion. | 2026-12-27 |
| D43 | Constructor rules | **Initializer-scoped primary parameters + chaining.** Secondary constructors eventually delegate via `: this(...)`; definite assignment required. | 2026-12-27 |
| D44 | Bounds checks | **Always checked in safe code**; optimizer removes provably redundant checks; unchecked access requires `unsafe`. | 2026-12-27 |
| D45 | Capability derivation | **Auto-derived capabilities + trusted opt-in wrappers.** | 2026-12-27 |
| D46 | Cancellation | **Cooperative cancellation + structured task groups.** Groups cancel siblings on explicit group cancellation, not on an ordinary `Err`; detailed propagation is defined by D72. | 2026-12-27 |
| D47 | Resource cleanup | **Explicit cleanup + lexical `using` blocks only.** No destructors or finalizers; panics abort without cleanup. | 2026-12-27 |
| D48 | Memory layout | **Deterministic C-like struct layout** (declaration order, natural alignment/padding); **classes are opaque**; attributes allow explicit interop packing/overlap in `unsafe`. | 2026-12-27 |
| D49 | Package identity/trust | **Git repositories with version tags.** Package identity is canonicalized and extended for repository subpaths by D77; versions are tags or commits; lockfile pins commit and tree hash. | 2026-12-27 |
| D50 | Async execution | **`Task`/`Task<T>` (no `async void`) + multi-threaded work-stealing scheduler + epoll-based I/O reactor.** | 2026-12-27 |
| D51 | Compiler codebase | **Layered .NET solution** (`Compiler.Core`, `Compiler.Cli`, runtime, stdlib, tests). | 2026-12-27 |
| D52 | Manifest format | **JSON-family manifests** (resolved by D57). | 2026-12-27 |
| D53 | Version resolution | **SemVer-style versions + ranges; lockfile pins exact tag, commit, and tree hash.** | 2026-12-27 |
| D54 | Default equality | **C#-style defaults:** primitives/enums/strings by value; classes by reference identity; structs/tuples field-wise structural equality; no user-defined `==` in v1. | 2026-12-27 |
| D55 | Function-type variance | **Invariant in v1**; lambdas use target typing; variance can be added later. | 2026-12-27 |
| D56 | Attribute scope | **Built-in attributes only in v1** (FFI, layout, tests); user-defined attributes and runtime reflection deferred. | 2026-12-27 |
| D57 | JSON policy | **JSONC manifests** (comments and trailing commas allowed); **strict JSON lockfiles**. | 2026-12-27 |
| D58 | CLI shape | **One integrated CLI** (`ava`, per D66) with subcommands for project creation, build, run, test, bench, dependency add/remove, restore, and clean. Understands manifests/workspaces, fetches git dependencies, writes the lockfile, and invokes the compiler/linker. Formatting/docs generators come later. | 2026-12-27 |
| D59 | Async start/context | **Start eagerly, no captured synchronization context.** Calling an async function runs synchronously until the first incomplete `await`, then returns a `Task`; continuations resume on the scheduler pool, never implicitly on the caller's thread. | 2026-12-27 |
| D60 | GC handles and pinning | **Opaque GC handles + lexically scoped pinning.** Managed references in unmanaged memory must be explicit handles updated by the moving GC. A scoped pin (`fixed`/pin block) yields a raw pointer valid only in that `unsafe` scope; unpinned managed references cannot escape into unmanaged memory. | 2026-12-27 |
| D61 | Arena API | **Explicit `Arena` library type used from `unsafe`.** Create/reset/dispose, raw-pointer allocation, bulk free, no individual free; typed helpers may live in libraries; no special syntax or implicit allocator. | 2026-12-27 |
| D62 | Internal calling convention | **System V AMD64 for all generated functions in v1**, including non-exported ones. Custom internal conventions may be benchmarked later. | 2026-12-27 |
| D63 | Integer overflow | **Trap on overflow in safe code.** Safe integer arithmetic panics on overflow; optimizer removes checks when it can prove no overflow. Explicit wrapping helpers or `unsafe` unchecked operations are used where wrap-around is intended. | 2026-12-27 |
| D64 | `Result`-returning `Main` | **Allow `static Result<(), E> Main()`.** `Ok(())` exits 0; `Err(e)` prints the error to stderr and exits 1. `E` must implement a standard error-formatting interface. | 2026-12-27 |
| D65 | Standard-library packaging | **Bundled with the toolchain as ordinary packages automatically available to projects.** Only a small core (primitives, `Option`, `Result`, basic interfaces) is auto-imported into every file; other namespaces require `using`. `internal` means visible only within the same package (D81). Stdlib version tracks the toolchain. | 2026-12-27 |
| D66 | Project name | **Ava**. The CLI and package name are `ava`; source files use the `.ava` extension. Supersedes the earlier working names Yare and Bix. | 2026-12-27 |
| D67 | License | **Apache License 2.0** (`Apache-2.0`), a permissive OSI-approved license with an explicit patent grant. Copyright 2026 The Ava Project Authors; full text in `LICENSE`. | 2026-12-27 |
| D68 | Task-boundary capabilities | **Two built-in capabilities: `Local` and `Sendable`.** Mutable object graphs are `Local` by default. Only value-safe data, deeply immutable object graphs, trusted synchronized objects, and closures with `Sendable` environments may cross task boundaries. Exclusive mutable-graph transfer is deferred; this is not an ownership system. | 2026-12-27 |
| D69 | Deep immutability | Type-level `readonly` means **deep immutability**; `readonly` fields and locals remain shallow. Safe mutable statics and uncontrolled interior mutability are prohibited. Atomics, locks, and other interior mutation live in trusted synchronized wrappers. Constructors must not expose incompletely initialized deeply immutable objects. | 2026-12-27 |
| D70 | Generic requirements and `?` | Built-in **`sendable` and `equatable` requirements** supplement interface constraints (amending D35). `T?` is reference-only and is not available for an unconstrained `T`; `Option<T>` works for all `T`. `default(T)` is excluded from v1. `Result<T, E>?` propagates `Err` into `Result<U, E>`; `Option<T>?` propagates `None` into `Option<U>`; no cross-conversion. | 2026-12-27 |
| D71 | Cleanup control flow | `using` cleanup runs on normal exit, `return`, `break`, `continue`, `?` propagation, and cooperative cancellation, including across `await`. Cancellation uses explicit control-flow lowering, not exceptions. Panic still aborts immediately without cleanup. | 2026-12-27 |
| D72 | Structured task lifetime | Every task belongs to a task group; the root group is provided by the runtime. Groups wait for all children, including ignored tasks. No detached or fire-and-forget tasks in safe v1. Awaiting a canceled task cancels the awaiting task after cleanup; explicit outcome APIs permit observation. `Err` is an ordinary value and does not cancel siblings. Async `Main` forms are added (amending D40/D46). | 2026-12-27 |
| D73 | Generic representation | Shared reference code uses uniform managed references plus minimal runtime type descriptors where required. Generic statics are per closed instantiation. Constrained interface calls on value types are direct and unboxed; explicit value-to-interface conversion boxes into a GC object. Type metadata for patterns, arrays, equality, and GC is not public reflection. | 2026-12-27 |
| D74 | Null-flow and array rules | Null narrowing applies to stable locals and readonly fields, not arbitrary properties or mutable fields. Constructors must prevent observation of incompletely initialized non-nullable state. Length-only array allocation requires a valid language-defined zero value; all other arrays require an element value or per-index initializer. | 2026-12-27 |
| D75 | GC and backend contract | v1 uses a **precise, generational, compacting, stop-the-world GC**; concurrent collection is not required. GC-capable IR/backend stages must supply stack/register maps, safepoints, barriers, and tracked managed interior references. Raw interior pointers require pinning. Publish allocation/pause benchmarks; no hard-real-time guarantee. | 2026-12-27 |
| D76 | Blocking operations | Blocking FFI and OS operations must be declared with a built-in blocking attribute and use runtime thread-state transitions. The scheduler offloads declared blocking work so it cannot starve worker threads. | 2026-12-27 |
| D77 | Canonical package identity | A package ID is a **canonical Git URL plus an optional repository-relative package path** (amending D49). URL normalization preserves case-sensitive paths. Redirects are fetch locations, not identity changes. One repository may contain multiple packages. | 2026-12-27 |
| D78 | Dependency resolution | v1 permits **one resolved version per package ID** in a dependency graph; incompatible requirements are errors. Resolution is deterministic for a given repository state, uses SemVer 2.0 precedence, excludes prereleases unless requested, and locks commit/tree content. Locked offline builds succeed only from verified cache content. Type identity includes package ID and version. | 2026-12-27 |
| D79 | Numeric failure behavior | Safe remainder by zero, `MIN / -1`, invalid shift counts, and overflowing checked conversions panic. Integer division by zero is defined separately by D87. Explicit truncating/wrapping operations remain available. Allocation failure panics/aborts with a runtime diagnostic; unrecoverable stack overflow aborts. | 2026-12-27 |
| D80 | Equality and hashing | Float equality is IEEE-style; `+0 == -0` and hashes for both match. Arrays and interface values use reference identity; slices and function values have no default `==`. Nullable/`Option`/`Result` equality is structural when their contents are equatable. Hashing follows the same fields as structural equality; mutable hash keys are documented as hazardous. | 2026-12-27 |
| D81 | Visibility unit | **`internal` means the current package, never the whole workspace.** In v1, one project builds one package. | 2026-12-27 |
| D82 | FFI failure boundary | No exception or panic unwinding crosses FFI. An Ava panic during a foreign callback aborts the process; foreign exceptions must not enter Ava frames. | 2026-12-27 |
| D83 | Debug information | Emit **DWARF line tables and source locations early**, before advanced optimization. Full variable/debug-type information can follow. | 2026-12-27 |
| D84 | Panic-isolated tests | `ava test` runs tests in subprocess isolation by default so an aborting test is reported without killing the runner or unrelated tests. | 2026-12-27 |
| D85 | Scope and delivery | **The deliberately large v1 feature set remains unchanged.** Implementation is staged from the native slice through GC, generics, capabilities/concurrency, and tooling. Each stage adds conformance tests and runtime/compile-time benchmarks; implementation speed does not waive semantic or safety validation. | 2026-12-27 |
| D86 | Unit and never types | **`()` is the unit value and type**, used by `void`-like and task APIs at the language/core-library boundary. **`Never` is the bottom type** of diverging expressions such as panic and infinite loops; it is subtype-compatible with every type and has no values. Surface aliases such as `void` and `!` remain a syntax-specification topic. | 2026-12-27 |
| D87 | Integer division by zero | **Integer `/` with a zero divisor evaluates to `0` for every numerator.** Evaluation continues normally; no panic or other control transfer occurs. Remainder by zero still panics under D79, and `MIN / -1` still overflows when the divisor is nonzero. | 2026-12-27 |
| D88 | `long` and numeric conversion | **`long` is a signed 64-bit integer** with `L`/`l` literal suffixes. `int` widens implicitly to `long`; `long` narrows to `int` only through an explicit checked C#-style cast such as `(int)value`. Mixed `int`/`long` arithmetic and comparisons promote to `long`. Checked overflow uses the result type, and D87 applies to both widths. Expanded to the remaining integer types by D90; floating-point rules remain open. | 2026-12-27 |
| D89 | Panic expression | **`panic()` is a built-in, argument-less expression of type `Never`.** It aborts immediately under D28, is valid as an expression statement or in any expected-value context through bottom-type compatibility, and makes its continuation unreachable. Lazy short-circuit semantics are preserved when a panic expression is not evaluated. Custom messages and additional panic APIs remain open. | 2026-12-27 |
| D90 | Integer type family | **Include `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, and `ulong`.** `U`, `L`, `UL`, and `LU` suffixes are case-insensitive. Use C#-style implicit widening and numeric promotion, plus direct `int` literal conversion when the value fits. Every differing numeric pair may be explicitly cast with checked range validation. Small operands promote to `int`; `uint` negation promotes to `long`; `ulong` negation is invalid. Unsigned operations use unsigned comparisons/division and carry-based overflow traps. | 2026-12-27 |
| D91 | Array creation syntax | **`new T[n]`** zero-fills and requires a zero value (D74); **`new T[n](value)`** evaluates the value once and copies it into every element; **`new T[] { a, b }`** lists the elements. A per-index initializer awaits lambdas. | 2026-12-27 |
| D92 | Slice syntax | **`Slice<T>`** is the slice type. `a[start..end]` creates one from an array or slice, and either bound may be omitted. | 2026-12-27 |
| D93 | Hashing surface | **`value.GetHashCode()`** returns an `int` for any type with default equality, following D54 and D80. | 2026-12-27 |
| D94 | Struct field visibility | Struct fields follow D36: **private unless marked `public` or `internal`**. | 2026-12-27 |
| D95 | Null checks on fields | Confirms D74: checking a **mutable field does not narrow it**; copy it to a local first. Locals and `readonly` fields narrow directly. | 2026-12-27 |
| D96 | Primary parameter scope | Confirms D43: primary constructor parameters are visible **only in field initializers**, not in methods. | 2026-12-27 |
| D97 | Constructor overload resolution | **An exact type match wins, then the narrower parameter type.** A call that is still ambiguous is an error. | 2026-12-27 |
| D98 | Constructor visibility | Declared constructors follow D36: **private unless marked `public` or `internal`**. Primary and implicit constructors are public. | 2026-12-27 |
| D99 | Heap limit | The old generation may grow to **the machine's memory** by default; `AVA_GC_HEAP_LIMIT` lowers that. | 2026-12-27 |
| D100 | Nursery and promotion | The nursery is **8 MB** by default. **Every survivor of one minor collection is promoted** to the old generation. | 2026-12-27 |
| D101 | Collector settings | Compiled programs read **environment variables**: `AVA_GC_HEAP_LIMIT`, `AVA_GC_NURSERY`, `AVA_GC_STATS`, and `AVA_GC_STRESS`. | 2026-12-27 |
| D102 | Initial strings | A minimal immutable UTF-8 **`string`**: literals, equality, and hashing only. Other operations come later. | 2026-12-27 |
| D103 | Error-formatting interface | The prelude declares **`IError` with `string Message()`**. `Main` prints `Error: ` and the message to stderr (completing D64). | 2026-12-27 |
| D104 | Interface implementation | Implementing methods must be **`public`**. There is no explicit form that hides them from the type itself. | 2026-12-27 |
| D105 | Struct-to-interface conversion | **Requires a cast**, because it allocates a box. Classes convert implicitly. | 2026-12-27 |
| D106 | Downcasts | **Casts cannot go down** from an interface; `is` is the only way. | 2026-12-27 |
| D107 | Struct methods | `this` is a **readonly copy**, so a method cannot change the struct and returns a changed one instead. | 2026-12-27 |
| D108 | Scope of `T?` | **Reference types only**, and never a type parameter, even a constrained one. `Option<T>` covers the rest. | 2026-12-27 |
| D109 | Typing of `None`, `Ok`, and `Err` | They take their type **from the context**, so `var x = None;` is an error. `Some(x)` infers. | 2026-12-27 |
| D110 | Pattern variable scope | As in C#, those of an `if` belong to the **enclosing block**; those of a `while` belong to the loop. | 2026-12-27 |
| D111 | Static field initialization | **Before `Main`, in dependency order**: every static of a non-generic type, and those of the generic instantiations in use. Possible cycles are compile errors, even through paths that never run. | 2026-12-27 |
| D112 | Explicit type arguments | `F<A, B>(x)` as in C#, so `F(a < b, b > (c))` **parses as a generic call**. | 2026-12-27 |
| D113 | `void` and `()` | **The same type.** The result of calling a function declared to return either one cannot be stored. | 2026-12-27 |
| D114 | Constructors that become identical | If type arguments make two constructors equally good, the call is **ambiguous**; neither is preferred. | 2026-12-27 |
| D115 | Arrays and slices | An array does **not convert implicitly** to `Slice<T>`. | 2026-12-27 |
| D116 | `this` in base constructors | If a base constructor uses `this` as a whole object, a derived class must give its fields without a zero value **initializers**, which run first. Otherwise an override could see an unset field (D74). | 2026-12-27 |
| D117 | Reuse of inherited names | A derived class **cannot reuse an inherited member's name**, except to override it. Private names can repeat. | 2026-12-27 |
| D118 | Generic virtual methods | A virtual method **cannot have type parameters of its own**. | 2026-12-27 |
| D119 | Struct properties | **No setters**, because struct methods cannot change the struct (D107). | 2026-12-27 |
| D120 | Automatic properties in constructors | A type's own constructor reads and writes an automatic property's **storage directly**, even if the property is virtual. | 2026-12-27 |
| D121 | Type tests on classes | As in C#, `is` can test **any non-sealed class against any interface**, because a derived class could implement it. | 2026-12-27 |
| D122 | `switch` expression | A C#-style **`switch` expression** with `when` guards (D37), which **must cover every case**. The `switch` statement is deferred. | 2026-12-27 |
| D123 | Lambda types | A lambda gets its type **from its context**, so `var f = x => 1;` is an error. | 2026-12-27 |
| D124 | Functions as values | A function's name is **not a value** yet. Write `x => F(x)`. | 2026-12-27 |
| D125 | Null checks and lambdas | If any lambda reassigns a captured variable, null checks **do not narrow that variable** anywhere in the function (D74). | 2026-12-27 |
| D126 | Lambdas in struct constructors | They **cannot use `this`** or its members. | 2026-12-27 |
| D127 | Lambda parameter names | They **cannot reuse the name** of a variable around the lambda. | 2026-12-27 |
| D128 | Negated patterns | **`not null` only.** `not` with other patterns stays deferred (D37). | 2026-12-27 |
| D129 | `switch` coverage | Numbers, `bool`, null, `Option`, `Result`, and tuples of these can be covered **without `_`**. A `switch` on classes or interfaces always needs `_`. | 2026-12-27 |
| D130 | Attribute schedule | Built-in attributes (D56) arrive **with the features that use them**: C interop and layout in step 8, tests in step 11. | 2026-12-27 |
| D131 | Null checks in lambdas | A null check on a field, even a `readonly` one, **does not carry into a lambda**, which may run while the object is still being constructed. | 2026-12-27 |
| D132 | Sharing classes | A program's class is `sendable` only if **marked `readonly`** (D69). This is never inferred. The library's `synchronized` classes are sendable too (D137). | 2026-12-27 |
| D133 | Sendable functions | **`sendable (A) -> R`** is a type of its own. A lambda converts to it if every capture is sendable and never assigned after its declaration. It converts to the plain type, not the reverse. | 2026-12-27 |
| D134 | Readonly interfaces | A **`readonly interface`** can be implemented only by readonly types, and its values are sendable. `IError` is not one. | 2026-12-27 |
| D135 | Generic readonly types | A field of type `T` in a readonly type needs **`where T : sendable`**. | 2026-12-27 |
| D136 | Readonly constructors | The constructor of a readonly class uses `this` **only for its own fields and automatic properties**. | 2026-12-27 |
| D137 | Trusted synchronized types | **`synchronized sealed class`**, which only the built-in library can declare. Readonly types may contain them. Replaced by D198. | 2026-12-27 |
| D138 | C functions | **`[Import("name")] static extern`** declares one, and calling it needs unsafe code. Libraries are named on the command line: `ava build X.ava helper.o -L dir -l m`. Unused imports need no library. | 2026-12-27 |
| D139 | Strings to C | `string` parameters are passed as a **zero-terminated copy** that is freed after the call. A string that contains a zero character panics. C cannot return strings. | 2026-12-27 |
| D140 | Callbacks from C | An `extern` parameter can have a function type, and the argument is the **name of a static function** that is not generic. This is an exception to D124. | 2026-12-27 |
| D141 | Layout attributes | **`[Pack(n)]`** on structs and **`[Offset(n)]`** on all of a struct's fields or none (D48), only for structs that are **not generic and contain no references**. Fields that overlap can be used only in unsafe code, and such a struct has no `==`. | 2026-12-27 |
| D142 | `using` | **`IDisposable`** with `void Dispose()`, and both `using (var x = e) { }` and `using var x = e;`. | 2026-12-27 |
| D143 | `using` resources | The variable and a struct's fields **cannot be assigned**, and a nullable resource must be checked against null first. | 2026-12-27 |
| D144 | Casts to enums | A cast **panics if no member has the number**, as does such a value from C, except inside structs and behind pointers. There is no direct cast between two enums. | 2026-12-27 |
| D145 | Enum members | Their values are **integer literals and must differ**. An enum needs at least one member. | 2026-12-27 |
| D146 | Enum zero values | An enum has a zero value **only if a member is 0**. | 2026-12-27 |
| D147 | Enums in `switch` | Naming every member covers an enum, and a case for `_` after that is **unreachable, so an error**. If the value is a number without a member, which D144 allows inside C structs and behind pointers, the `switch` **panics**. | 2026-12-27 |
| D148 | Pointers in declarations | Fields, parameters, and return types can name pointer types anywhere, but **safe code cannot use their values**. What they point to cannot be or contain a reference or a type parameter. | 2026-12-27 |
| D149 | Unsafe members and lambdas | Lambdas in unsafe code are unsafe too, but cannot use the pointer of a `fixed`. An `unsafe` method **cannot implement or override** one that is not. | 2026-12-27 |
| D150 | `unchecked` and `sizeof` | Both **need unsafe code**. `unchecked` does not reach into called functions or lambdas. | 2026-12-27 |
| D151 | Untyped memory | **`void*`**, `Memory.Allocate(size)`, `Memory.Free(pointer)`, and `Arena` with `Allocate`, `Reset`, and `Dispose` (D61). Memory is zeroed. Amending D61, **safe code can call `Arena.Dispose`**, but nothing else here. | 2026-12-27 |
| D152 | Async calls with local values | A call that returns a task can take values that are not sendable, as arguments or receiver, **only if it is awaited at once**, because the caller is then paused. This amends the rule in 3.2 that they must always be sendable. An async lambda that captures such values is accepted only where the parameter is declared to return a task. | 2026-12-27 |
| D153 | Task groups | **`await TaskGroup.Open(async group => ...)`**. `group.Run(f)` starts work on another thread, and the `await` ends when all of the group's tasks have. | 2026-12-27 |
| D154 | Locks | **`Mutex<T>`** creates and owns its value, which only the lambda given to **`With`** can reach. Both lambdas and the result must be sendable. The lambda cannot use `await`, and locking the same mutex again inside it panics. | 2026-12-27 |
| D155 | Channels | **`Channel<T>`** always has a fixed capacity, with `Send`, `Receive`, and `Close`. `Send` returns false once the channel is closed, and `Receive` returns `None` once it is closed and empty. | 2026-12-27 |
| D156 | Cancellation | **`group.Cancel()`**, without tokens. Every `await` is a point where a canceled task can stop, as is `Task.CheckCanceled()` (see D165). `task.Outcome()` and `Task.Timeout(milliseconds, f)` return an `Option`, which is `None` if the task was canceled or took too long. | 2026-12-27 |
| D157 | Errors across tasks | **`IError` becomes a `readonly interface`**, amending D134, so error types must be readonly. | 2026-12-27 |
| D158 | Task results | They must be sendable, unless the call is awaited at once. A task that nobody uses, as in `Fetch(1);`, is an **error**. | 2026-12-27 |
| D159 | Atomic numbers | **`AtomicInt` and `AtomicLong`** with `Load`, `Store`, `Add`, and `CompareExchange`. `Add` panics on overflow. | 2026-12-27 |
| D160 | Limits of `await` | Async lambdas are allowed. `await` is an error in a `fixed` block and in a function that C calls. `Dispose()` stays synchronous, so there is no `await using`. | 2026-12-27 |
| D161 | Threads | The pool has **one thread per processor core**, which `AVA_THREADS` changes. Another thread takes over while one is in a `[Blocking]` call. There are no raw threads for now. | 2026-12-27 |
| D162 | Order of step 10 | **`async` on one thread, then many threads, then waiting for files and sockets.** | 2026-12-27 |
| D163 | Semaphore | **Not in v0.1; to be added later.** It would limit how many tasks do something at once, for example with `using var slot = await semaphore.Acquire();`, so that cancellation gives the slot back too. Until then, a `Channel<T>` with a fixed capacity (D155) can serve that purpose. | 2026-12-27 |
| D164 | Async work in groups | **`group.RunAsync(f)`** for functions that return a task, next to `group.Run(f)` for ordinary ones, because methods cannot be overloaded. | 2026-12-27 |
| D165 | Checking for cancellation | **`await Task.CheckCanceled()`**, amending D156. Without exceptions, only an `await` can end the function around it. | 2026-12-27 |
| D166 | Discarding a value | **`_ = value;`** is a statement. It is how to start a task that only its group waits for (D158). | 2026-12-27 |
| D167 | Canceled `Main` | Prints **`Error: Main was canceled`** to stderr and exits with 1. | 2026-12-27 |
| D168 | Lambdas that forward a task | A lambda such as `() => Use(data)` is not awaiting at once (D152), so if `data` is not sendable it must be **`async () => await Use(data)`**. | 2026-12-27 |
| D169 | Canceled group function | If the function given to `TaskGroup.Open` is canceled, **so is the rest of its group**. | 2026-12-27 |
| D170 | Deadlock | The program **panics** if every task is waiting for another one. | 2026-12-27 |
| D171 | Waiting for a mutex | `With` (D154) **blocks its thread** until the mutex is free, rather than pausing the task, so the code inside should be short. | 2026-12-27 |
| D172 | Result of `Add` | `Add` on `AtomicInt` and `AtomicLong` (D159) **returns the new number**. | 2026-12-27 |
| D173 | Closing a channel | Calls of `Send` that are waiting **return false**. Values already in the channel can still be received. | 2026-12-27 |
| D174 | Channel capacity | It must be **at least 1**; anything less panics. | 2026-12-27 |
| D175 | Canceled `Receive` | If a task is canceled just as it receives a value from a channel, **the value is lost**. | 2026-12-27 |
| D176 | Nursery size | The default grows with the number of threads, **8 MiB for each, up to 64 MiB**. `AVA_GC_NURSERY` (D101) sets a fixed size. | 2026-12-27 |
| D177 | `Lock<T>` | **`Lock<T>` replaces `Mutex<T>`** (D154), for ordinary and async code: `With`, and `await WithAsync`, whose function may use `await`. The kind is chosen at creation: **`LockKind.Standard`** (the default), **`Spin`** (very short work, without `await`), or **`Fair`** (first come, first served). There is no reader/writer lock for now. | 2026-12-27 |
| D178 | No `sendable` and `equatable` keywords | The two words **leave the language**, amending D70 and D133. The compiler **still checks** both, so safe code stays free of data races (D68). See D180 for what replaces them. | 2026-12-27 |
| D179 | Types in the standard library | `Option`, `Result`, and similar types **move from the compiler into the core standard library** (D65), and programs can **replace the library's types with their own**. The rules of type checking stay the same for all code. `Option` and `Result` are ordinary unions in the library since step 11. Projects can replace them. | 2026-12-27 |
| D180 | Spelling of the capabilities | **`where T : IEquatable`** and **`where T : ISendable`**, library interfaces that the compiler fills in, and **`Sendable<() -> T>`** for functions (D178). | 2026-12-27 |
| D181 | Waiting for descriptors | **`Task.UntilReadable(descriptor)`** and **`Task.UntilWritable(descriptor)`**, which safe code can call. | 2026-12-27 |
| D182 | Broken descriptors | Waiting for a descriptor that is invalid or has failed **just ends**. The next call that uses it reports the error. | 2026-12-27 |
| D183 | Ordinary files | They **always count as ready**. Calls that may read them slowly should be `[Blocking]`. | 2026-12-27 |
| D184 | After a blocking call | The thread **continues at once** (D161), even if more threads than `AVA_THREADS` then run for a moment, because it may hold a lock that the others wait for. | 2026-12-27 |
| D185 | Number of threads | **At most 2048** in total. Beyond that, no thread takes over for a blocked one. | 2026-12-27 |
| D186 | Spin locks in async code | `WithAsync` on a lock of kind `Spin` (D177) **panics** when the program runs. The compiler does not catch it. | 2026-12-28 |
| D187 | How long `WithAsync` lasts | It keeps the lock until **every task that its function started has ended**. | 2026-12-28 |
| D188 | Taking a lock twice | Using a lock again inside its own `With` or `WithAsync` **panics**, also from a task started inside. | 2026-12-28 |
| D189 | Library namespaces | The root is **`Ava`**. `Ava` itself needs no `using`: `Option`, `Result`, `IError`, `IDisposable`, `IEquatable`, `ISendable`, `Sendable`, `Task`, and `TaskGroup`. Others do: `Ava.Threading` (locks, channels, atomics), `Ava.Memory`, `Ava.IO`, `Ava.Net`, and `Ava.Testing`. A program's own type **wins over** one that is imported automatically. The three requirements are not in a namespace yet. | 2026-12-28 |
| D190 | Library packages | The library consists of **ordinary packages that come installed with the toolchain and can be pinned, updated, or replaced**, amending D65, which tied their version to the toolchain. The compiler finds the types that syntax needs through **markers** in the package. Built in stay primitive types, arrays, slices, pointers, function types, the text of strings, the garbage collector, startup, the capability rules (D178), and the lowering of `async`. The library consists of the packages `ava/core`, `ava/tasks`, and `ava/std` since step 11. They can be replaced; pinning and updating them is not built yet. | 2026-12-28 |
| D191 | Namespaces | **`namespace Game.Physics;`** once at the top of a file, for the whole file (D20). Folders do not matter to the compiler. `using Short = Long.Name;` gives a short name. There is no form with braces. | 2026-12-28 |
| D192 | Unions | **`union Option<T> { Some(T value), None }`** declares a type whose values are each one of the cases. `switch` checks that all are covered. A case can be written without the type's name if only one visible union has a case with that name. `Option` and `Result` become ordinary unions (D179). | 2026-12-28 |
| D193 | Extension methods | Added now, amending D27. A static method whose first parameter has **`this`** before it, as in `static int CountWords(this string text)`, can be called as `text.CountWords()`. The form with `extension` blocks from newer versions of C# is not used. See D194 for properties. | 2026-12-28 |
| D194 | Extension properties | They look like an extension method that has **the property's name, with `get` and `set` in place of its body**: `static bool IsBlank(this string text) { get => ...; }`, used as `text.IsBlank`. | 2026-12-28 |
| D195 | Indexers | Amending D38, types can declare **`public T this[int index] { get => ...; set => ...; }`**. As an extension it is **`static T this<T>[this List<T> list, int index] => ...`**. In extension properties and indexers, every type parameter must appear in the extended type. | 2026-12-28 |
| D196 | Extension rules | Any class can contain extensions, which are visible through a `using` for its namespace. **A type's own member wins**, and two that fit equally well are an error. They cannot use private members. `set` is only for classes and interfaces. | 2026-12-28 |
| D197 | Markers | **`[Language("Option")]`** tells the compiler which type to use for syntax that needs one (D190): `Option`, `Result`, `Error`, `Disposable`, `Task`, and `Scheduler`. Any package can use it, and a program has exactly one type for each marker that it needs. | 2026-12-28 |
| D198 | Shared types in programs | An **`unsafe` class can implement `ISendable`**, by which its author promises that threads can share its objects. This replaces `synchronized` (D137). Atomic operations on fields become available to `unsafe` code. | 2026-12-28 |
| D199 | Project file | **`ava.jsonc`** has `name`, `version`, `kind`, `ava` (compiler versions), `link`, `dependencies`, and **`replace`**, which only the program being built can use and which applies to all its packages. `ava/core`, `ava/tasks`, and `ava/std` are available without being listed. Single files still build without a project. | 2026-12-28 |
| D200 | Compiling packages | They are distributed **as source and compiled together with the whole program**. | 2026-12-28 |
| D201 | Order of step 11 | Files and namespaces; unions, indexers, and extensions; the library moved out of the compiler; projects, commands, and tests; packages from Git; **the missing basics** (`for`, `foreach`, `+=`, `char`, strings, floating point, bitwise operators); then the new library. All of it is built. | 2026-12-28 |
| D202 | Tool details | Commands: `new`, `build`, `run`, `test`, `bench`, `add`, `remove`, `restore`, `clean`. Sources are in `src`, and `tests` is only for `ava test`. Packages are kept in `~/.ava/packages`. The newest version that fits is chosen and kept by `ava.lock` until `ava restore --update`. Installing runs no code, and `ava add` names packages with `unsafe` code. | 2026-12-28 |
| D203 | Tests | **`[Test] static void Adds()`**, also `async Task`. A test fails if it panics or returns `Err`. `Ava.Testing` has `Assert.Equal` and `Assert.True`. | 2026-12-28 |
| D204 | Equal names | Two packages can use the same namespace. Using a name that both declare is an **error** until one gets a short name. A repository can hold several projects; a workspace file comes later. The workspace file is not built yet. | 2026-12-28 |
| D205 | Name lookup | A name means, in this order: a short name of the file, a type in its own namespace and those around it, a type in an imported namespace, and a type in `Ava`. Two imports with the same name are an error **only where the name is used**. | 2026-12-28 |
| D206 | Namespace rules | Programs cannot declare types in `Ava` or below it. A type and a namespace cannot have the same full name. `namespace` and `using` come in either order, before all types. | 2026-12-28 |
| D207 | Cases of the same name | If several visible unions have a case with the name that is written, the union must be written too, as in `Option.None`. In a pattern, **the tested value decides**. A variable, field, property, or function of that name is chosen over a case. | 2026-12-28 |
| D208 | Zero value of a union | It is the **first case without values**, such as `None`. A union in which every case has values has none. | 2026-12-28 |
| D209 | Choosing an extension | The **nearest namespace** comes first (D205), then the most specific type. Members that cannot be used, such as private ones, do not get in the way. `this string? text` allows null. | 2026-12-28 |
| D210 | One indexer per type | A type can have one indexer, because there is no overloading. **An extension indexer for a type that already has a public one is an error.** Arrays and slices only have one for a single value. | 2026-12-28 |
| D211 | Internal | **`internal` members and types can be used only inside their package** (D81). Types are internal unless they are marked `public`. | 2026-12-28 |
| D212 | Unsafe classes | All code in an **`unsafe class`** or struct is unsafe, but safe code can use it. Its author answers for the tasks that it starts, but callers are told what they share if a function returns a task or something that contains one. | 2026-12-28 |
| D213 | Promise of derived classes | A class that derives from one that implements `ISendable` (D198) **must make the same promise**. | 2026-12-28 |
| D214 | Atomic operations on fields | **`Atomic.Exchange(field, value)`** and **`Atomic.CompareExchange(field, expected, value)`** in unsafe code, for `int` and `long` fields of objects. | 2026-12-28 |
| D215 | Namespaces of packages | The files of a library package **must have a `namespace`**. | 2026-12-28 |
| D216 | Direct runtime calls | **`[Direct]`** calls a short function of Ava's own runtime (`ava_…`) without preparing for a garbage collection. | 2026-12-28 |
| D217 | Built-in requirements | `IEquatable`, `ISendable`, and `Sendable` **stay in the compiler**, because it decides which types meet them. This amends D189 and D190. | 2026-12-28 |
| D218 | Editor support | After part 7 of step 11 (D201): **several errors at once and warnings**, whose severity can be chosen, then a **language server and a VS Code extension**. Not built yet. | 2026-12-28 |
| D219 | Build output | The commands write only to **`build/`** in the project. `ava clean` deletes only the program and the test program there. | 2026-12-28 |
| D220 | Where a test failed | A panic in `ava test` shows the **file and line of each call** that led to it, without those inside the library. | 2026-12-28 |
| D221 | Time limit of tests | **60 seconds** for each test. `--timeout` changes it. | 2026-12-28 |
| D222 | Output and input of tests | What a test prints is shown only if it fails, and shortened if it is very long. Tests have no input. | 2026-12-28 |
| D223 | Building libraries | `ava build` only **checks a library for errors**, because it is compiled together with the programs that use it (D200). | 2026-12-28 |
| D224 | Ignored sources | Files and folders in `src` and `tests` whose names start with `.` are ignored, and so are links to folders. | 2026-12-28 |
| D225 | Benchmarks | `ava bench` (D202) comes with **step 12**, because it needs optimized programs. | 2026-12-28 |
| D226 | Git for packages | Ava runs the **`git` program that is installed** on the computer, with its settings for signing in, instead of containing Git itself. Only downloading packages and choosing versions needs it. | 2026-12-28 |
| D227 | Lock file hash | `ava.lock` has the commit and **a SHA-256 hash that Ava computes** from the package's files, amending D49 and D53, which used Git's tree hash. It can be compared without Git. | 2026-12-28 |
| D228 | Versions of packages | Tags such as **`v1.2.0` or `1.2.0`**. A dependency can also be **a commit**, which `ava add` uses for branches, other tags, and repositories without versions. Versions before a release, such as `v1.2.0-beta`, are never chosen by themselves. | 2026-12-28 |
| D229 | Packages in folders | Two slashes separate the repository from the folder, as in **`https://github.com/bob/tools//physics`**, amending D77. Its tags are such as `physics/v1.2.0`. | 2026-12-28 |
| D230 | Missing packages | `ava build`, `ava run`, and `ava test` **download what is missing**, and keep to `ava.lock`. | 2026-12-28 |
| D231 | Usable packages | A project can use only the packages that **it lists itself**, and not those that they need. | 2026-12-28 |
| D232 | Equal full names | Each package uses its own type. A program **cannot use a full name that two packages declare**, because a short name cannot tell them apart either. This amends D204. | 2026-12-28 |
| D233 | Versions of the library | `ava/core`, `ava/tasks`, and `ava/std` exist only in the version that comes with Ava, or as a folder through `replace`, until they have an address. | 2026-12-28 |
| D234 | Git servers | **Every address that Git can read** is allowed, with a warning if it is not encrypted. Ava never asks for passwords. | 2026-12-28 |
| D235 | Loops | **`for` and `foreach`**. The variable of a `foreach` is **new in each round** and cannot be assigned. That of a `for` is **shared by all rounds**, as in C#, which settles what D39 means by per-iteration capture. | 2026-12-28 |
| D236 | What `foreach` accepts | Arrays, slices, strings, and every type with **`GetEnumerator()`**, whose result has `MoveNext()` and `Current`. It is disposed of if it implements `IDisposable`. | 2026-12-28 |
| D237 | Compound assignment | `+=` and the like, `++`, and `--` are **statements only**. Each part of the target is evaluated once. | 2026-12-28 |
| D238 | `char` | **A whole Unicode character of 32 bits**, more precisely a scalar value. Numbers become one only through a checked cast. | 2026-12-28 |
| D239 | Strings | **`Length` and indexes count UTF-8 bytes**, and `foreach` gives characters. A slice that would cut a character apart **panics**. This extends D102. | 2026-12-28 |
| D240 | Joining strings | **`+`** joins a string with numbers, `bool`, `char`, strings, and every type with **`string ToString()`**, but nothing that may be null. | 2026-12-28 |
| D241 | Floating-point numbers | **`float` and `double`** follow IEEE 754. Every integer type converts to them implicitly, and only a checked cast converts back. **Patterns cannot test for them**; `when` can. | 2026-12-28 |
| D242 | Marker for strings | **`[Language("Text")]`** marks the library class with what the language needs for strings, in addition to those of D197. | 2026-12-28 |
| D243 | Missing elements | Brackets on a collection **panic** if there is no such element or key, as for arrays. **`Get` returns an `Option`**. | 2026-12-28 |
| D244 | Order of dictionaries | `foreach` goes through the entries **in the order in which their keys were added**. | 2026-12-28 |
| D245 | File operations | **Both forms**: ordinary calls such as `File.ReadText(path)`, during which other tasks go on, and `await File.ReadTextAsync(path)`. Sockets always need `await`. | 2026-12-28 |
| D246 | Errors of the operating system | **Separate types, `FileError` and `NetworkError`**, each with a kind that `switch` can test and a message that names the file or address. | 2026-12-28 |
| D247 | What the compiler does | **Only what turns source code into programs**: lexing, parsing, semantic analysis, types and generics, intermediate representations, optimization, assembly, object files, diagnostics, and debugging information. **Types such as `Task<T>`, `Channel<T>`, and `Dictionary<K, V>` are implemented only in the library.** The compiler knows the language's constructs and calls what the library marks for them (D197). It does not look for library types by name. | 2026-12-28 |
| D248 | The runtime | It **stays, but only for what the library cannot do**: the garbage collector, threads, startup, and basic panics. Messages, arenas, and the text of floating-point numbers are in the library since step 11. After all steps are finished, we look again at moving **hashing, the thread pool, waiting for files, and perhaps the collector** out of C. | 2026-12-28 |
| D249 | Collections | **`List<T>`, `Dictionary<K, V>`, `HashSet<T>`, `Queue<T>`, and `Stack<T>`** in `Ava.Collections`. Changing one during `foreach` panics. Tasks share them only through a `Lock<T>`. `Sort` takes a function that says what is less, and keeps equal elements in order. | 2026-12-28 |
| D250 | Text functions | **`Contains`, `StartsWith`, `EndsWith`, `IndexOf`, `Split`, `Trim`, `Replace`, `ToUpper`, and `ToLower`** for every string, without a `using`. The last two change **only ASCII letters** for now. `ParseInt`, `ParseLong`, and `ParseDouble` return an `Option`. `Ava.Text` has `TextBuilder`, and `Encoding.FromUtf8`, which returns an `Option`; `text.ToBytes()` is the reverse. | 2026-12-28 |
| D251 | Files and the console | **`File`** with `ReadText`, `ReadBytes`, `WriteText`, `WriteBytes`, `Exists`, `Delete`, and `Open`, also in the forms of D245. Text that is not UTF-8 is an error. **`Console`** with `Write`, `WriteLine`, `WriteError`, and `ReadLine`. | 2026-12-28 |
| D252 | Network | **`TcpListener`, `TcpStream`, and `UdpSocket`**, all `IDisposable`. Names are looked up with the system's own function, in a `[Blocking]` call. | 2026-12-28 |
| D253 | Results for canceled tasks | If the awaited task has finished and its result can hold something **`IDisposable`**, `await` **gives it to the waiting task even if that is canceled**, which then stops at its next other `await`. Otherwise nobody could close an open file or connection. | 2026-12-28 |
| D254 | Arguments | **`Main(string[] args)`**, without the program's name. `Main()` still works. One that is not valid UTF-8 is an error before `Main` runs. `ava run` passes on what comes after `--`. | 2026-12-28 |
| D255 | Lengths of time | **Plain numbers with the unit in the name**, such as `watch.Milliseconds`. A type for them can come with user-defined operators. | 2026-12-28 |
| D256 | Date and time | `Ava.Time` has **`Stopwatch`**, and **`DateTime`**, which is always in UTC for now. | 2026-12-28 |
| D257 | Directories | **`Directory`** with `List`, sorted by name, `Create`, `Delete` for empty ones, `DeleteAll`, and `Exists`, also in async forms. `File.Move` and `File.Copy` never replace anything. **`Path`** works only with the text. | 2026-12-28 |
| D258 | Environment | **`Environment.Get(name)`** returns an `Option`. Variables cannot be changed, because C code in other threads may be reading them. | 2026-12-28 |
| D259 | Order of step 12 | Arguments, time, and directories; `ava bench`; constant folding, copy propagation, and removing code without effect; inlining; fewer checks of bounds and overflow; better instruction selection and register allocation. **An optimization stays only if benchmarks show that it helps.** | 2026-12-28 |
| D260 | `ava bench` | Measures functions with **`[Bench]`**, usually in the folder `benchmarks`. Each runs in **processes of its own until the time is steady**. Shows the time, how much it varies, and the memory for each call. **`--save`** keeps the measured program, and later runs measure both in turns and show the difference, because the times of one program differ by up to 20% from hour to hour. | 2026-12-28 |
| D261 | Order of the optimizations | Refines D259: (1) constant folding and propagation, copy propagation, dead code; (2) **inlining and devirtualization**; (3) common subexpressions, loop-invariant code, bounds checks, induction variables, dead stores; (4) strength reduction, peephole, instruction selection, register allocation; (5) escape analysis; (6) tail calls, unrolling, scheduling, vectorization. The last group is tried last: tail calls hide callers from the trace of a panic, and overflow checks prevent most vectorization. **Each stays only if benchmarks show that it helps.** | 2026-12-28 |
| D262 | Last group of optimizations | **Tail calls, unrolling, scheduling, and vectorization are dropped for v1**, which amends group 6 of D261. Tail calls hide callers from the trace of a panic, overflow checks prevent most vectorization, and compiling already takes longer. | 2026-12-31 |
| D263 | Nesting | Statements, expressions, types, and patterns can be nested up to **500 levels** deep, so that no phase of the compiler can overflow the stack. Each operator in `a + b + c` counts as a level. | 2026-12-31 |
| D264 | Size of values | Tuples, structs, and unions can have up to **1,000 fields**, counting those inside of others. | 2026-12-31 |
| D265 | Conformance suite | **`tests/conformance`** has a folder for each chapter of `LANGUAGE.md`. Each test is an `.ava` file whose **first line says what must happen**, so that it does not depend on this compiler. | 2026-12-31 |
| D266 | Order of step 13 | Fuzzing the compiler; conformance suite; stress tests of the runtime and the garbage collector; reproducible builds and verification of packages; debugging; budgets; documentation, cleanup, and the first release. | 2026-12-31 |
| D267 | Variables in debuggers | **`--debug`** for `ava build` and `ava run`. It turns off all optimization of the program and gives every variable **memory in the stack frame that always has its value**. Optimized programs only have functions, lines, and callers. | 2026-12-31 |
| D268 | Values in debuggers | A **script for GDB comes with Ava** and shows strings, collections, unions, and objects as they are written in Ava. `ava build --debug` prints the command that uses it. | 2026-12-31 |
| D269 | Tests of debugging | The tests **run programs in GDB**, which is part of the development container. Where it is missing, they are skipped and say so. | 2026-12-31 |
| D270 | Where budgets are checked | The **size of the machine code in the normal tests**, since it is always the same. **Time, pauses, and memory with `benchmarks/check.sh`**, before releases and after changes to the optimizer or the collector. The best of up to 5 runs counts. | 2026-12-31 |
| D271 | Budgets | About **1.5 times the first measurements for times and pauses, 1.25 times for memory, and 1.1 times for size**. The limits are in `benchmarks/compiler/Budgets.cs`; those for times hold for one named processor. | 2026-12-31 |
| D272 | Long pauses in v1 | **Accepted and documented:** a full collection pauses the program for about 1 ms for each MiB of small live objects. Shorter pauses are the first goal after v1. | 2026-12-31 |
| D273 | First version | **0.1.0, a preview.** Later versions can change the language and the library. Version 1.0 will promise that programs keep compiling. | 2026-12-31 |
| D274 | What people download | **One executable of machine code** (Native AOT) for Linux on x86-64, which needs no .NET. The library, the C runtime, and the script for GDB are inside it. It writes them once to `~/.ava/installed`, because `cc` and `gdb` must read them. `as` and `cc` must be installed. | 2026-12-31 |
| D275 | Making a release | **`release.sh`** makes the package, tries it without .NET, and runs all tests and budgets with it. | 2026-12-31 |
| D276 | Publishing | On **GitHub**, with the history, where the tests run for each change. Commits show no private e-mail addresses. | 2026-12-31 |

### 3.1 Accepted outline by area

**Project identity (D66, D67).**

- The language and project are named **Ava**. The command-line tool is `ava`, and source files use `.ava`.
- Ava is released under the **Apache License 2.0**. The full license text is in `LICENSE` at the repository root; the copyright holder is “The Ava Project Authors.”

**Memory, GC, and low-level control (D6, D7, D19, D23, D44, D47, D48, D60, D61, D63, D69, D71, D75, D79, D82, D87, D99–D101, D138–D143, D148–D151).**

- Safe code uses GC-managed references, value types, and slices. `unsafe` provides raw pointers, manual allocation/free, arenas, and FFI.
- GC target: precise, generational, moving, compacting, high allocation throughput, low pauses; the initial collector is stop-the-world. Stack maps, safepoints, write barriers, and handles/pinning are backend/runtime requirements.
- Managed references cross into unmanaged memory only as opaque GC handles. Lexically scoped pinning yields raw pointers valid only inside the `unsafe` pin scope.
- `Arena` is an explicit standard-library type used from `unsafe`: create/reset/dispose, raw-pointer allocation, bulk free, no individual free, no special syntax. Only `Dispose` can also be called from safe code (D151).
- Mutable by default, with shallow `readonly` fields/locals, `const`, and class/struct-level `readonly` for verified deep immutability.
- Safe indexing is always bounds-checked; optimization elides provable checks; unchecked access requires `unsafe`.
- Safe integer arithmetic and checked conversions trap on overflow; division/remainder/shift edge cases follow D79 and D87. Explicit helpers express wrapping, truncation, or saturation.
- Cleanup is explicit: no destructors or finalizers; `using` guarantees cleanup on normal and cooperative-cancellation exits, but never after an aborting panic.
- Struct layout is deterministic C-like (declaration order, natural alignment/padding); class layout is opaque; attributes allow explicit interop layout in `unsafe`.
- Still open: the API for GC handles in Ava code.

**Errors, nullability, and entry point (D9, D10, D28, D40, D42, D64, D70, D72, D74, D89).**

- Recoverable errors are `Result<T, E>`; bugs panic; no exceptions. `?` unwraps a same-error `Result` or `Option` and returns the failure case early; no implicit error conversion.
- Reference types are non-nullable unless `T?`, with stable-value flow-sensitive checking and constructor definite-assignment rules. `Option<T>` is the generic/value-type optional representation.
- A panic aborts immediately; no unwinding, recovery, or cleanup. The built-in `panic()` expression has type `Never`, is bottom-compatible with every expected type, and preserves lazy evaluation (D89).
- Entry point is a unique static `Main` in a class, with no parameters or `string[] args`, returning `void`, `int`, `Result<(), E>`, `Task`, `Task<int>`, or `Task<Result<(), E>>`. `Ok(())` exits 0; `Err(e)` prints the error to stderr and exits 1; `E` implements the prelude interface `IError` (D103).
- Still open: panic/cancellation message and exit-code details.

**Types, generics, and syntax (D8, D17, D21, D27, D32–D43, D54–D56, D63, D70, D73, D74, D80, D81, D86, D88, D90–D98, D102, D104–D151).**

- Classes (GC references, single inheritance), structs (values), interfaces, and enums; no multiple class inheritance.
- Generic code is specialized for value-type arguments; reference-type arguments share code with minimal type descriptors. Interface constraints are supplemented by the built-in `ISendable` and `IEquatable` requirements (D180).
- Functions are first-class via built-in invariant function types (e.g., `(int, int) -> int`); lambdas target them; no named delegates or events initially. Closures capture by reference to hoisted variables; loop variables are captured per iteration.
- Classes inheritable unless `sealed`; methods non-virtual by default; `virtual`/`abstract`/`override` opt in.
- Primary constructors use initializer-scoped parameters; secondary constructors chain via `: this(...)`; constructor overloading allowed; definite assignment and safe initialization required.
- Visibility defaults: members private; top-level types package-internal. `internal` never implicitly spans a workspace.
- Syntax includes `var`, properties (auto + full accessors), expression-bodied members, selected pattern forms, tuples/destructuring, lambdas/closures, and built-in attributes only. No string interpolation or null operators (`?.`, `??`) in v1; no operator or method overloading. `using` blocks are included for cleanup.
- Default equality: primitives/enums/strings by value, classes/arrays/interfaces by reference, eligible structs/tuples field-wise; slices/functions have no default `==`; no user-defined `==` in v1. Hashing follows equality.
- `()` is the unit type/value. `Never` is the value-less bottom type assigned to panic and other diverging expressions, allowing them in any expression context.
- Integer types are `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, and `ulong`. Widening is implicit, direct `int` literals convert when representable, explicit casts check range, and arithmetic follows D90 promotion/signedness rules.
- `float`, `double`, and `char` follow D238 and D241, and strings D239 and D240.
- Still open: `never` surface syntax.

**Platform, backend, and compiler (D4, D11–D13, D24, D31, D41, D51, D62, D75, D83).**

- Linux x86-64 first; all generated functions follow the System V AMD64 ABI.
- Backend emits Intel-syntax assembly for GNU `as`; `cc` (gcc or clang) links libc and startup files.
- AOT only initially; backend reusable for future JIT/hot reload.
- Compiler: typed HIR → SSA mid-level IR → machine IR, with constant folding, copy propagation, DCE, and simple inlining first. GC reference classification and safepoint metadata are designed before GC activation.
- C# codebase: layered solution (`Compiler.Core`, `Compiler.Cli`, runtime sources, stdlib sources, test projects). Early native output includes DWARF line/source information.
- Still open: further optimization priorities, runtime startup details, pass list, machine-IR/instruction-selection split, exact repo layout.

**Concurrency, safety, and runtime (D14–D16, D18, D22, D45, D46, D50, D59, D68–D72, D75, D76, D82, D131–D137, D152–D177, D181–D188).**

- OS threads plus `async`/`await`; async functions start eagerly and run synchronously until the first incomplete `await`, then return `Task`/`Task<T>`; continuations run on a work-stealing thread pool; Linux I/O uses epoll. No `async void`, no captured synchronization context.
- Safe code is data-race-free via `Local`/`Sendable` derivation, deep immutability, and trusted synchronized wrappers. Mutable graphs have no exclusive transfer in v1; `unsafe` may implement trusted wrappers.
- Every task is group-owned and awaited by its group on scope exit. Cancellation is cooperative and explicit; ordinary `Err` values do not cancel siblings. No detached safe tasks.
- Declared blocking FFI/OS work uses runtime transitions and scheduler offload. No language-level unwinding crosses FFI.
- Bootstrap runtime is minimal C/assembly linked dynamically against libc; components migrate later.
- Still open: state-machine layout, runtime/stdlib boundary, scheduler tuning, and marshaling API.

**Code organization, packaging, and standard library (D20, D25, D30, D49, D52–D53, D57–D58, D65, D77, D78, D81, D84).**

- Namespaces, project/workspace files, package manager, dependency resolution, and versioning in v1. Manifests are JSONC; lockfiles are strict JSON.
- One integrated CLI (`ava`) handles project creation, build, run, test, bench, add/remove dependencies, restore, and clean. Tests use subprocess isolation by default.
- Package IDs are canonical Git URLs plus optional package subpaths. SemVer resolution is deterministic, permits one version per package ID, and locks exact tag/commit/tree content; offline builds require verified cached content.
- Standard library is bundled with the toolchain as ordinary packages automatically available to projects. A small core prelude is auto-imported; other namespaces require `using`. `internal` means visible only within the same package. Stdlib version tracks the toolchain.
- v1 standard library is a lean systems/games core; no GUI, audio, graphics, HTTP framework, or database layer.
- Still open: exact CLI flags, manifest/lockfile schemas, workspace/package directory layout, physical cache layout, and stdlib package list.

**Process (D26, D29, D85).**

- First working milestone is a thin native vertical slice with test and benchmark harnesses, before GC, generics, or async.
- The full v1 scope is retained, but implementation is staged so each semantic layer receives conformance and safety tests before dependent features are added.
- C# compiler is designed so it can later be rewritten in the new language after stabilization.

### 3.2 Cross-cutting semantic rules (D68–D90)

**Capabilities, sharing, and immutability (D68, D69, D131–D137, D152).**

- `Local` is the default capability for mutable object graphs. A `Local` value cannot be captured by a spawned task or safe thread wrapper, sent through a channel, returned as a task result across threads, or stored in a `Sendable` closure.
- `Sendable` is derived recursively for primitives, enums, strings, tuples, and value types whose fields are all `Sendable`. Copying such a value across a task boundary cannot share mutable state.
- Deeply immutable class graphs and trusted synchronized objects are `Sendable`. Task handles, channels, locks, and atomic types are standard-library trusted synchronized types.
- Mutable arrays and slices remain `Local` unless enclosed in a deeply immutable or synchronized wrapper. Function values are `Sendable` only when their captured environment is `Sendable`; a by-reference mutable capture normally prevents this.
- v1 has no exclusive transfer of a mutable object graph. Retaining an alias and sending the same graph to another task is rejected rather than interpreted as a move.
- Task APIs and generic code that cross a thread boundary require `ISendable` (D180). This is a compiler-derived predicate, not a user-implemented marker interface.
- Async arguments and an async receiver must be `Sendable` whenever they can be observed after suspension, unless the call is awaited at once (D152). Private mutable locals wholly confined to one serialized async state machine may remain `Local`; they become subject to boundary checks if passed to children or otherwise shared.
- Type-level `readonly` recursively requires immutable fields and base types. A `readonly` field or local only prevents reassignment of that field or local; it does not freeze the referenced graph.
- Safe statics must be compile-time constants, readonly value-safe `Sendable` values, deeply immutable objects, or trusted synchronized objects. Interior mutation is exposed only through synchronized/atomic wrappers whose implementations may use `unsafe`.
- A constructor may not leak `this` or make a virtual/abstract call while doing so could expose unassigned non-nullable state or an incompletely established deeply immutable graph. Direct field reads participate in definite-assignment analysis.

**Generics, optionality, and equality requirements (D70, D73, D74).**

- All `T` support passing, returning, assignment from the same `T`, and storage in generic fields/containers. Generic `==` and hashing require `IEquatable`; task-boundary operations require `ISendable`; interface operations require the corresponding interface constraint.
- `T?` is a reference-nullability annotation, not an alternative spelling for `Option<T>`. It is legal only where `T` is known to be a reference type. There is no unconstrained-generic `default(T)` in v1.
- Applying `?` to `Result<T, E>` in a function returning `Result<U, E>` returns that `Err` unchanged on failure and unwraps `T` on success. `Option<T>?` behaves analogously for `Option<U>`. Success types may differ; failure types may not.
- Shared reference-type generic code receives only the minimal descriptors needed for permitted casts/patterns, interface dispatch, array operations, equality, and GC layout. These descriptors do not imply a public reflection API.
- Generic static storage is distinct for every closed instantiation, including reference-type instantiations whose executable code is shared.
- A constrained generic interface call on a value receiver is direct and unboxed. Explicitly converting a value to an interface creates a GC-managed box.
- Null-state narrowing follows stable locals that have not been assigned since the check and are not mutably captured, plus readonly fields after construction. Mutable fields, mutable captures, and arbitrary properties are not narrowed across uses.
- Zero-filled length-only array creation is available only when zero is a valid value of the element type. In particular, a non-nullable reference or a struct containing one has no implicit zero value. Other arrays require an initial value copied to every element or a per-index initializer; reference elements must not accidentally alias unless the same initial reference is explicitly requested.

**Tasks, cancellation, and cleanup (D71, D72, D76, D142, D143, D152–D177, D181–D188).**

- The runtime creates a root task group for `Main`. Direct async calls and explicit group spawns create children of the current group; task-group context follows async execution but is not a synchronization context and never implies thread affinity.
- Leaving a group waits for all descendants, even if their task handles were ignored. Safe v1 has no detached tasks, fire-and-forget API, or general blocking `Task.Wait`; asynchronous entry points provide the synchronous/runtime bridge. Raw OS-thread creation is `unsafe`; any safe thread wrapper must be scoped and enforce the same `Sendable` rules.
- Normal task completion contains the declared return value. `Result<T, E>.Err` is a normal return value and has no implicit effect on siblings or group cancellation.
- Cooperative cancellation completes a task as canceled at a defined cancellation/await point. Awaiting a canceled child initiates cancellation of the awaiting task rather than manufacturing a `T`; code that must observe the outcome explicitly uses a task-outcome API returning completed-or-canceled.
- Explicit group cancellation cancels remaining siblings. Panic is not a task failure: it aborts the entire process immediately.
- `using` cleanup runs on every normal or cooperative nonlocal exit, including early returns, `?`, loop exits, and cancellation. Async state machines retain cleanup state across suspension and run it before canceled completion. Nested resources are cleaned in reverse lexical/acquisition order.
- Panic documentation must distinguish OS-reclaimed process resources from external effects. Aborting does not delete temporary files, roll back remote transactions, stop child processes, or otherwise guarantee external cleanup.
- Safe v1 entry points additionally allow `Task`, `Task<int>`, and `Task<Result<(), E>>`. The runtime awaits the root task; cancellation follows the same nonzero-exit diagnostic path, and `Err` uses the D64 formatting rule.
- Blocking FFI/OS calls carry a built-in blocking annotation. The runtime performs the GC/thread-state transition and scheduler offload; an unannotated call is treated as nonblocking and must not block indefinitely.

**GC, backend, and diagnostics (D75, D82–D84).**

- The initial collector is precise, generational, compacting, and stop-the-world. Generational barriers and compaction are required; concurrent marking/sweeping is an implementation option, not a v1 semantic requirement.
- Before GC is enabled, the IR must distinguish managed base references, managed interior references, and non-GC raw pointers. Every safepoint needs enough stack/register metadata to update live managed references. Optimizations must preserve this classification and required write barriers.
- Managed slices/interior references retain a trackable base-plus-offset relationship. Only a lexically pinned object may be exposed as an unmanaged interior/raw pointer.
- Safepoints cover allocation, blocking/runtime transitions, and loop/backedge polling as required for suspension. Blocking FFI transitions permit other managed threads to collect while the foreign call is active. Foreign threads entering Ava must register with the runtime before executing managed code and unregister only after leaving all Ava frames.
- Runtime benchmarks cover allocation throughput, collection pause distribution, compaction, pinning, and async/task workloads. Compiler/backend benchmarks cover indexing and arithmetic checks, generic specialization/code size, optimization time, and total build time. D270–D272 set the budgets; Ava makes no hard-real-time guarantee.
- DWARF source files, line tables, and function locations are part of the initial native debugging path. Optimizations must not silently invalidate the emitted mapping.
- No language-level unwinding crosses FFI in either direction. A panic in an Ava callback aborts rather than unwinding through foreign frames; foreign code must arrange its own error boundary before entering Ava.
- The default test runner isolates each test in a subprocess, reports panic/abort diagnostics as test failures, and continues unrelated tests. An explicitly selected batched mode may be added later without changing the default safety behavior.

**Packages and visibility (D77, D78, D81).**

- Canonical Git URLs lowercase the scheme/host, normalize default ports and SCP-like syntax, and remove equivalent trailing separators/terminal `.git`. Repository and package paths remain case-sensitive. Package subpaths are normalized relative paths without `..`.
- A redirect or mirror may supply content but does not silently change package identity. The lockfile's canonical ID, resolved commit, and verified Git tree hash are authoritative; a tag is resolution metadata after locking.
- A repository root package uses the canonical URL alone; additional packages append their repository-relative path. This permits monorepos without conflating their packages.
- Given the same dependency requirements and repository state, resolution selects the same highest SemVer-compatible version. Prereleases are excluded unless a requirement explicitly opts in; caret/range compatibility follows the leftmost nonzero SemVer component, including for `0.x` versions.
- v1 does not load two versions of one package ID. The resolver reports incompatible ranges instead of silently duplicating types. A fully qualified type's identity includes its package ID and resolved version.
- Offline restore/build uses the lockfile and only cache entries whose commit/tree content verifies successfully. It never performs network resolution or silently selects a different version; missing content is an error.
- One project produces one package in v1. `internal` declarations are visible inside that package, including its source projects only when they are explicitly compiled into that same package, and are not implicitly visible to workspace siblings.

**Remaining scalar and collection edge rules (D79, D80, D86–D90).**

- `()` is both the unit value and its type. `Never` is a bottom type with no values; panic, non-breaking infinite loops, and other definitely diverging expressions have type `Never` and may appear where any result type is expected.
- `panic()` requires no arguments in the current surface, emits a best-effort diagnostic, and aborts without running cleanup. Definite-divergence analysis follows evaluation order and does not treat a short-circuited right operand as evaluated.
- Safe signed/unsigned arithmetic follows D63. Integer `/` with a zero divisor produces `0` without a panic; `%` with a zero divisor and signed `MIN / -1` panic. A shift count that is negative or at least the operand width panics; explicit masking/wrapping helpers express intentional machine-style behavior.
- Integer literals accept case-insensitive `U`, `L`, `UL`, and `LU` suffixes. Implicit conversions follow D88/D90 widening; direct `int` literals may also convert when their values fit. Every explicit numeric cast canonicalizes the source and checks the destination range before storing it.
- Binary promotion sends small operands to `int`, signed/`uint` mixtures to `long`, and compatible operations involving `ulong` to `ulong`. Signed relational operators and `idiv` are used for signed operands; unsigned operators, `div`, and carry-based overflow checks are used for unsigned operands.
- Checked numeric conversions panic when the source is outside the destination range; NaN and infinities are invalid checked float-to-integer conversions. Explicit truncating, saturating, and wrapping helpers have named, documented behavior.
- Allocation failure follows the panic/abort path with a best-effort diagnostic. Stack overflow is an unrecoverable process abort; no cleanup or recovery is promised.
- Floating-point `==` is IEEE-style (`NaN` is unequal to itself, signed zeroes compare equal). Hashing canonicalizes signed zeroes and NaNs so equal values always hash equally and hashing remains deterministic.
- Arrays and interface values compare by managed reference identity, including boxes. Slices and function values do not receive automatic equality or structural hashing. Nullable values, `Option`, and `Result` compare structurally only when all contained values satisfy `IEquatable`.
- Struct/tuple hashing visits the same fields as structural equality. Documentation must warn that mutating a value while it is used as a hash key invalidates lookup invariants.

### 3.3 Consequences to work through

- **D2 + D4 + D19 + D62:** A custom backend targeting SysV for all functions simplifies interop and debugging, but internal calling-convention optimization is deferred. Benchmarks must show whether a custom internal ABI is later worthwhile.
- **D2 + D6 + D7 + D19 + D48 + D60 + D61:** Moving GC, handles/pinning, and explicit arenas serve different needs. Game-style lifetimes use `unsafe` arenas/raw memory; safe code uses managed references and bounds-checked values.
- **D5 + D18 + D22 + D23 + D45 + D68–D69:** C#-style mutable references make race freedom harder than in an ownership language. `Local`/`Sendable`, deep readonly, and trusted wrappers are the main complexity hotspot; capability rules need exhaustive positive/negative conformance tests.
- **D8 + D17 + D35 + D42 + D55 + D70 + D73:** Invariant function types, hybrid generics, built-in requirements, and same-failure `?` keep user syntax controlled but require descriptors and explicit adapters in some cases.
- **D13 + D14 + D50 + D59:** AOT, eager async start, and a work-stealing scheduler require state-machine lowering and GC-aware task objects; absence of synchronization context makes thread affinity explicit.
- **D20 + D30 + D49 + D53 + D58 + D65 + D66:** Git-based packages, SemVer ranges, JSONC manifests, bundled stdlib packages, and one integrated `ava` CLI form a coherent v1 toolchain, but require a deterministic resolver, lockfile schema, and git fetch/cache layer.
- **D28 + D47 + D71 + D72:** Abort-on-panic and no destructors/finalizers mean every resource must be released by normal or cooperative-cancellation control flow; `using` is the only guaranteed cleanup construct and cannot run on abort.
- **D34 + D43 + D74:** Constructor overloading needs minimal overload-resolution rules even though method overloading is deferred, and initialization analysis must prevent observation of invalid non-nullable state.
- **D39 + D45 + D68:** Closures capturing mutable locals normally remain `Local`; capture classification needs tests through spawn, async suspension, channels, and returned function values.
- **D44 + D63 + D79 + D87:** Bounds and overflow checks plus optimizer check elimination are required for both safety and speed; division lowering must bypass hardware division for a zero divisor. Benchmarks must cover indexing- and arithmetic-heavy loops.
- **D54 + D80:** Field-wise default struct equality and hashing on mutable structs require the documented mutable-key guidance and float/hash conformance tests.
- **D56:** Built-in-only attributes keep the runtime lean, but FFI/layout/test attributes must be designed with the compiler and tooling.
- **D64 + D65:** The error-formatting interface used by `Main` should live in the auto-imported prelude or another clearly defined core namespace.

## 4. Major tensions to resolve

1. **Ease of use vs. explicit control.** Low-level features must be purposeful and narrow.
2. **GC convenience vs. predictable latency.** Hot paths need arenas, value types, and explicit control even with a low-pause GC.
3. **Fast execution vs. fast compilation.** Optimization and specialization trade compile time and code size for runtime speed.
4. **Shared generic code vs. optimization.** Shared reference-type instantiations need runtime support or type information to optimize well.
5. **Data-race freedom vs. C#-style references.** The compiler must prevent unsynchronized sharing without becoming an ownership language.
6. **Git-based packaging vs. reproducibility and trust.** Mutable tags and git availability must be neutralized by lockfiles and hashes.
7. **Feature scope vs. delivery.** A custom backend, moving GC, async concurrency, package manager, and standard library are a large v1. Scope must be staged.

## 5. Next design stage (topics, not yet framed as decisions)

The high-level shape and cross-cutting semantics are settled. The following need focused specifications; each will be proposed to the owner in small batches before its dependent implementation stage.

| ID | Topic | Key questions to settle |
|----|-------|-------------------------|
| Q60 | Compiler internals | Exact pass list and ordering; capability/definite-assignment analysis boundaries; split between machine IR, instruction selection, and register allocation; optimization priorities; repo/directory layout. |
| Q61 | Concrete type/declaration specification | Panic/cancellation message and exit behavior; exhaustive capability and initialization examples. |
| Q62 | Runtime and concurrency specification | Async state-machine shape; runtime/stdlib boundary; execution-context/marshaling API; GC scheduling. |
| Q63 | Tooling specification | Exact `ava` CLI flags; project/workspace manifest and lockfile schemas; import/namespace mapping; canonical URL/range grammar; physical git cache layout and verification diagnostics; stdlib package list; subprocess test protocol. |
| Q65 | Library types | What `await`, `?`, and `using` require of a type; building without the standard library (D179). |

## 6. Compiler shape (D41/D51 accepted; details open)

```text
source files → lexer → parser → AST
                                   │
                                   ▼
                     name resolution + type checking
                                   │
                                   ▼
                               typed HIR
                                   │
                                   ▼
                         SSA mid-level IR  ◄── target-independent optimization
                                   │            (constant folding, copy propagation,
                                   │             DCE, simple inlining first)
                                   ▼
                              machine IR
                                   │
                                   ▼
                instruction selection/register allocation
                                   │
                                   ▼
       Intel assembly  ──►  GNU as  ──►  cc (link libc/startup)  ──►  executable
                                                                        │
                                                                        ▼
                                                             language runtime
                                                        (startup, GC, panics,
                                                         concurrency, etc.)
```

D41 fixes the three-level IR strategy. D51 fixes the layered C# solution structure. D75 requires the IR reference classifications and safepoint metadata needed by the moving GC, and D83 selects early DWARF line/source output. Still open (Q60): exact machine-IR/instruction-selection split, further optimization priorities, and pass boundaries.

## 7. Accepted working sequence (D85)

The sequence stages implementation and validation without reducing the approved v1 feature set.

1. Specify Q60–Q65 in focused batches, starting with concrete capability, initialization, task, and generic-requirement examples. Convert D1–D261 into normative language, runtime, and tooling specifications.
2. Build the D26 native vertical slice: primitive types, functions, control flow, structs, tiny `Main` → x86-64 assembly → native executable, with end-to-end tests, benchmarks, and early DWARF line tables.
3. Complete core name resolution, type checking, definite assignment, diagnostics, arrays/slices, and minimal classes. Specify IR managed-reference classifications and safepoint layouts before enabling GC.
4. Add the initial precise stop-the-world collector, closure/class allocation, GC conformance tests, and allocation/pause benchmarks. Then add generics, interfaces, descriptors, specialization/sharing, and equality/hashing.
5. Add the remaining approved syntax and runtime features, including properties, constructors, patterns, and cleanup lowering, with normal/early-exit tests.
6. Implement `Local`/`Sendable` verification and its conformance suite before exposing concurrency. Then add async state machines, root/task groups, cancellation, scheduler/reactor, blocking offload, and cleanup/cancellation stress tests.
7. Complete package identity/resolution, verified caching/offline behavior, the integrated CLI, subprocess-isolated testing, and the approved standard-library surface.
8. Expand optimization and platform support against correctness, safety, runtime, code-size, and compile-time benchmarks. Stabilize the specification and public release criteria before self-hosting work.

## 8. Decision log

| ID | Decision | Status |
|----|----------|--------|
| D1–D261 | See Section 3 | Accepted 2026-12-28 |
| Q60 | Compiler internals | Open |
| Q61 | Remaining type/declaration details | Open |
| Q62 | Runtime and concurrency details | Open |
| Q63 | Tooling details | Open |
| Q65 | Library types | Open |
| Q64 | Repository layout and first public release | Settled by D66–D67, D265, and D270–D276 |
