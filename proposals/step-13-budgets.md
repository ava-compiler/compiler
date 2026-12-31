# Proposal: Budgets (step 13, part 6)

All recommendations were approved on 2026-12-31 and are recorded in `DESIGN.md` as D270–D272.

Limits for speed, size, and pauses, so that a change that makes Ava much worse fails a check instead of going unnoticed.

## Measurements

From 2026-12-31, on an Intel Core Ultra 5 125H, with a Release build of the compiler. Programs ran 7 times on all cores and 7 times on only the fast ones. The two numbers are the best run of each. "Longest pause" is the longest one of a run, again from the best run.

| Program | Time | Longest pause | Most memory | Largest old generation |
|---|---|---|---|---|
| Allocation | 775 / 873 ms | under 0.01 ms | 10 MB | none |
| BinaryTrees | 476 / 486 ms | 134 / 136 ms | 145 MB | 134 MiB |
| Collections | 1287 / 1258 ms | 2.2 / 2.4 ms | 91 MB | 86 MiB |
| Compaction | 3388 / 3506 ms | 177 / 186 ms | 245 MB | 226 MiB |
| Tasks | 517 / 515 ms | 34 / 32 ms | 51 MB | 38 MiB |
| Threads | 913 / 751 ms | 10.6 / 8.1 ms | 99 MB | 32 MiB |

| Compiler | |
|---|---|
| Compiling the suite, benchmarks, and examples, without `as` and `cc` | 906 ms |
| `ava build` of `Return42.ava` | 708 ms |
| `ava build` of `Collections.ava` | 1.15 s |
| Machine code of all these programs | 115 KB |
| The program `Return42`, as a file | 55 KB |

What follows from this:

- **The best of several runs is mostly steady, one run is not.** Between the two series, the best times differ by up to 13%, and those of Threads by 22%. Single runs took up to 2.6 times as long as the best one.
- **Long pauses come with much live data.** With many small objects, the longest pause is about 1 ms for each MiB in the old generation. With 1 GiB, it would probably be around a second, which was not measured. Large arrays of numbers cost far less, as Collections shows.

## Questions for you

### 1. Where are the limits checked?

**Recommended:** In two places.

- **Size of the machine code: in the normal tests.** The same compiler always makes the same code, so this never fails by chance.
- **Time, pauses, and memory: with a new command,** `benchmarks/check.sh`. It takes the best of 5 runs and fails if a limit is exceeded. It runs before each release and after changes to the optimizer or the collector, in about a minute.

**Alternative:** Everything in the normal tests. Nobody can forget it then, but the tests run many programs at once, so times would often fail for no reason.

### 2. How strict are the limits?

**Recommended:** About 1.5 times today's best for times and pauses, 1.25 times for memory, and 1.1 times for size. The limits for time and pauses hold for a computer like the one above.

| Program | Time | Longest pause | Memory |
|---|---|---|---|
| Allocation | 1.3 s | 1 ms | 20 MB |
| BinaryTrees | 750 ms | 200 ms | 180 MB |
| Collections | 1.9 s | 4 ms | 115 MB |
| Compaction | 5.2 s | 280 ms | 305 MB |
| Tasks | 800 ms | 50 ms | 65 MB |
| Threads | 1.3 s | 16 ms | 125 MB |

| Compiler | |
|---|---|
| All programs, without `as` and `cc` | 1.4 s |
| `ava build` of `Return42.ava` | 1.1 s |
| `ava build` of `Collections.ava` | 1.7 s |
| Machine code of all programs | 127 KB |
| `Return42` as a file | 61 KB |

These find large mistakes. Small slowdowns are still found by comparing with a saved version, as `ava bench` and `benchmarks/compiler` already do.

**Alternative:** 1.2 times for times too. That finds more, but Threads alone varied by 22%, so it would also fail without a reason.

### 3. Are the long pauses good enough for v1?

**Recommended:** Yes, and `LANGUAGE.md` says so: pauses grow with the amount of live data, by about 1 ms for each MiB of small objects. D75 chose a collector that stops the program, and Ava promises no fixed times. Programs that need short pauses can use arenas and structs. Shorter pauses would be the first goal after v1.

**Alternative:** Shorten them before v1 by letting several threads collect at once. That would help most with large heaps, but it changes the most delicate part of the runtime shortly before the release, and the stress tests would have to be repeated and extended.
