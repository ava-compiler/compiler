namespace Ava.Compiler;

/// <summary>Declarations that every program can use without importing them (D65).</summary>
internal static class Prelude
{
    public const string ErrorInterface = "IError";
    public const string DisposableInterface = "IDisposable";

    /// <summary>Names the compiler defines itself, so that programs cannot.</summary>
    public static readonly IReadOnlySet<string> ReservedTypeNames =
        new HashSet<string>(StringComparer.Ordinal) { "Option", "Result", "Slice", "string", "Some", "None", "Ok", "Err" };

    public static readonly IReadOnlySet<string> ReservedFunctionNames =
        new HashSet<string>(StringComparer.Ordinal) { "Some", "None", "Ok", "Err", "GetHashCode" };

    // Names that start with '__' get a character that programs cannot use, so they are private to these declarations.
    // An error that Main returns is reported with its message (D64). 'using' calls Dispose (D47).
    private const string Source = """
        public readonly interface IError
        {
            string Message();
        }
        public interface IDisposable
        {
            void Dispose();
        }

        sealed class Memory
        {
            Memory() { }
            public static unsafe void* Allocate(long size) => ava_memory_allocate(size);
            public static unsafe void Free(void* memory) => ava_memory_free(memory);
        }

        sealed class Arena : IDisposable
        {
            void* state;
            public unsafe Arena() => state = ava_arena_create();
            public unsafe void* Allocate(long size) => ava_arena_allocate(state, size);
            public unsafe void Reset() => ava_arena_reset(state);

            public void Dispose()
            {
                unsafe
                {
                    ava_arena_dispose(state);
                    state = null;
                }
            }
        }

        // What tasks have in common. A task is in its group's list until it has ended.
        synchronized abstract class __Work
        {
            public readonly TaskGroup __group;
            public __Work? __previousMember;
            public __Work? __nextMember;
            public __Work? __nextReady;
            public bool __isFinished;
            public bool __isCanceled;
            (() -> void)? body;
            __Work? awaited;
            bool isPaused;
            __Waiter? firstWaiter;
            __Waiter? lastWaiter;

            protected __Work(TaskGroup group) => __group = group;

            // The body runs now, and again whenever something that it waits for has happened.
            public void __Start(() -> void body)
            {
                __Enter(body);
                __Continue();
            }

            public void __Enter(() -> void body)
            {
                this.body = body;
                __group.__Add(this);
            }

            public void __Continue()
            {
                var next = body;
                if (next != null)
                {
                    var scheduler = __Scheduler.__instance;
                    var previous = scheduler.__group;
                    scheduler.__group = __group;
                    next();
                    scheduler.__group = previous;
                }
            }

            // Called by 'await'. Returns whether the function has to stop here for now.
            public bool __Pause(__Work awaited)
            {
                if (awaited.__isFinished || !__MustWaitFor(awaited))
                {
                    return false;
                }
                __WaitFor(awaited);
                return true;
            }

            // A canceled task waits only for what is canceled too, which ends soon. It must do that, because
            // a call that is awaited at once may use objects that the caller uses in its cleanup.
            public bool __MustWaitFor(__Work awaited) => !__group.__isCanceled || __group.__Contains(awaited.__group);

            public void __WaitFor(__Work awaited)
            {
                this.awaited = awaited;
                isPaused = true;
                awaited.AddWaiter(this);
            }

            public void __WaitForWake()
            {
                awaited = null;
                isPaused = true;
            }

            // Called by 'await' when the function goes on. Returns whether it has to end instead.
            public bool __IsStopped(__Work awaited) => !awaited.__isFinished || awaited.__isCanceled || __group.__isCanceled;

            public void __Stop()
            {
                __isCanceled = true;
                __Finish();
            }

            public void __Finish()
            {
                __isFinished = true;
                body = null;
                __group.__Remove(this);
                var next = firstWaiter;
                firstWaiter = null;
                lastWaiter = null;
                while (next != null)
                {
                    next.__work.__Wake();
                    next = next.__next;
                }
            }

            public void __Wake()
            {
                if (isPaused)
                {
                    isPaused = false;
                    awaited = null;
                    __Scheduler.__instance.__AddReady(this);
                }
            }

            public void __WakeIfCanceled()
            {
                if (awaited is __Work work && __MustWaitFor(work))
                {
                    return;
                }
                __Wake();
            }

            void AddWaiter(__Work work)
            {
                var waiter = new __Waiter(work);
                if (lastWaiter is __Waiter last)
                {
                    last.__next = waiter;
                }
                else
                {
                    firstWaiter = waiter;
                }
                lastWaiter = waiter;
            }
        }

        synchronized sealed class __Waiter
        {
            public readonly __Work __work;
            public __Waiter? __next;
            public __Waiter(__Work work) => __work = work;
        }

        synchronized sealed class Task<T> : __Work
        {
            Option<T> result;

            Task(TaskGroup group) : base(group) { }

            public static Task<T> __Create() => new Task<T>(__Scheduler.__instance.__group);
            public static Task<T> __CreateIn(TaskGroup group) => new Task<T>(group);

            public void __Complete(T value)
            {
                result = Some(value);
                __Finish();
            }

            public T __Result() => result switch { Some(var value) => value, None => panic() };
            public bool __WasCanceled() => __isCanceled;

            // Ends as another task does. Called again and again until that has ended.
            public void __Follow(Task<T> task)
            {
                if (!task.__isFinished)
                {
                    __WaitFor(task);
                }
                else if (task.__isCanceled)
                {
                    __Stop();
                }
                else
                {
                    __Complete(task.__Result());
                }
            }

            public Task<Option<T>> Outcome()
            {
                var outcome = Task<Option<T>>.__Create();
                outcome.__Start(() =>
                {
                    if (!__isFinished && outcome.__MustWaitFor(this))
                    {
                        outcome.__WaitFor(this);
                    }
                    else if (!__isFinished)
                    {
                        outcome.__Stop();
                    }
                    else if (__isCanceled)
                    {
                        outcome.__Complete(None);
                    }
                    else
                    {
                        outcome.__Complete(result);
                    }
                });
                return outcome;
            }

            public static Task Delay(int milliseconds)
            {
                if (milliseconds < 0)
                {
                    panic();
                }
                var task = Task.__Create();
                var timer = new __Timer(task, ava_clock() + (long)milliseconds * 1000000L);
                task.__Start(() =>
                {
                    if (timer.__isDue)
                    {
                        task.__Complete(());
                    }
                    else if (task.__group.__isCanceled)
                    {
                        __Scheduler.__instance.__RemoveTimer(timer);
                        task.__Stop();
                    }
                    else
                    {
                        task.__WaitForWake();
                        __Scheduler.__instance.__AddTimer(timer);
                    }
                });
                return task;
            }

            public static Task CheckCanceled() => __Scheduler.__finishedTask;

            public static Task<Option<R>> Timeout<R>(int milliseconds, () -> Task<R> work)
            {
                var scheduler = __Scheduler.__instance;
                var outer = scheduler.__group;
                var group = TaskGroup.__Create(outer);
                var outcome = Task<Option<R>>.__Create();
                scheduler.__group = group;
                var timer = Task.Delay(milliseconds);
                var task = work();
                scheduler.__group = outer;
                outcome.__Start(() =>
                {
                    if (!task.__isFinished && !timer.__isFinished)
                    {
                        outcome.__WaitFor(task);
                        outcome.__WaitFor(timer);
                        return;
                    }
                    var isLate = !task.__isFinished || group.__isLate;
                    group.__isLate = isLate;
                    group.Cancel();
                    if (group.__firstMember is __Work member)
                    {
                        outcome.__WaitFor(member);
                        return;
                    }
                    group.__Close();
                    if (!task.__isCanceled)
                    {
                        outcome.__Complete(Some(task.__Result()));
                    }
                    else if (isLate && !outer.__isCanceled)
                    {
                        outcome.__Complete(None);
                    }
                    else
                    {
                        outcome.__Stop();
                    }
                });
                return outcome;
            }
        }

        synchronized sealed class TaskGroup
        {
            readonly TaskGroup? parent;
            TaskGroup? firstChild;
            TaskGroup? previousSibling;
            TaskGroup? nextSibling;
            public __Work? __firstMember;
            public bool __isCanceled;
            public bool __isLate;
            bool isClosed;

            TaskGroup(TaskGroup? parent) => this.parent = parent;

            public static TaskGroup __Create(TaskGroup? parent)
            {
                var group = new TaskGroup(parent);
                if (parent != null)
                {
                    group.__isCanceled = parent.__isCanceled;
                    group.nextSibling = parent.firstChild;
                    if (parent.firstChild is TaskGroup first)
                    {
                        first.previousSibling = group;
                    }
                    parent.firstChild = group;
                }
                return group;
            }

            public static Task<T> Open<T>((TaskGroup) -> Task<T> body)
            {
                var group = __Create(__Scheduler.__instance.__group);
                var result = Task<T>.__Create();
                var task = body(group);
                result.__Start(() =>
                {
                    if (!task.__isFinished)
                    {
                        result.__WaitFor(task);
                        return;
                    }
                    if (task.__isCanceled)
                    {
                        group.Cancel();
                    }
                    if (group.__firstMember is __Work member)
                    {
                        result.__WaitFor(member);
                        return;
                    }
                    group.__Close();
                    result.__Follow(task);
                });
                return result;
            }

            public Task<T> Run<T>(sendable () -> T work) where T : sendable
            {
                var task = Task<T>.__CreateIn(this);
                task.__Enter(() =>
                {
                    if (__isCanceled)
                    {
                        task.__Stop();
                    }
                    else
                    {
                        task.__Complete(work());
                    }
                });
                __Scheduler.__instance.__AddReady(task);
                return task;
            }

            public Task<T> RunAsync<T>(sendable () -> Task<T> work) where T : sendable
            {
                var task = Task<T>.__CreateIn(this);
                Task<T>? started = null;
                task.__Enter(() =>
                {
                    if (started is Task<T> known)
                    {
                        task.__Follow(known);
                    }
                    else if (__isCanceled)
                    {
                        task.__Stop();
                    }
                    else
                    {
                        var created = work();
                        started = created;
                        task.__Follow(created);
                    }
                });
                __Scheduler.__instance.__AddReady(task);
                return task;
            }

            public void Cancel()
            {
                if (__isCanceled)
                {
                    return;
                }
                __isCanceled = true;
                var child = firstChild;
                while (child != null)
                {
                    child.Cancel();
                    child = child.nextSibling;
                }
                var member = __firstMember;
                while (member != null)
                {
                    member.__WakeIfCanceled();
                    member = member.__nextMember;
                }
            }

            public bool __Contains(TaskGroup group)
            {
                TaskGroup? next = group;
                while (next != null)
                {
                    if (next == this)
                    {
                        return true;
                    }
                    next = next.parent;
                }
                return false;
            }

            public void __Add(__Work work)
            {
                if (isClosed)
                {
                    ava_panic_closed_group();
                }
                work.__nextMember = __firstMember;
                if (__firstMember is __Work first)
                {
                    first.__previousMember = work;
                }
                __firstMember = work;
            }

            public void __Remove(__Work work)
            {
                if (work.__previousMember is __Work previous)
                {
                    previous.__nextMember = work.__nextMember;
                }
                else
                {
                    __firstMember = work.__nextMember;
                }
                if (work.__nextMember is __Work next)
                {
                    next.__previousMember = work.__previousMember;
                }
                work.__previousMember = null;
                work.__nextMember = null;
            }

            public void __Close()
            {
                isClosed = true;
                if (previousSibling is TaskGroup previous)
                {
                    previous.nextSibling = nextSibling;
                }
                else if (parent is TaskGroup owner)
                {
                    owner.firstChild = nextSibling;
                }
                if (nextSibling is TaskGroup next)
                {
                    next.previousSibling = previousSibling;
                }
            }
        }

        synchronized sealed class __Timer
        {
            public readonly __Work __work;
            public readonly long __due;
            public int __index;
            public bool __isDue;

            public __Timer(__Work work, long due)
            {
                __work = work;
                __due = due;
            }
        }

        synchronized sealed class __Scheduler
        {
            public static readonly __Scheduler __instance = new __Scheduler();
            public static readonly Task __finishedTask = CreateFinishedTask();

            // The group that a task belongs to if the code that runs now starts it.
            public TaskGroup __group;
            readonly TaskGroup root;
            __Work? firstReady;
            __Work? lastReady;

            // A heap: each timer is due no later than the two at twice its index plus one and two.
            __Timer?[] timers = new __Timer?[16];
            int timerCount;

            __Scheduler()
            {
                var group = TaskGroup.__Create(null);
                root = group;
                __group = group;
            }

            static Task CreateFinishedTask()
            {
                var task = Task.__CreateIn(TaskGroup.__Create(null));
                task.__Complete(());
                return task;
            }

            public void __AddReady(__Work work)
            {
                if (lastReady is __Work last)
                {
                    last.__nextReady = work;
                }
                else
                {
                    firstReady = work;
                }
                lastReady = work;
            }

            // Runs everything that is left to do.
            public void __Run()
            {
                var untilTimers = 0;
                while (root.__firstMember is not null)
                {
                    if (untilTimers == 0 || firstReady is null)
                    {
                        WakeTimers();
                        untilTimers = 64;
                    }
                    if (firstReady is __Work work)
                    {
                        firstReady = work.__nextReady;
                        if (firstReady is null)
                        {
                            lastReady = null;
                        }
                        work.__nextReady = null;
                        untilTimers = untilTimers - 1;
                        work.__Continue();
                    }
                    else if (timers[0] is __Timer timer)
                    {
                        ava_sleep_until(timer.__due);
                    }
                    else
                    {
                        ava_panic_deadlock();
                    }
                }
            }

            void WakeTimers()
            {
                if (timerCount == 0)
                {
                    return;
                }
                var now = ava_clock();
                while (timers[0] is __Timer timer && timer.__due <= now)
                {
                    __RemoveTimer(timer);
                    timer.__isDue = true;
                    timer.__work.__Wake();
                }
            }

            public void __AddTimer(__Timer timer)
            {
                if (timerCount == timers.Length)
                {
                    var larger = new __Timer?[timerCount * 2];
                    var index = 0;
                    while (index < timerCount)
                    {
                        larger[index] = timers[index];
                        index = index + 1;
                    }
                    timers = larger;
                }
                timerCount = timerCount + 1;
                MoveUp(timer, timerCount - 1);
            }

            public void __RemoveTimer(__Timer timer)
            {
                timerCount = timerCount - 1;
                if (timers[timerCount] is __Timer last)
                {
                    timers[timerCount] = null;
                    if (last == timer)
                    {
                        return;
                    }
                    if (last.__due < timer.__due)
                    {
                        MoveUp(last, timer.__index);
                    }
                    else
                    {
                        MoveDown(last, timer.__index);
                    }
                }
            }

            void Place(__Timer timer, int index)
            {
                timers[index] = timer;
                timer.__index = index;
            }

            void MoveUp(__Timer timer, int index)
            {
                while (index > 0 && timers[(index - 1) / 2] is __Timer above && above.__due > timer.__due)
                {
                    Place(above, index);
                    index = (index - 1) / 2;
                }
                Place(timer, index);
            }

            void MoveDown(__Timer timer, int index)
            {
                while (FindEarlierChild(timer, index) is __Timer below)
                {
                    var next = below.__index;
                    Place(below, index);
                    index = next;
                }
                Place(timer, index);
            }

            __Timer? FindEarlierChild(__Timer timer, int index)
            {
                var child = index * 2 + 1;
                if (child < timerCount && timers[child] is __Timer left)
                {
                    var earliest = left;
                    if (child + 1 < timerCount && timers[child + 1] is __Timer right && right.__due < left.__due)
                    {
                        earliest = right;
                    }
                    if (earliest.__due < timer.__due)
                    {
                        return earliest;
                    }
                }
                return null;
            }
        }
        """;

