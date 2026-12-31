# Ava

Ava is a compiled, garbage-collected language with a syntax like that of C#. It has no null surprises, no data races between threads in safe code, and no exceptions. Programs are small executables that need only the C library to run.

```csharp
using Ava.Collections;
using Ava.IO;

class Program
{
    static Option<int> FindFirst(List<int> numbers, (int) -> bool isWanted)
    {
        foreach (var number in numbers)
        {
            if (isWanted(number)) { return Some(number); }
        }
        return None;
    }

    static int Main()
    {
        var numbers = new List<int>();
        numbers.Add(7);
        numbers.Add(42);
        if (FindFirst(numbers, x => x > 10) is Some(var found))
        {
            Console.WriteLine("Found " + found);
        }
        return 0;
    }
}
```

**This is a preview.** Later versions can change the language and the library so that programs have to be adapted.

## Install

Ava runs on Linux with an x86-64 processor and glibc 2.34 or newer. It makes programs with `as` and `cc`, which come with the package `gcc` on most systems. Packages also need `git`.

Download `ava-0.1.0-linux-x64.tar.gz` and its `.sha256` file from the releases of this repository, and put `ava` in a folder of your `PATH`:

```sh
sha256sum --check ava-0.1.0-linux-x64.tar.gz.sha256
tar -xzf ava-0.1.0-linux-x64.tar.gz
mkdir -p ~/.local/bin
cp ava-0.1.0-linux-x64/ava ~/.local/bin/
ava version
```

`ava` keeps its library and downloaded packages in `~/.ava`. To remove Ava, delete that folder and the file `ava`.

## First steps

```sh
ava new game
cd game
ava run
ava test
```

| Command | What it does |
|---|---|
| `ava new <name>` | Creates a project in a new folder. `--library` makes it a library. |
| `ava build` | Builds the program in `build`, or checks a library for errors |
| `ava run` | Builds the program and runs it. Arguments for the program come after `--`. |
| `ava test [<text>]` | Runs the functions with `[Test]`, or those with this text in their names |
| `ava bench [<text>]` | Measures the functions with `[Bench]`. `--save` keeps the program to compare later ones with. |
| `ava add <address>` | Installs a package from a Git repository and adds it to the project. `ava remove` removes it. |
| `ava restore` | Downloads the project's packages. `--update` chooses their newest versions. |
| `ava clean` | Deletes what was built |
| `ava version` | Prints the version |

`ava help` lists the options. Single files need no project: `ava run hello.ava`.

- [`LANGUAGE.md`](LANGUAGE.md) describes the language, the library, projects, tests, packages, and debugging.
- [`examples/`](examples) has small programs.
- [`DESIGN.md`](DESIGN.md) records why the language is the way it is.
- [`CONTRIBUTING.md`](CONTRIBUTING.md) says how to build and test Ava itself.

## Known limits

- Only Linux on x86-64.
- When much memory is in use, a garbage collection can pause the program for long: about 1 ms for each MiB of small objects. [Garbage collection](LANGUAGE.md#garbage-collection) says what helps.
- Things that other languages have are missing, such as text with values in it, constants, and default arguments. [Not available yet](LANGUAGE.md#not-available-yet) lists them.
- In GDB, changing a variable has no effect on the program.

## Settings of programs

Every program made with Ava reads these environment variables. `AVA_THREADS` sets the number of threads that run tasks, which is otherwise the number of processor cores.

| Variable | Meaning |
|---|---|
| `AVA_GC_HEAP_LIMIT` | Largest old generation, in MiB. The default is the machine's memory. |
| `AVA_GC_NURSERY` | Nursery size, in MiB. The default is 8 for each thread, up to 64. |
| `AVA_GC_STATS=1` | Prints collection counts, pause times, and the most memory used at exit. |
| `AVA_GC_STRESS=1` | Collects at every opportunity, to find bugs in the compiler or in C code. |

## License

Ava has the [Apache License 2.0](LICENSE).
