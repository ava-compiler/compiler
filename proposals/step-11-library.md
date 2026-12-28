# Proposal: the new library (step 11, part 7)

The four questions were answered on 2026-12-28 and are recorded in `DESIGN.md` as D243–D246. The smaller choices were approved on the same day, as D249–D252. "Already decided" refers to `DESIGN.md`.

## At a glance

```csharp
using Ava.Collections;
using Ava.IO;

class Program
{
    static Result<(), FileError> Main()
    {
        var counts = new Dictionary<string, int>();
        foreach (var word in File.ReadText("input.txt")?.Split(' '))
        {
            counts[word] = counts.Get(word) switch { Some(var n) => n + 1, None => 1 };
        }
        foreach (var (word, count) in counts)
        {
            Console.WriteLine(word + ": " + count);
        }
        return Ok(());
    }
}
```

Already decided:

- The library is small: core types, the operating system, TCP and UDP, encoding, and testing (D25).
- `Ava.IO` and `Ava.Net` are in `ava/std` and need a `using` (D189).
- Errors that a program can handle are `Result`, and mistakes in the program panic.
- Tasks wait for sockets without holding up a thread (D181). Ordinary files always count as ready (D183).
- Strings are UTF-8 and count bytes (D239).

## Questions for you

### 1. What happens if something is not in a collection?

**Recommended:** brackets panic, and `Get` returns an `Option`. This fits arrays, where a wrong index panics.

```csharp
var a = list[5];           // Panics if there is no such element.
var b = counts["x"];       // Panics if there is no such key.
var c = counts.Get("x");   // Option<int>
```

**Decided:** as recommended.

**Alternative:** `counts["x"]` itself returns an `Option`. Nothing can be forgotten, but reading and assigning through the brackets would then have different types, which indexers do not allow today.

### 2. In which order does a dictionary go through its entries?

**Recommended:** the order in which the keys were added. Programs then behave the same in every run, which helps with tests and games. Removing leaves a gap that is closed when the dictionary next grows.

**Decided:** as recommended.

**Alternative:** no promise. This leaves more freedom to make it faster later, but programs come to rely on the order by accident.

### 3. Do file operations need `await`?

**Decided:** both forms, `File.ReadText(path)` and `await File.ReadTextAsync(path)`.

**Recommended:** no. `File.ReadText(path)` is an ordinary call, and other tasks go on during it, because it is `[Blocking]` inside. Reading a file then works in every function.

**Alternative:** `await File.ReadTextAsync(path)`, also or only. It can be canceled, but Linux still needs a thread for it, so it is not faster.

Sockets always use `await`.

### 4. How are errors of the operating system described?

**Decided:** separate types, `FileError` and `NetworkError`. Each has a kind and a message as shown here.

**Recommended:** one `IOError` for files and the network, with a kind that `switch` can test and a message that names the file or address.

```csharp
File.ReadText("a.txt") switch
{
    Ok(var text) => text,
    Err({ Kind: IOErrorKind.NotFound }) => "",
    Err(var error) => error.Message(),     // "a.txt: No such file or directory"
}
```

One type means that `?` works across files and sockets in the same function, because `?` does not convert errors (D70).

**Alternative:** separate types, such as `FileError` and `NetworkError`. They are more exact, but a function that uses both must convert them by hand.

## Smaller choices

| Choice | Proposal |
|---|---|
| Collections | `List<T>`, `Dictionary<K, V>`, `HashSet<T>`, `Queue<T>`, and `Stack<T>` in `Ava.Collections` |
| Keys | `where K : IEquatable`, which the compiler fills in |
| Changing a collection during `foreach` | Panics |
| Sharing collections between tasks | Not directly, because they can change. Put them in a `Lock<T>`. |
| Sorting | `list.Sort((a, b) => a < b)`, which keeps equal elements in order |
| Building long text | `TextBuilder` with `Append`, in `Ava.Text` |
| Searching text | `Contains`, `StartsWith`, `EndsWith`, `IndexOf` (an `Option<int>`), `Split`, `Trim`, `Replace` |
| Upper and lower case | ASCII only at first. All of Unicode needs large tables. |
| Reading numbers | `text.ParseInt()`, `ParseLong()`, and `ParseDouble()`, which return an `Option` |
| Bytes and text | `text.ToBytes()`, and `Encoding.FromUtf8(bytes)`, which returns an `Option` |
| Text files that are not UTF-8 | An error, not replaced characters |
| Files | `File.ReadText`, `ReadBytes`, `WriteText`, `WriteBytes`, `Exists`, `Delete`, and `File.Open` for reading and writing in pieces |
| Console | `Console.Write`, `WriteLine`, `WriteError`, and `ReadLine` |
| TCP | `TcpListener.Listen(address)`, `Accept`, `TcpStream.Connect(address)`, `Read`, `Write` |
| UDP | `UdpSocket.Bind(address)`, `SendTo`, `ReceiveFrom` |
| Closing | All of them are `IDisposable`, for `using` |
| Finding addresses by name | A `[Blocking]` call to the system's own function |

## Order of work

1. **Collections.**
2. **Text.**
3. **Files and the console.**
4. **TCP and UDP.**

Each ends with something that works, with tests and its part of `LANGUAGE.md`.

## Main risks

- **Speed of collections.** Programs use them everywhere, so they need a benchmark from the start.
- **Closing a socket while a task waits for it.** The descriptor's number can be used again for something else, so closing must first wake the tasks that wait.
- **Library functions with `async` code** share their arguments with tasks. Buffers that can change need care, so that safe code stays free of data races.