    private static readonly AvaType VoidPointer = new PointerType(AvaType.Unit);

    /// <summary>What the functions of the C runtime return that the declarations above call.</summary>
    public static readonly IReadOnlyDictionary<string, AvaType> RuntimeFunctions = new Dictionary<string, AvaType>(StringComparer.Ordinal)
    {
        ["ava_memory_allocate"] = VoidPointer,
        ["ava_memory_free"] = AvaType.Unit,
        ["ava_arena_create"] = VoidPointer,
        ["ava_arena_allocate"] = VoidPointer,
        ["ava_arena_reset"] = AvaType.Unit,
        ["ava_arena_dispose"] = AvaType.Unit,
        ["ava_clock"] = AvaType.Long,
        ["ava_sleep_until"] = AvaType.Unit,
        ["ava_panic_deadlock"] = AvaType.Unit,
        ["ava_panic_closed_group"] = AvaType.Unit,
    };

    /// <summary>
    /// Stands for the only method of every function type, which calls the function. The parameters and
    /// the result are those of the function type.
    /// </summary>
    public static FunctionSymbol Invoke { get; } = CreateInvoke();

    private static FunctionSymbol CreateInvoke()
    {
        var syntax = Parser.Parse(Lexer.Tokenize("interface Function { void Invoke(); }")).Types[0];
        return new FunctionSymbol(new TypeDefinition(syntax, []), syntax.Functions[0], [], AvaType.Unit, []);
    }

    // Positions refer to the program's source, so everything here counts as being at its start.
    public static IReadOnlyList<TypeDeclarationSyntax> Declarations { get; } =
        Parser.Parse(Lexer.Tokenize(Source).Select(token => token with { Position = 0, Text = token.Text.Replace("__", "$", StringComparison.Ordinal) }).ToArray(), isLibrary: true).Types;

    public static bool Declares(TypeDefinition definition) => Declarations.Contains(definition.Syntax);
}
