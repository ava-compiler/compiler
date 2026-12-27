# Proposal: threads and async (step 10)

Approved on 2026-12-27 as recommended, and recorded in `DESIGN.md` as D152–D162. Parts 1 and 2 (`async`, threads, mutexes, channels, and atomics) are built; see `LANGUAGE.md`. Waiting for files and sockets does not exist yet. "Already decided" refers to `DESIGN.md`.

## At a glance

```csharp
class Program
{
    static async Task<int> Fetch(int id)
    {
        await Task.Delay(100);
        return id * 10;
    }

    static async Task<int> Main()
    {
        var first = Fetch(1);          // Starts at once.
        var second = Fetch(2);         // Runs at the same time.
        return await first + await second + 12;
    }
}
```

Already decided:

- Async functions return `Task` or `Task<T>`, start at once on the caller's thread, and continue on a pool of threads (D50, D59).
- Every task belongs to a group, and a group waits for all its tasks. No task can be forgotten (D72).
- Cancellation is cooperative and runs `using` cleanup. A panic ends the program (D46, D71).
- Only sendable values may be shared by tasks (D68).

## Questions for you

### 1. May an async call take values that are not sendable?

Under the strict rule in DESIGN, an async method of an ordinary class could not be called at all, because `this` can change. That rules out most C#-like code.

**Recommended:** allow it if the call is awaited at once. The caller is then paused until the call ends, so only one of them runs at a time.

```csharp
await connection.Read(buffer);        // Fine: the caller waits.
var task = connection.Read(buffer);   // Error: 'connection' is not sendable.
```

**Alternative:** always require sendable values. This is simpler to check, but objects that can change could hardly be used with async code.

### 2. How are groups written?

**Recommended:** a function that takes a lambda. `Run` starts work on another thread, and the `await` ends when all of it is done.

```csharp
var total = await TaskGroup.Open(async group =>
{
    var left = group.Run(() => Sum(0, 500));
    var right = group.Run(() => Sum(500, 1000));
    return await left + await right;
});
```

**Alternative:** a new statement, `group g { ... }`. It is shorter, but adds syntax for something a library can do.

### 3. How are changing values shared?

**Recommended:** a `Mutex<T>` that owns its value. The value can only be reached inside `With`, so forgetting to lock is impossible.

```csharp
var scores = new Mutex<Scores>(() => new Scores());
scores.With(s => s.Add("ada", 3));
var best = scores.With(s => s.Best());
```

Both lambdas must be `sendable`, and so must the result. I tested the same function signature on today's compiler: returning the value, storing it in a variable or an object, and passing it into a second lock were all rejected. The lambda cannot use `await`, and locking the same mutex again inside it panics.

**Alternative:** C#'s `lock (x) { ... }`. It is familiar, but the compiler cannot tell which data a lock protects, so it could not guarantee freedom from data races.

### 4. How do tasks pass values along?

**Recommended:** `Channel<T>` with a fixed capacity, so a fast sender waits for a slow receiver.

```csharp
var jobs = new Channel<int>(16);
await jobs.Send(7);                    // false if the channel is closed
var next = await jobs.Receive();       // Option<int>: None once it is closed and empty
jobs.Close();
```

**Alternative:** also allow channels without a limit. They never make the sender wait, but can use up all memory.

### 5. How is work canceled?

**Recommended:** cancel the group, with nothing to pass around. Each `await` in its tasks is a point where they can stop. Long calculations call `Task.CheckCanceled()` to add such points.

```csharp
group.Cancel();
var result = await task.Outcome();                       // Option<T>: None if it was canceled
var quick = await Task.Timeout(500, () => Fetch(1));     // Option<int>: None if it took too long
```

**Alternative:** C#'s `CancellationToken` parameters. They show in each signature what can be canceled, but must be passed through every call, and forgetting one breaks cancellation silently.

### 6. Should `IError` become `readonly`?

A task's result must be sendable, and `IError` values are not (D134). A task could therefore not return `Result<T, IError>`.

**Recommended:** make it a `readonly interface`. Error classes then have to be `readonly class`, which suits them, since errors rarely change. This changes D134 and breaks existing error classes that are not readonly.

**Alternative:** keep it, and have tasks return only specific readonly error types.

## Smaller choices

| Choice | Proposal |
|---|---|
| Task results | Must be sendable, unless the call is awaited at once |
| A task that nobody uses, as in `Fetch(1);` | Error, because a forgotten `await` is a common bug |
| Atomic numbers | `AtomicInt` and `AtomicLong` with `Load`, `Store`, `Add`, and `CompareExchange`. `Add` panics on overflow like other arithmetic. |
| Lambdas | `async x => ...` is allowed |
| `await` in a `fixed` block or a function that C calls | Error |
| Cleanup that has to wait (`await using`) | Not now. `Dispose()` stays synchronous. |
| `[Blocking]` C calls | Another thread takes over the pool's work while one is blocked |
| Threads in the pool | One per processor core, changed with `AVA_THREADS` |
| `Main` | Also `async Task`, `async Task<int>`, and `async Task<Result<(), E>>` (decided) |
| Raw threads | None for now |

## Order of work

I suggested threads first and `async` second. I now recommend the reverse: a task can only be waited for with `await`, so threads cannot be used without it.

1. **`async` on one thread:** pausing and resuming functions, `Task`, `Task.Delay`, groups, cancellation, cleanup across `await`, and async `Main`. Errors here can be reproduced exactly.
2. **Many threads:** the pool, `group.Run`, `Mutex`, `Channel`, and atomics. This is the first real test of the garbage collector and of step 9 with several threads.
3. **Waiting for the system:** files and sockets through epoll, and `[Blocking]` calls. The public network API follows in step 11.

Each part ends with something that works and can be reviewed.

## Main risks

- **Generic code could get around question 1.** A generic function can receive an async lambda and not know that calling it starts a task. An async lambda that uses values that are not sendable must therefore only be accepted where the parameter is declared to return a task. This needs its own set of programs that must be rejected.
- **Timing bugs** may not show up in ordinary tests. Part 2 needs long stress runs with random delays and with collections at every opportunity.
- **Deadlocks remain possible,** as with two mutexes locked in opposite orders. Ava prevents data races, not deadlocks.
- **Paused functions keep their variables in heap objects,** which costs memory and time. A benchmark for this belongs in part 1.
