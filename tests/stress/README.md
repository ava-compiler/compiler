# Stress tests

These programs work the garbage collector and the scheduler of tasks as hard as they can, and check their own results. Each gets a seed and an amount of work, and exits with 42 if all is well.

| Program | What it does |
|---|---|
| `heap.ava` | Changes graphs of objects of all kinds, next to arrays of numbers that say what must be in them |
| `tasks.ava` | Channels, locks, groups, delays, and blocking calls, with tasks that are canceled anywhere |
| `cancellation.ava` | Cancels a task just when it gets something that it must dispose of |
| `descriptors.ava` | Sends bytes through sockets that two tasks at a time wait for |
| `pinning.ava` | Always has some large array that the collector must not move |

```sh
dotnet run --project tests/Compiler.Tests stress 0 60          # For 60 seconds, starting with seed 0.
dotnet run --project tests/Compiler.Tests stress 0 60 heap     # Only one program.
```

The seed also chooses the number of threads, the size of the nursery and the heap, and whether to collect at every opportunity. Half of the runs use a copy of the library `tasks` with random pauses around locks and changes of state. That gives other threads time for what they otherwise get to do only once in millions of runs. A failure may need several runs with the same seed to show up again.

The normal tests include a short run of each program.
