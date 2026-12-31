# Conformance suite

These programs show what `LANGUAGE.md` promises. Each chapter that has tests has a folder with its name, in lower case and with hyphens. The expected results come from that document. If a compiler does something else, either it or the document is wrong.

Every test is one file, and its first line says what must happen:

| First line | Meaning |
|---|---|
| `// exit: 42` | The program compiles and ends with this exit code. |
| `// panic: integer overflow` | The program compiles, prints an error with this text, and is aborted. |
| `// error: might not be assigned` | The program must be rejected, in the line that ends with `// here`. Without such a line, the error is about the whole program. This compiler's message has this text. Others can have their own. |

Programs that check several things return the number of the first that is wrong, and 42 if all are right.

`dotnet run --project tests/Compiler.Tests "conformance: "` runs only these.
