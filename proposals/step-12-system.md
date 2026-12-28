# Proposal: arguments, environment, time, and directories (step 12, part 1)

All recommendations and smaller choices were approved on 2026-12-28 and are recorded in `DESIGN.md` as D254–D259.

## At a glance

```csharp
using Ava.IO;
using Ava.Time;

class Program
{
    static Result<(), FileError> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteError("usage: list <directory>");
            return Ok(());
        }
        var watch = new Stopwatch();
        foreach (var entry in Directory.List(args[0])?)
        {
            if (entry.Kind == EntryKind.File)
            {
                Console.WriteLine(Path.Join(args[0], entry.Name));
            }
        }
        Console.WriteLine("Listed at " + DateTime.Now() + " in " + watch.Milliseconds + " ms");
        return Ok(());
    }
}
```

## Questions for you

### 1. How does a program get its arguments?

**Recommended:** `Main` can have the parameter `string[] args`, as in C#. It holds only the arguments, without the program's name. `Main()` without a parameter still works.

**Alternative:** `Environment.Arguments`, which any code can read. `Main` then stays as it is, but functions can depend on arguments without showing it.

For `ava run`, the arguments come after `--`: `ava run -- notes.txt`.

### 2. How is a length of time written?

**Recommended:** plain numbers whose names say the unit, as with `Task.Delay(100)` today: `watch.Milliseconds` and `watch.Nanoseconds`, both `long`.

**Alternative:** a type `Duration`, which cannot be mixed up with other numbers. Without user-defined operators, `a + b` would have to be `a.Add(b)`. It fits better once the language has them.

### 3. What does `Directory.Delete` do if the directory is not empty?

**Recommended:** it is an error. `Directory.DeleteAll(path)` deletes everything in it as well, so that this cannot happen by accident. It deletes links themselves and never what they point to.

**Alternative:** only `Delete` for now, without a way to delete everything.

### 4. In which order does `Directory.List` return the entries?

**Recommended:** sorted by name. Linux has no fixed order, so programs would behave differently on another computer. Sorting costs little compared to reading the directory.

**Alternative:** the order of the system, which is a little faster.

## Smaller choices

| Choice | Proposal |
|---|---|
| Arguments that are not valid UTF-8 | The program prints which one it is and exits with 1, before `Main` runs |
| Environment variables | `Environment.Get("HOME")` in `Ava.IO`, which returns an `Option<string>`. It is also `None` for text that is not valid UTF-8. |
| Changing environment variables | Not possible, because C code in other threads may be reading them |
| Measuring time | `new Stopwatch()` in `Ava.Time`, which starts at once. Changing the computer's clock does not affect it. |
| Date and time | `DateTime.Now()` in `Ava.Time`, always in UTC, with `Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, and `Millisecond`. Its text is `2026-12-28T14:03:07.250Z`. |
| Storing a date | `date.UnixMilliseconds` and `DateTime.FromUnixMilliseconds(n)` |
| Local time zones | Later. They need the system's time zone files. |
| Entries of a directory | `Name` and `Kind`, which is `File`, `Directory`, `Link`, or `Other` |
| More functions | `Directory.Create(path)`, which also creates missing directories above it, and `Directory.Exists(path)`. `File.Move(from, to)` and `File.Copy(from, to)`. |
| `File.Move` and `File.Copy` if the target exists | An error of the kind `AlreadyExists` |
| Async forms | For all functions of `Directory` and the new ones of `File`, as decided in D245 |
| Paths | `Path.Join(a, b)`, `Path.Name(p)`, `Path.Extension(p)`, and `Path.Parent(p)`. They only work with the text. |
| Names of files that are not valid UTF-8 | `Directory.List` returns an error of the kind `NotText`, as `File.ReadText` does |

## What the compiler has to know

Only that `Main` can have a `string[]` parameter. It passes on what the C function `main` received, and the library turns that into strings. Everything else is ordinary Ava code in `ava/std`.

## Not in this part

- Starting other programs
- Base64 and hexadecimal text
- Watching files for changes

## Order of work for step 12

1. This part.
2. `ava bench`, which measures with `Stopwatch`'s clock.
3. Constant folding, copy propagation, and removing code without effect.
4. Inlining.
5. Fewer checks of bounds and overflow, where the compiler can prove that they always pass.
6. Better instruction selection and register allocation.

Each optimization is kept only if the benchmarks show that it helps.
