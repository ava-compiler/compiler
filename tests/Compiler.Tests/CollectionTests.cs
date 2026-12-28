using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>Ava.Collections (D243, D244).</summary>
internal static class CollectionTests
{
    private const string Using = "using Ava.Collections; using Ava.Threading;";
    private const string Changed = "the collection was changed while something went through it";

    public static (string Name, Action Body)[] All =>
    [
        ("collections: the same as a simple model", () => Assert.Equal(42, BuildAndRun(["""
            using Ava.Collections;
            class Program
            {
                static int Main()
                {
                    var seed = 12345L; (int) -> int next = n => { seed = seed * 48271 % 2147483647; return (int)(seed % n); };
                    var steps = 1500;
                    // Dictionary and set against an ordered list of pairs.
                    var d = new Dictionary<string, int>(); var h = new HashSet<int>(); var m = new (int, int)[0];
                    for (var i = 0; i < steps; i++)
                    {
                        var k = next(40); var at = -1;
                        for (var j = 0; j < m.Length; j++) { if (m[j].Item1 == k) { at = j; } }
                        if (d.Contains("" + k) != (at >= 0) || h.Contains(k) != (at >= 0)) { return 1; }
                        var old = m;
                        var what = next(100);
                        if (what < 50)
                        {
                            d["" + k] = i;
                            if (h.Add(k) != (at < 0)) { return 2; }
                            if (at >= 0) { m[at] = (k, i); }
                            else { m = new (int, int)[old.Length + 1]; for (var j = 0; j < old.Length; j++) { m[j] = old[j]; } m[old.Length] = (k, i); }
                        }
                        else if (what < 99)
                        {
                            if (d.Remove("" + k) != (at >= 0) || h.Remove(k) != (at >= 0)) { return 3; }
                            if (at >= 0) { var skip = at; m = new (int, int)[old.Length - 1](j => (j < skip) switch { true => old[j], false => old[j + 1] }); }
                        }
                        else { d.Clear(); h.Clear(); m = new (int, int)[0]; }
                        if (d.Count != m.Length || h.Count != m.Length) { return 4; }
                        var n = 0;
                        foreach (var (key, value) in d) { if (key != "" + m[n].Item1 || value != m[n].Item2 || d.Get(key) != Some(value)) { return 5; } n++; }
                        if (n != m.Length) { return 6; }
                        n = 0; foreach (var x in h) { if (x != m[n].Item1) { return 7; } n++; }
                        if (n != m.Length) { return 8; }
                    }
                    // List, queue, and stack against arrays.
                    var l = new List<string>(); var a = new string[] { }; var q = new Queue<string>(); var s = new Stack<string>(); var head = 0; var tail = 0; var pushed = 0;
                    for (var i = 0; i < steps; i++)
                    {
                        var old = a; var p = next(a.Length + 1); var what = next(10);
                        if (what < 6 && a.Length < 30) { l.Insert(p, "" + i); a = new string[old.Length + 1](j => (j < p) switch { true => old[j], false => (j == p) switch { true => "" + i, false => old[j - 1] } }); }
                        else if (p < a.Length) { if (l.RemoveAt(p) != a[p]) { return 10; } a = new string[old.Length - 1](j => (j < p) switch { true => old[j], false => old[j + 1] }); }
                        if (l.Count != a.Length || l.Get(a.Length) is Some(_) || l.Get(-1) is Some(_)) { return 11; }
                        for (var j = 0; j < a.Length; j++) { if (l[j] != a[j]) { return 12; } }
                        if (next(5) < 3) { q.Enqueue("" + tail); tail++; }
                        else if (q.Dequeue() is Some(var x)) { if (x != "" + head) { return 13; } head++; }
                        else if (head != tail) { return 14; }
                        if (q.Count != tail - head) { return 15; }
                        if (i % 16 == 0) { var e = head; foreach (var y in q) { if (y != "" + e) { return 16; } e++; } if (e != tail) { return 17; } }
                        if (next(5) < 3) { s.Push("" + pushed); pushed++; }
                        else if (s.Pop() is Some(var z)) { pushed--; if (z != "" + pushed) { return 18; } }
                        else if (pushed != 0) { return 19; }
                    }
                    // Sorting, which keeps equal ones in order.
                    for (var size = 0; size < 70; size++)
                    {
                        var r = new List<(int, int)>(new (int, int)[size](j => (next(9), j)));
                        r.Sort((x, y) => x.Item1 < y.Item1);
                        for (var j = 1; j < size; j++) { if (r[j - 1].Item1 > r[j].Item1 || (r[j - 1].Item1 == r[j].Item1 && r[j - 1].Item2 > r[j].Item2)) { return 20; } }
                    }
                    return 42;
                }
            }
            """]).ExitCode)),
        Runs("list", "var l = new List<int>(); l.Add(1); l.AddRange(new int[] { 5, 6, 7, 8 }); l[0] = 2; l.Insert(5, 9); l.Insert(0, 0); l.Reverse(); if (l.RemoveAt(0) != 9 || l.ToArray().Length != 6 || !l.Contains(7) || l.Contains(9) || l.IndexOf(8) != Some(0) || !l.Remove(8) || l.Remove(8)) { return 1; } var n = 0; foreach (var x in l) { n = n * 2 + x; } return n - 142;"),
        Runs("list of an array is a copy", "var a = new int[] { 42 }; var l = new List<int>(a); a[0] = 1; var b = l.ToArray(); b[0] = 1; return l[0];"),
        Runs("list adds itself", "var l = new List<int>(new int[] { 10, 11 }); l.AddRange(l.ToArray()); return l[0] + l[1] + l[2] + l[3];"),
        Runs("empty", "var l = new List<string>(); var d = new Dictionary<int, string>(); var s = new HashSet<int>(); var q = new Queue<int>(); var t = new Stack<int>(); l.Sort((a, b) => true); l.Reverse(); l.Clear(); d.Clear(); q.Clear(); t.Clear(); foreach (var x in l) { return 1; } foreach (var x in d) { return 2; } foreach (var x in s) { return 3; } foreach (var x in q) { return 4; } foreach (var x in t) { return 5; } if (l.Count + d.Count + s.Count + q.Count + t.Count != 0 || d.Remove(1) || s.Contains(1) || q.Peek() is Some(_) || t.Pop() is Some(_) || d.Get(0) is Some(_)) { return 6; } return 42;"),
        Runs("dictionary", "var d = new Dictionary<string, int>(); d[\"a\"] = 40; d[\"b\"] = 1; d[\"a\"] += 1; if (d.Get(\"c\") is Some(_) || !d.Contains(\"b\")) { return 1; } return d[\"a\"] + d[\"b\"];"),
        Runs("dictionary keeps the order", "var d = new Dictionary<int, char>(); d[3] = 'a'; d[1] = 'b'; d[2] = 'c'; d[1] = 'd'; d.Remove(3); d[3] = 'e'; var t = \"\"; foreach (var (k, v) in d) { t += v; t += k; } if (t == \"d1c2e3\") { return 42; } return 1;"),
        Runs("dictionary with other keys", "var d = new Dictionary<(string, int), int>(); d[(\"a\", 1)] = 20; d[(\"a\", 2)] = 22; var e = new Dictionary<double, int>(); e[0.0] = 5; e[-0.0] = 7; if (e.Count != 1 || e[0.0] != 7) { return 1; } return d[(\"a\", 1)] + d[(\"a\", 2)];"),
        Runs("values can change during foreach", "var d = new Dictionary<int, int>(); d[1] = 20; d[2] = 1; foreach (var (k, v) in d) { d[k] = v * 2; } var l = new List<int>(new int[] { 1, 2 }); foreach (var x in l) { l[0] = 0; } return d[1] + d[2];"),
        Runs("queue", "var q = new Queue<int>(); for (var i = 0; i < 6; i++) { q.Enqueue(i); q.Enqueue(i); q.Dequeue(); } if (q.Peek() != Some(3) || q.Get(5) != Some(5) || q.Get(6) is Some(_)) { return 1; } var n = 0; foreach (var x in q) { n += x; } return n + 18;"),
        Runs("stack", "var s = new Stack<int>(); s.Push(1); s.Push(2); s.Push(4); s.Pop(); var n = 0; foreach (var x in s) { n = n * 10 + x; } if (s.Peek() != Some(2)) { return 1; } return n + 21;"),
        Runs("in each other", "var d = new Dictionary<string, List<int>>(); foreach (var w in new string[] { \"a\", \"bb\", \"a\" }) { if (!d.Contains(w)) { d[w] = new List<int>(); } d[w].Add(w.Length); } return d[\"a\"].Count * 20 + d[\"bb\"][0];"),
        ("collections: in a lock", () => AssertProgram(Using, "static async Task<int> Main() { var shared = new Lock<List<int>>(() => new List<int>()); await TaskGroup.Open(async g => { for (var i = 0; i < 42; i++) { var t = g.Run(() => shared.With(l => l.Add(1))); } }); return shared.With(l => l.Count); }", 42)),
        ("collections: not shared by tasks", () => AssertProgramError(Using, "static async Task<int> Main() { var l = new List<int>(); return await TaskGroup.Open(async g => { var t = g.Run(() => l.Count); return await t; }); }", "not sendable")),
        ("collections: keys must be comparable", () => AssertProgramError(Using, "static int Main() { var d = new Dictionary<int[], Slice<int>>(); var e = new HashSet<Slice<int>>(); return 0; }", "has no equality")),
        Panics("list index", "var l = new List<int>(); l.Add(1); return l[1];", "index out of range"),
        Panics("negative list index", "var l = new List<int>(); l.Add(1); return l[-1];", "index out of range"),
        Panics("assigned list index", "var l = new List<int>(); l.Add(1); l.Add(1); l.Add(1); l[3] = 1; return 0;", "index out of range"),
        Panics("removed list index", "var l = new List<int>(); l.RemoveAt(0); return 0;", "index out of range"),
        Panics("inserted list index", "var l = new List<int>(); l.Insert(1, 1); return 0;", "index out of range"),
        Panics("missing key", "var d = new Dictionary<int, int>(); d[1] = 1; return d[2];", "the dictionary has no such key"),
        Panics("list changed", "var l = new List<int>(new int[2]); foreach (var x in l) { l.Add(1); } return 0;", Changed),
        Panics("list changed during sorting", "var l = new List<int>(new int[2]); l.Sort((a, b) => { l.Clear(); return true; }); return 0;", Changed),
        Panics("dictionary changed", "var d = new Dictionary<int, int>(); d[1] = 1; foreach (var x in d) { d.Remove(1); } return 0;", Changed),
        Panics("set changed", "var s = new HashSet<int>(); s.Add(1); foreach (var x in s) { s.Add(2); } return 0;", Changed),
        Panics("queue changed", "var q = new Queue<int>(); q.Enqueue(1); foreach (var x in q) { q.Dequeue(); } return 0;", Changed),
        Panics("stack changed", "var s = new Stack<int>(); s.Push(1); foreach (var x in s) { s.Push(1); } return 0;", Changed),
    ];

    private static (string, Action) Runs(string name, string body) =>
        ($"collections: {name}", () => AssertProgram(Using, $"static int Main() {{ {body} }}", 42));

    private static (string, Action) Panics(string name, string body, string message) =>
        ($"collections panic: {name}", () => AssertProgramPanic(Using, $"static int Main() {{ {body} }}", message));
}
