namespace Ava.Compiler;

/// <summary>Declarations that every program can use without importing them (D65).</summary>
internal static class Prelude
{
    public const string ErrorInterface = "IError";
    public const string DisposableInterface = "IDisposable";

    // The compiler decides which types meet these requirements. The last one marks functions that do.
    public const string EquatableInterface = "IEquatable";
    public const string SendableInterface = "ISendable";
    public const string SendableType = "Sendable";

    /// <summary>Names the compiler defines itself, so that programs cannot.</summary>
    public static readonly IReadOnlySet<string> ReservedTypeNames =
        new HashSet<string>(StringComparer.Ordinal) { "Slice", "string", EquatableInterface, SendableInterface, SendableType };

    public static readonly IReadOnlySet<string> ReservedFunctionNames =
        new HashSet<string>(StringComparer.Ordinal) { "GetHashCode" };

    // Names that start with '__' get a character that programs cannot use, so they are private to these declarations.
    // An error that Main returns is reported with its message (D64). 'using' calls Dispose (D47).
    private const string Source = """
        public union Option<T>
        {
            Some(T value),
            None,
        }
        public union Result<T, E>
        {
            Ok(T value),
            Err(E error),
        }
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

        // The runtime knows where these two fields are.
        synchronized abstract class __Shared
        {
            public int __lock;
            public int __state;

            // Only for a few instructions at a time. It must not be held while calling a program's code.
            public void __Lock()
            {
                var attempt = 0;
                while (ava_atomic_exchange(this, 16, 1) != 0)
                {
                    ava_spin(attempt);
                    attempt = attempt % 1024 + 1;
                }
            }

            // Threads see each other's stores in order, so everything stored before this is visible to the next owner.
            public void __Unlock() => __lock = 0;

            // Also makes sure that this thread's later loads happen after its earlier stores.
            public void __UnlockInOrder()
            {
                ava_atomic_exchange(this, 16, 0);
            }

            public int __ExchangeState(int value) => ava_atomic_exchange(this, 20, value);
            public bool __ChangeState(int expected, int value) => ava_atomic_compare_exchange(this, 20, expected, value);
        }

        // What tasks have in common. One that has paused or waits for a thread is in its group's list until it ends.
        //
        // A thread owns a task while it runs its body. The state is 1 while the task is paused, when no thread owns it.
        // Whoever changes that to 0 becomes the owner and must see to it that the body runs again. The state is 2 if
        // something happened that the task's owner may not have seen, so the task must not pause.
        synchronized abstract class __Work : __Shared
        {
            public readonly TaskGroup __group;
            public __Work? __previousMember;
            public __Work? __nextMember;
            public __Work? __nextReady;
            public bool __isFinished;
            public bool __isCanceled;
            bool isMember;
            bool isPausing;
            (() -> void)? body;
            __Work? awaited;
            __Waiter? firstWaiter;
            __Waiter? lastWaiter;

            protected __Work(TaskGroup group) => __group = group;

            // The body runs now, and again whenever something that it waits for has happened.
            public void __Start(() -> void body)
            {
                this.body = body;
                __Continue();
            }

            // The body runs when a thread is free.
            public void __Schedule(() -> void body, bool isUrgent)
            {
                this.body = body;
                isMember = true;
                __group.__Add(this);
                __Scheduler.__instance.__AddReady(this, isUrgent);
            }

            public void __Continue()
            {
                if (body is () -> void run)
                {
                    var previous = ava_task_group();
                    ava_set_task_group(__group);
                    isPausing = false;
                    run();
                    while (isPausing && !Pause())
                    {
                        isPausing = false;
                        run();
                    }
                    ava_set_task_group(previous);
                }
            }

            // Called once the body has returned, because another thread may run it from here on. Returns false if
            // there is no need to wait, so that this thread still owns the task.
            bool Pause()
            {
                var first = awaited;
                if (!isMember)
                {
                    isMember = true;
                    __group.__Add(this);
                }
                if (!__ChangeState(0, 1))
                {
                    __state = 0;
                    return false;
                }
                // Either this sees that the group was canceled, or the thread that cancels it sees the state.
                if (__group.__IsCanceled && !MustWait(first))
                {
                    return !__ChangeState(1, 0);
                }
                if (first != null && !first.AddWaiter(this))
                {
                    return !__ChangeState(1, 0);
                }
                return true;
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
            public bool __MustWaitFor(__Work awaited) => !__group.__IsCanceled || __group.__Contains(awaited.__group);

            bool MustWait(__Work? awaited)
            {
                if (awaited != null)
                {
                    return __MustWaitFor(awaited);
                }
                return false;
            }

            // These take effect when the body returns. The body may run again although nothing has happened, except
            // that an 'await' needs to run only once before what it waits for has ended or the group is canceled.
            public void __WaitFor(__Work awaited)
            {
                this.awaited = awaited;
                isPausing = true;
            }

            public void __WaitForSignal()
            {
                awaited = null;
                isPausing = true;
            }

            // Called by 'await' when the function goes on. Returns whether it has to end instead.
            public bool __IsStopped(__Work awaited) => !awaited.__isFinished || awaited.__isCanceled || __group.__IsCanceled;

            public void __Stop()
            {
                __isCanceled = true;
                __Finish();
            }

            public void __Finish()
            {
                body = null;
                awaited = null;
                if (!isMember)
                {
                    // It never paused, so the code that started it has not returned, and nothing can wait for it.
                    __isFinished = true;
                    return;
                }
                __group.__Remove(this);
                __Lock();
                __isFinished = true;
                var next = firstWaiter;
                firstWaiter = null;
                lastWaiter = null;
                __Unlock();
                while (next != null)
                {
                    // This thread is about to look for something to do.
                    next.__work.__Wake(false);
                    next = next.__next;
                }
            }

            public void __Wake(bool isUrgent)
            {
                if (__ChangeState(1, 0))
                {
                    __Scheduler.__instance.__AddReady(this, isUrgent);
                }
            }

            // Like Wake, but also works while the task is still about to pause. Its body must check what has happened.
            public void __Signal(bool isUrgent)
            {
                while (__state != 2)
                {
                    if (__ChangeState(1, 0))
                    {
                        __Scheduler.__instance.__AddReady(this, isUrgent);
                        return;
                    }
                    if (__ChangeState(0, 2))
                    {
                        return;
                    }
                }
            }

            public void __WakeIfCanceled()
            {
                if (__state == 1 && !MustWait(awaited))
                {
                    __Wake(true);
                }
            }

            // Returns false if this has ended already.
            bool AddWaiter(__Work work)
            {
                var waiter = new __Waiter(work);
                __Lock();
                if (__isFinished)
                {
                    __Unlock();
                    return false;
                }
                if (lastWaiter is __Waiter last)
                {
                    last.__next = waiter;
                }
                else
                {
                    firstWaiter = waiter;
                }
                lastWaiter = waiter;
                __Unlock();
                return true;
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

            public static Task<T> __Create() => new Task<T>(__Scheduler.__CurrentGroup());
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
                    if (__isFinished)
                    {
                        if (__isCanceled)
                        {
                            outcome.__Complete(None);
                        }
                        else
                        {
                            outcome.__Complete(result);
                        }
                    }
                    else if (outcome.__MustWaitFor(this))
                    {
                        outcome.__WaitFor(this);
                    }
                    else
                    {
                        outcome.__Stop();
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
                if (milliseconds == 0)
                {
                    return Yield();
                }
                var task = Task.__Create();
                var timer = new __Timer(task, ava_clock() + (long)milliseconds * 1000000L);
                task.__Start(() =>
                {
                    if (timer.__isDue)
                    {
                        task.__Complete(());
                    }
                    else if (task.__group.__IsCanceled)
                    {
                        __Scheduler.__instance.__RemoveTimer(timer);
                        task.__Stop();
                    }
                    else
                    {
                        task.__WaitForSignal();
                        __Scheduler.__instance.__AddTimer(timer);
                    }
                });
                return task;
            }

            // Only lets other tasks run.
            static Task Yield()
            {
                var task = Task.__Create();
                task.__Schedule(() =>
                {
                    if (task.__group.__IsCanceled)
                    {
                        task.__Stop();
                    }
                    else
                    {
                        task.__Complete(());
                    }
                }, false);
                return task;
            }

            public static Task UntilReadable(int descriptor) => WaitForDescriptor(descriptor, 1);
            public static Task UntilWritable(int descriptor) => WaitForDescriptor(descriptor, 2);

            static Task WaitForDescriptor(int descriptor, int wanted)
            {
                var task = Task.__Create();
                var watch = new __Watch(task, descriptor, wanted);
                var descriptors = __Scheduler.__instance.__descriptors;
                task.__Start(() =>
                {
                    if (watch.__isReady)
                    {
                        task.__Complete(());
                    }
                    else if (task.__group.__IsCanceled)
                    {
                        descriptors.__Remove(watch);
                        task.__Stop();
                    }
                    else if (watch.__isAdded || descriptors.__Add(watch))
                    {
                        task.__WaitForSignal();
                    }
                    else
                    {
                        task.__Complete(());
                    }
                });
                return task;
            }

            public static Task CheckCanceled() => __Scheduler.__finishedTask;

            public static Task<Option<R>> Timeout<R>(int milliseconds, () -> Task<R> work)
            {
                var outer = __Scheduler.__CurrentGroup();
                var group = TaskGroup.__Create(outer);
                var outcome = Task<Option<R>>.__Create();
                ava_set_task_group(group);
                var timer = Task.Delay(milliseconds);
                group.__CancelAfter(timer);
                var task = work();
                ava_set_task_group(outer);
                outcome.__Start(() =>
                {
                    if (!task.__isFinished)
                    {
                        outcome.__WaitFor(task);
                        return;
                    }
                    group.Cancel();
                    if (group.__TryClose() is __Work member)
                    {
                        outcome.__WaitFor(member);
                        return;
                    }
                    if (!task.__isCanceled)
                    {
                        outcome.__Complete(Some(task.__Result()));
                    }
                    else if (group.__isLate && !outer.__IsCanceled)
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

        // The state is 1 once the group is canceled. A group is locked before the groups inside it.
        synchronized sealed class TaskGroup : __Shared
        {
            readonly TaskGroup? parent;
            TaskGroup? firstChild;
            TaskGroup? previousSibling;
            TaskGroup? nextSibling;
            __Work? firstMember;
            bool isClosed;
            public bool __isLate;

            TaskGroup(TaskGroup? parent) => this.parent = parent;

            public bool __IsCanceled => __state != 0;
            public bool __HasMembers => firstMember is not null;

            public static TaskGroup __Create(TaskGroup? parent)
            {
                var group = new TaskGroup(parent);
                if (parent != null)
                {
                    parent.__Lock();
                    group.__state = parent.__state;
                    group.nextSibling = parent.firstChild;
                    if (parent.firstChild is TaskGroup first)
                    {
                        first.previousSibling = group;
                    }
                    parent.firstChild = group;
                    parent.__Unlock();
                }
                return group;
            }

            public static Task<T> Open<T>((TaskGroup) -> Task<T> body)
            {
                var group = __Create(__Scheduler.__CurrentGroup());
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
                    if (group.__TryClose() is __Work member)
                    {
                        result.__WaitFor(member);
                        return;
                    }
                    result.__Follow(task);
                });
                return result;
            }

            public Task<T> Run<T>(Sendable<() -> T> work) where T : ISendable
            {
                var task = Task<T>.__CreateIn(this);
                task.__Schedule(() =>
                {
                    if (__IsCanceled)
                    {
                        task.__Stop();
                    }
                    else
                    {
                        task.__Complete(work());
                    }
                }, true);
                return task;
            }

            public Task<T> RunAsync<T>(Sendable<() -> Task<T>> work) where T : ISendable
            {
                var task = Task<T>.__CreateIn(this);
                Task<T>? started = null;
                task.__Schedule(() =>
                {
                    if (started is Task<T> known)
                    {
                        task.__Follow(known);
                    }
                    else if (__IsCanceled)
                    {
                        task.__Stop();
                    }
                    else
                    {
                        var created = work();
                        started = created;
                        task.__Follow(created);
                    }
                }, true);
                return task;
            }

            public void Cancel()
            {
                if (__ExchangeState(1) != 0)
                {
                    return;
                }
                __Lock();
                var child = firstChild;
                while (child != null)
                {
                    child.Cancel();
                    child = child.nextSibling;
                }
                var member = firstMember;
                while (member != null)
                {
                    member.__WakeIfCanceled();
                    member = member.__nextMember;
                }
                __Unlock();
            }

            // Works even if the group's tasks calculate without ever pausing.
            public void __CancelAfter(Task timer)
            {
                var task = Task.__CreateIn(this);
                task.__Start(() =>
                {
                    if (!timer.__isFinished)
                    {
                        task.__WaitFor(timer);
                        return;
                    }
                    if (!__IsCanceled)
                    {
                        __isLate = true;
                        Cancel();
                    }
                    task.__Complete(());
                });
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
                __Lock();
                if (isClosed)
                {
                    ava_panic_closed_group();
                }
                work.__nextMember = firstMember;
                if (firstMember is __Work first)
                {
                    first.__previousMember = work;
                }
                firstMember = work;
                __Unlock();
            }

            public void __Remove(__Work work)
            {
                __Lock();
                if (work.__previousMember is __Work previous)
                {
                    previous.__nextMember = work.__nextMember;
                }
                else
                {
                    firstMember = work.__nextMember;
                }
                if (work.__nextMember is __Work next)
                {
                    next.__previousMember = work.__previousMember;
                }
                work.__previousMember = null;
                work.__nextMember = null;
                var isLast = firstMember is null;
                __Unlock();
                if (isLast && this == __Scheduler.__instance.__root)
                {
                    ava_pool_wake_main();
                }
            }

            // Closes the group if all of its tasks have ended, and otherwise returns one that has not.
            public __Work? __TryClose()
            {
                __Lock();
                var member = firstMember;
                isClosed = member is null;
                __Unlock();
                if (member is null && parent is TaskGroup owner)
                {
                    owner.RemoveChild(this);
                }
                return member;
            }

            void RemoveChild(TaskGroup child)
            {
                __Lock();
                if (child.previousSibling is TaskGroup previous)
                {
                    previous.nextSibling = child.nextSibling;
                }
                else
                {
                    firstChild = child.nextSibling;
                }
                if (child.nextSibling is TaskGroup next)
                {
                    next.previousSibling = child.previousSibling;
                }
                __Unlock();
            }
        }

        synchronized sealed class __Timer
        {
            public readonly __Work __work;
            public readonly long __due;
            public int __index;
            public bool __isAdded;
            public bool __isDue;

            public __Timer(__Work work, long due)
            {
                __work = work;
                __due = due;
            }
        }

        // The tasks that one thread has made ready. Other threads take some when they have nothing else to do.
        synchronized sealed class __Queue : __Shared
        {
            __Work? first;
            __Work? last;
            public int __turns;

            public bool __IsEmpty => first is null;

            public void __Add(__Work work)
            {
                __Lock();
                if (last is __Work previous)
                {
                    previous.__nextReady = work;
                }
                else
                {
                    first = work;
                }
                last = work;
                __UnlockInOrder();
            }

            public __Work? __Take()
            {
                if (first is null)
                {
                    return null;
                }
                __Lock();
                var work = first;
                if (work != null)
                {
                    first = work.__nextReady;
                    if (first is null)
                    {
                        last = null;
                    }
                    work.__nextReady = null;
                }
                __Unlock();
                return work;
            }
        }

        // The lock protects the timers. The state is 1 while a thread is on its way to look for ready tasks, so that
        // making many tasks ready wakes the threads one after the other: each wakes the next if there is more to do.
        synchronized sealed class __Scheduler : __Shared
        {
            public static readonly __Scheduler __instance = new __Scheduler();
            public static readonly Task __finishedTask = CreateFinishedTask();

            public readonly TaskGroup __root;
            readonly __Queue[] queues;
            public readonly __Descriptors __descriptors = new __Descriptors();

            // A heap: each timer is due no later than the two at twice its index plus one and two.
            __Timer?[] timers = new __Timer?[16];
            int timerCount;
            long nextDue = 9223372036854775807L;

            __Scheduler()
            {
                var group = TaskGroup.__Create(null);
                __root = group;
                queues = new __Queue[ava_pool_initialize()](index => new __Queue());
                ava_set_task_group(group);
            }

            // These may create a thread, which then calls the worker function.
            [Import("ava_pool_wake")]
            static extern void WakeThread(() -> void worker);

            [Import("ava_pool_block")]
            static extern bool BlockThread(() -> void worker);

            [Import("ava_pool_set_timer")]
            static extern void SetTimer(long due, () -> void worker);

            [Import("ava_pool_set_watching")]
            static extern void SetWatching(bool isWatching, () -> void worker);

            [Import("ava_pool_wait"), Blocking]
            static extern int WaitForWork();

            // Called before a blocking C call, during which another thread goes on with what is ready.
            public static void __BeginBlocking()
            {
                unsafe
                {
                    if (BlockThread(Work) && __instance.IsAnyReady())
                    {
                        __instance.CallThread();
                    }
                }
            }

            public static void __SetWatching(bool isWatching)
            {
                unsafe
                {
                    SetWatching(isWatching, Work);
                }
            }

            static Task CreateFinishedTask()
            {
                var task = Task.__CreateIn(TaskGroup.__Create(null));
                task.__Complete(());
                return task;
            }

            // The group that a task belongs to if the code that runs now starts it.
            public static TaskGroup __CurrentGroup()
            {
                if (ava_task_group() is TaskGroup group)
                {
                    return group;
                }
                return __instance.__root;
            }

            // Unless the task is urgent, this thread must soon look for something to do itself.
            public void __AddReady(__Work work, bool isUrgent)
            {
                var index = ava_pool_index();
                if (index < 0)
                {
                    queues[0].__Add(work);
                    CallThread();
                    return;
                }
                queues[index].__Add(work);
                if (isUrgent)
                {
                    CallThread();
                }
            }

            void CallThread()
            {
                if (__state == 0 && __ChangeState(0, 1))
                {
                    unsafe
                    {
                        WakeThread(Work);
                    }
                }
            }

            // What every thread of the pool does, except for the one that runs Main.
            static void Work()
            {
                // The thread was created because there is something to do, and must first say that it is looking.
                __instance.WaitAndRun();
                while (true)
                {
                    __instance.RunNext();
                }
            }

            // Runs everything that is left to do.
            public void __Run()
            {
                while (__root.__HasMembers)
                {
                    RunNext();
                }
            }

            void RunNext()
            {
                var hasPlace = ava_pool_has_place();
                var index = ava_pool_index();
                var own = queues[index];
                if (!hasPlace)
                {
                    // Another thread has to run what this one has just made ready.
                    if (!own.__IsEmpty)
                    {
                        CallThread();
                    }
                    WaitAndRun();
                    return;
                }
                own.__turns = own.__turns + 1;
                if (own.__turns >= 64)
                {
                    own.__turns = 0;
                    WakeTimers();
                    __descriptors.__HandleEvents();
                }
                if (FindReady(index) is __Work work)
                {
                    work.__Continue();
                    return;
                }
                WakeTimers();
                if (own.__IsEmpty)
                {
                    WaitAndRun();
                }
            }

            void WaitAndRun()
            {
                var result = 0;
                unsafe
                {
                    result = WaitForWork();
                }
                if (result == 0)
                {
                    HandleTimers();
                    __descriptors.__HandleEvents();
                    return;
                }
                var index = ava_pool_index();
                var work = FindReady(index);
                __ExchangeState(0);
                // What became ready until now did not wake a thread.
                if (work is null)
                {
                    work = FindReady(index);
                }
                if (work != null)
                {
                    if (IsAnyReady())
                    {
                        CallThread();
                    }
                    work.__Continue();
                }
            }

            __Work? FindReady(int index)
            {
                var offset = 0;
                while (offset < queues.Length)
                {
                    var queue = queues[(index + offset) % queues.Length];
                    if (queue.__Take() is __Work work)
                    {
                        if (!queue.__IsEmpty)
                        {
                            CallThread();
                        }
                        return work;
                    }
                    offset = offset + 1;
                }
                return null;
            }

            bool IsAnyReady()
            {
                var index = 0;
                while (index < queues.Length)
                {
                    if (!queues[index].__IsEmpty)
                    {
                        return true;
                    }
                    index = index + 1;
                }
                return false;
            }

            void WakeTimers()
            {
                if (nextDue != 9223372036854775807L && nextDue <= ava_clock())
                {
                    HandleTimers();
                }
            }

            void HandleTimers()
            {
                __Lock();
                if (timerCount != 0)
                {
                    var now = ava_clock();
                    while (timers[0] is __Timer timer && timer.__due <= now)
                    {
                        Remove(timer);
                        timer.__isDue = true;
                        timer.__work.__Signal(false);
                    }
                }
                AnnounceTimer();
                __Unlock();
            }

            void AnnounceTimer()
            {
                nextDue = timers[0] switch { __Timer timer => timer.__due, null => 9223372036854775807L };
                unsafe
                {
                    SetTimer(nextDue, Work);
                }
            }

            public void __AddTimer(__Timer timer)
            {
                __Lock();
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
                timer.__isAdded = true;
                timerCount = timerCount + 1;
                MoveUp(timer, timerCount - 1);
                if (timer.__index == 0)
                {
                    AnnounceTimer();
                }
                __Unlock();
            }

            public void __RemoveTimer(__Timer timer)
            {
                __Lock();
                if (timer.__isAdded && !timer.__isDue)
                {
                    Remove(timer);
                    // Threads that wait for a timer that is gone only wake up too early, unless it was the last one.
                    if (timerCount == 0)
                    {
                        AnnounceTimer();
                    }
                }
                __Unlock();
            }

            void Remove(__Timer timer)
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

        synchronized sealed class __Sleep
        {
            __Sleep() { }

            // Returns once the state is not 0, or earlier for no reason.
            [Import("ava_sleep_until_changed")]
            static extern void Wait(__Shared waiter, int offset);

            public static void __While0(__Shared waiter)
            {
                unsafe
                {
                    Wait(waiter, 20);
                }
            }
        }

        public enum LockKind { Standard, Spin, Fair }

        // A task or, without one, a thread that waits for a lock. The state is 1 once it should go on, and 2 if a
        // thread should look at the lock again.
        synchronized sealed class __LockWaiter : __Shared
        {
            readonly __Work? work;
            public bool __isGranted;
            public bool __isQueued;
            public __LockWaiter? __previous;
            public __LockWaiter? __next;

            public __LockWaiter(__Work? work) => this.work = work;

            public void __GoOn()
            {
                __ExchangeState(1);
                if (work is __Work task)
                {
                    task.__Signal(true);
                }
                else
                {
                    ava_wake_sleeper(this);
                }
            }

            public void __LookAgain()
            {
                if (work is null && __ChangeState(0, 2))
                {
                    ava_wake_sleeper(this);
                }
            }
        }

        // An object that one thread or task at a time can use. The state is 0 if it is free, 1 if someone has it, and
        // 2 if others may be in the queue as well. The inherited lock protects the queue.
        //
        // A lock that is not fair becomes free before the first in the queue goes on, so someone else can be faster.
        // That one then goes back to the front. A fair lock is handed over and does not become free in between.
        synchronized sealed class Lock<T> : __Shared
        {
            readonly T value;
            readonly LockKind kind;
            long owner;
            TaskGroup? ownerGroup;
            bool isUsedAsync;
            __LockWaiter? firstWaiter;
            __LockWaiter? lastWaiter;

            public Lock(Sendable<() -> T> create) : this(create, LockKind.Standard) { }

            public Lock(Sendable<() -> T> create, LockKind kind)
            {
                value = create();
                this.kind = kind;
            }

            public R With<R>(Sendable<(T) -> R> use) where R : ISendable
            {
                var thread = ava_thread_id();
                if (owner == thread)
                {
                    ava_panic_lock_held();
                }
                CheckGroup();
                if (!__ChangeState(0, 1))
                {
                    WaitUntilFree();
                }
                owner = thread;
                var result = use(value);
                owner = 0L;
                Release();
                return result;
            }

            // Everything that the function starts belongs to a group of its own, and the lock is held until that has
            // ended. This also tells who already holds the lock.
            public Task<R> WithAsync<R>(Sendable<(T) -> Task<R>> use) where R : ISendable
            {
                if (kind == LockKind.Spin)
                {
                    ava_panic_spin_async();
                }
                CheckGroup();
                AnnounceAsync();
                var result = Task<R>.__Create();
                var waiter = new __LockWaiter(result);
                var group = TaskGroup.__Create(result.__group);
                Task<R>? started = null;
                result.__Start(() =>
                {
                    if (started is Task<R> task)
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
                        if (group.__TryClose() is __Work member)
                        {
                            result.__WaitFor(member);
                            return;
                        }
                        ownerGroup = null;
                        Release();
                        result.__Follow(task);
                    }
                    else if (result.__group.__IsCanceled)
                    {
                        Withdraw(waiter);
                        group.__TryClose();
                        result.__Stop();
                    }
                    else if (TryTake(waiter))
                    {
                        ownerGroup = group;
                        var previous = ava_task_group();
                        ava_set_task_group(group);
                        var created = use(value);
                        ava_set_task_group(previous);
                        started = created;
                        result.__WaitFor(created);
                    }
                    else
                    {
                        result.__WaitForSignal();
                    }
                });
                return result;
            }

            void CheckGroup()
            {
                if (ownerGroup is TaskGroup group && group.__Contains(__Scheduler.__CurrentGroup()))
                {
                    ava_panic_lock_held();
                }
            }

            // From now on, threads that wait must let others run, because a paused task may have the lock.
            void AnnounceAsync()
            {
                if (!isUsedAsync)
                {
                    __Lock();
                    isUsedAsync = true;
                    var next = firstWaiter;
                    while (next is __LockWaiter waiter)
                    {
                        waiter.__LookAgain();
                        next = waiter.__next;
                    }
                    __Unlock();
                }
            }

            void WaitUntilFree()
            {
                var attempt = 0;
                while (kind == LockKind.Spin || (kind == LockKind.Standard && attempt < 100))
                {
                    if (__state == 0 && __ChangeState(0, 1))
                    {
                        return;
                    }
                    ava_spin(attempt);
                    attempt = attempt % 1024 + 1;
                }
                var waiter = new __LockWaiter(null);
                while (!TryTake(waiter))
                {
                    Sleep(waiter);
                }
            }

            void Sleep(__LockWaiter waiter)
            {
                var attempt = 0;
                while (attempt < 50 && waiter.__state == 0)
                {
                    ava_spin(attempt);
                    attempt = attempt + 1;
                }
                while (waiter.__state != 1)
                {
                    waiter.__ChangeState(2, 0);
                    if (isUsedAsync)
                    {
                        __Scheduler.__BeginBlocking();
                        __Sleep.__While0(waiter);
                        ava_pool_unblock();
                    }
                    else
                    {
                        __Sleep.__While0(waiter);
                    }
                }
            }

            // Returns whether the waiter now has the lock. If not, it is in the queue.
            bool TryTake(__LockWaiter waiter)
            {
                __Lock();
                var hasLock = waiter.__isGranted;
                while (!hasLock && !waiter.__isQueued)
                {
                    if (__state == 0)
                    {
                        hasLock = __ChangeState(0, HeldState());
                    }
                    else if (__state == 2 || __ChangeState(1, 2))
                    {
                        // One that was in the queue before goes to the front.
                        Enqueue(waiter, waiter.__state == 1);
                    }
                }
                __Unlock();
                return hasLock;
            }

            int HeldState()
            {
                if (firstWaiter is null)
                {
                    return 1;
                }
                return 2;
            }

            void Release()
            {
                if (__ChangeState(1, 0))
                {
                    return;
                }
                __Lock();
                var next = firstWaiter;
                if (next is __LockWaiter waiter)
                {
                    Unlink(waiter);
                }
                if (kind == LockKind.Fair && next is __LockWaiter heir)
                {
                    heir.__isGranted = true;
                    __state = HeldState();
                }
                else
                {
                    __state = 0;
                }
                __Unlock();
                if (next is __LockWaiter woken)
                {
                    woken.__GoOn();
                }
            }

            // For a task that no longer wants the lock, although it may just have got it or been told to take it.
            void Withdraw(__LockWaiter waiter)
            {
                __Lock();
                if (waiter.__isQueued)
                {
                    Unlink(waiter);
                }
                var hasLock = waiter.__isGranted;
                __LockWaiter? next = null;
                if (!hasLock && waiter.__state == 1 && firstWaiter is __LockWaiter first)
                {
                    // Someone else has to look after the queue: the first in it, or whoever has the lock now.
                    while (__state != 2 && !__ChangeState(1, 2))
                    {
                        if (__state == 0)
                        {
                            next = first;
                            Unlink(first);
                            break;
                        }
                    }
                }
                __Unlock();
                if (hasLock)
                {
                    Release();
                }
                if (next is __LockWaiter woken)
                {
                    woken.__GoOn();
                }
            }

            void Enqueue(__LockWaiter waiter, bool isFirst)
            {
                waiter.__state = 0;
                waiter.__isQueued = true;
                if (isFirst)
                {
                    waiter.__next = firstWaiter;
                    if (firstWaiter is __LockWaiter first)
                    {
                        first.__previous = waiter;
                    }
                    else
                    {
                        lastWaiter = waiter;
                    }
                    firstWaiter = waiter;
                    return;
                }
                waiter.__previous = lastWaiter;
                if (lastWaiter is __LockWaiter last)
                {
                    last.__next = waiter;
                }
                else
                {
                    firstWaiter = waiter;
                }
                lastWaiter = waiter;
            }

            void Unlink(__LockWaiter waiter)
            {
                if (waiter.__previous is __LockWaiter previous)
                {
                    previous.__next = waiter.__next;
                }
                else
                {
                    firstWaiter = waiter.__next;
                }
                if (waiter.__next is __LockWaiter next)
                {
                    next.__previous = waiter.__previous;
                }
                else
                {
                    lastWaiter = waiter.__previous;
                }
                waiter.__previous = null;
                waiter.__next = null;
                waiter.__isQueued = false;
            }
        }

        // Something that waits until a file descriptor can be read or written.
        synchronized sealed class __Watch
        {
            public readonly __Work __work;
            public readonly int __descriptor;
            public readonly int __wanted;
            public __Watch? __next;
            public bool __isAdded;
            public bool __isReady;

            public __Watch(__Work work, int descriptor, int wanted)
            {
                __work = work;
                __descriptor = descriptor;
                __wanted = wanted;
            }
        }

        // What tasks wait for at each file descriptor. In numbers that say what for, 1 is reading, 2 is writing, and 3 both.
        synchronized sealed class __Descriptors : __Shared
        {
            __Watch?[] watches = new __Watch?[16];
            int count;

            // Returns false if there is no need to wait.
            public bool __Add(__Watch watch)
            {
                __Lock();
                var descriptor = watch.__descriptor;
                if (!ava_pool_watch(descriptor, Combine(FindWanted(descriptor), watch.__wanted)))
                {
                    __Unlock();
                    return false;
                }
                if (descriptor >= watches.Length)
                {
                    var larger = new __Watch?[descriptor + watches.Length];
                    var index = 0;
                    while (index < watches.Length)
                    {
                        larger[index] = watches[index];
                        index = index + 1;
                    }
                    watches = larger;
                }
                watch.__isAdded = true;
                watch.__next = watches[descriptor];
                watches[descriptor] = watch;
                count = count + 1;
                if (count == 1)
                {
                    __Scheduler.__SetWatching(true);
                }
                __Unlock();
                return true;
            }

            public void __Remove(__Watch watch)
            {
                __Lock();
                if (watch.__isAdded && !watch.__isReady)
                {
                    var rest = watches[watch.__descriptor];
                    watches[watch.__descriptor] = null;
                    while (rest is __Watch next)
                    {
                        rest = next.__next;
                        if (next != watch)
                        {
                            next.__next = watches[watch.__descriptor];
                            watches[watch.__descriptor] = next;
                        }
                    }
                    CountRemoved();
                }
                __Unlock();
            }

            public void __HandleEvents()
            {
                if (count != 0)
                {
                    var event = ava_pool_next_event(true);
                    while (event >= 0L)
                    {
                        Handle((int)(event / 4L), (int)(event % 4L));
                        event = ava_pool_next_event(false);
                    }
                }
            }

            void Handle(int descriptor, int ready)
            {
                __Lock();
                if (descriptor < watches.Length)
                {
                    WakeReady(descriptor, ready);
                    var wanted = FindWanted(descriptor);
                    if (wanted != 0 && !ava_pool_watch(descriptor, wanted))
                    {
                        WakeReady(descriptor, 3);
                    }
                }
                __Unlock();
            }

            void WakeReady(int descriptor, int ready)
            {
                var rest = watches[descriptor];
                watches[descriptor] = null;
                while (rest is __Watch next)
                {
                    rest = next.__next;
                    if (ready == 3 || next.__wanted == ready)
                    {
                        next.__isReady = true;
                        CountRemoved();
                        next.__work.__Signal(false);
                    }
                    else
                    {
                        next.__next = watches[descriptor];
                        watches[descriptor] = next;
                    }
                }
            }

            void CountRemoved()
            {
                count = count - 1;
                if (count == 0)
                {
                    __Scheduler.__SetWatching(false);
                }
            }

            int FindWanted(int descriptor)
            {
                var wanted = 0;
                if (descriptor >= 0 && descriptor < watches.Length)
                {
                    var next = watches[descriptor];
                    while (next is __Watch watch)
                    {
                        wanted = Combine(wanted, watch.__wanted);
                        next = watch.__next;
                    }
                }
                return wanted;
            }

            static int Combine(int left, int right)
            {
                if (left == 0 || left == right)
                {
                    return right;
                }
                return 3;
            }
        }

        // Something that waits until it can be sent or received.
        synchronized sealed class __Transfer<T> where T : ISendable
        {
            public readonly __Work __work;
            public Option<T> __value;
            public bool __isDone;
            public bool __isAccepted;
            public __Transfer<T>? __previous;
            public __Transfer<T>? __next;

            public __Transfer(__Work work, Option<T> value)
            {
                __work = work;
                __value = value;
            }
        }

        synchronized sealed class Channel<T> : __Shared where T : ISendable
        {
            // Those from 'first' on hold values. After the last one comes the first.
            readonly Option<T>[] items;
            int first;
            int count;
            bool isClosed;

            // Either senders, while all items are in use, or receivers, while none are.
            __Transfer<T>? firstWaiting;
            __Transfer<T>? lastWaiting;

            public Channel(int capacity)
            {
                if (capacity < 1)
                {
                    panic();
                }
                items = new Option<T>[capacity](index => None);
            }

            // Whether the channel took the value, which it does not once it is closed.
            public Task<bool> Send(T value)
            {
                var task = Task<bool>.__Create();
                if (task.__group.__IsCanceled)
                {
                    task.__Stop();
                    return task;
                }
                __Lock();
                if (isClosed)
                {
                    __Unlock();
                    task.__Complete(false);
                    return task;
                }
                if (count == items.Length)
                {
                    var transfer = new __Transfer<T>(task, Some(value));
                    Append(transfer);
                    __Unlock();
                    task.__Start(() =>
                    {
                        if (MustWait(transfer))
                        {
                            task.__WaitForSignal();
                        }
                        else if (transfer.__isDone)
                        {
                            task.__Complete(transfer.__isAccepted);
                        }
                        else
                        {
                            task.__Stop();
                        }
                    });
                    return task;
                }
                if (firstWaiting is __Transfer<T> receiver)
                {
                    Unlink(receiver);
                    receiver.__value = Some(value);
                    receiver.__isDone = true;
                    __Unlock();
                    receiver.__work.__Signal(true);
                }
                else
                {
                    Put(Some(value));
                    __Unlock();
                }
                task.__Complete(true);
                return task;
            }

            // The next value, or None once the channel is closed and empty.
            public Task<Option<T>> Receive()
            {
                var task = Task<Option<T>>.__Create();
                if (task.__group.__IsCanceled)
                {
                    task.__Stop();
                    return task;
                }
                __Lock();
                if (count == 0 && !isClosed)
                {
                    var transfer = new __Transfer<T>(task, None);
                    Append(transfer);
                    __Unlock();
                    task.__Start(() =>
                    {
                        if (MustWait(transfer))
                        {
                            task.__WaitForSignal();
                        }
                        else if (transfer.__isDone)
                        {
                            task.__Complete(transfer.__value);
                        }
                        else
                        {
                            task.__Stop();
                        }
                    });
                    return task;
                }
                if (count == 0)
                {
                    __Unlock();
                    task.__Complete(None);
                    return task;
                }
                var value = items[first];
                items[first] = None;
                first = (first + 1) % items.Length;
                count = count - 1;
                if (firstWaiting is __Transfer<T> sender)
                {
                    Unlink(sender);
                    Put(sender.__value);
                    sender.__isAccepted = true;
                    sender.__isDone = true;
                    __Unlock();
                    sender.__work.__Signal(true);
                }
                else
                {
                    __Unlock();
                }
                task.__Complete(value);
                return task;
            }

            // Values that are in the channel can still be received.
            public void Close()
            {
                __Lock();
                isClosed = true;
                while (firstWaiting is __Transfer<T> transfer)
                {
                    Unlink(transfer);
                    transfer.__isDone = true;
                    transfer.__work.__Signal(true);
                }
                __Unlock();
            }

            // Withdraws the transfer if its task is canceled.
            bool MustWait(__Transfer<T> transfer)
            {
                if (transfer.__isDone)
                {
                    return false;
                }
                if (!transfer.__work.__group.__IsCanceled)
                {
                    return true;
                }
                __Lock();
                if (!transfer.__isDone)
                {
                    Unlink(transfer);
                }
                __Unlock();
                return false;
            }

            void Put(Option<T> value)
            {
                var index = (int)(((long)first + (long)count) % (long)items.Length);
                items[index] = value;
                count = count + 1;
            }

            void Append(__Transfer<T> transfer)
            {
                transfer.__previous = lastWaiting;
                if (lastWaiting is __Transfer<T> last)
                {
                    last.__next = transfer;
                }
                else
                {
                    firstWaiting = transfer;
                }
                lastWaiting = transfer;
            }

            void Unlink(__Transfer<T> transfer)
            {
                if (transfer.__previous is __Transfer<T> previous)
                {
                    previous.__next = transfer.__next;
                }
                else
                {
                    firstWaiting = transfer.__next;
                }
                if (transfer.__next is __Transfer<T> next)
                {
                    next.__previous = transfer.__previous;
                }
                else
                {
                    lastWaiting = transfer.__previous;
                }
                transfer.__previous = null;
                transfer.__next = null;
            }
        }

        synchronized sealed class AtomicInt
        {
            int value;

            public AtomicInt(int value) => this.value = value;

            public int Load() => value;
            public void Store(int value)
            {
                ava_atomic_exchange(this, 16, value);
            }

            // Returns the new value.
            public int Add(int amount)
            {
                while (true)
                {
                    var current = value;
                    var sum = current + amount;
                    if (ava_atomic_compare_exchange(this, 16, current, sum))
                    {
                        return sum;
                    }
                }
            }

            public bool CompareExchange(int expected, int value) => ava_atomic_compare_exchange(this, 16, expected, value);
        }

        synchronized sealed class AtomicLong
        {
            long value;

            public AtomicLong(long value) => this.value = value;

            public long Load() => value;
            public void Store(long value)
            {
                ava_atomic_exchange_long(this, 16, value);
            }

            // Returns the new value.
            public long Add(long amount)
            {
                while (true)
                {
                    var current = value;
                    var sum = current + amount;
                    if (ava_atomic_compare_exchange_long(this, 16, current, sum))
                    {
                        return sum;
                    }
                }
            }

            public bool CompareExchange(long expected, long value) => ava_atomic_compare_exchange_long(this, 16, expected, value);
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
        ["ava_spin"] = AvaType.Unit,
        ["ava_atomic_exchange"] = AvaType.Int,
        ["ava_atomic_exchange_long"] = AvaType.Long,
        ["ava_atomic_compare_exchange"] = AvaType.Bool,
        ["ava_atomic_compare_exchange_long"] = AvaType.Bool,
        ["ava_wake_sleeper"] = AvaType.Unit,
        ["ava_pool_unblock"] = AvaType.Unit,
        ["ava_thread_id"] = AvaType.Long,
        ["ava_pool_has_place"] = AvaType.Bool,
        ["ava_pool_initialize"] = AvaType.Int,
        ["ava_pool_watch"] = AvaType.Bool,
        ["ava_pool_next_event"] = AvaType.Long,
        ["ava_pool_index"] = AvaType.Int,
        ["ava_pool_wake_main"] = AvaType.Unit,
        ["ava_set_task_group"] = AvaType.Unit,
        ["ava_panic_closed_group"] = AvaType.Unit,
        ["ava_panic_spin_async"] = AvaType.Unit,
        ["ava_panic_lock_held"] = AvaType.Unit,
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

    /// <summary>The library's main namespace, which every file imports (D189).</summary>
    public const string Namespace = "Ava";

    /// <summary>
    /// Everything here counts as being at the start of the program, where no name of its own can be. This
    /// also tells apart which names are the library's.
    /// </summary>
    public const int Position = 0;

    private static readonly Dictionary<string, string> Namespaces = new(StringComparer.Ordinal)
    {
        ["Memory"] = "Ava.Memory",
        ["Arena"] = "Ava.Memory",
        ["Lock"] = "Ava.Threading",
        ["LockKind"] = "Ava.Threading",
        ["Channel"] = "Ava.Threading",
        ["AtomicInt"] = "Ava.Threading",
        ["AtomicLong"] = "Ava.Threading",
    };

    private static readonly IReadOnlyList<TypeDeclarationSyntax> Declarations =
        Parser.Parse(Lexer.Tokenize(Source).Select(token => token with { Position = Position, Text = token.Text.Replace("__", "$", StringComparison.Ordinal) }).ToArray(), isLibrary: true).Types
        .Select(type => type with { Namespace = Namespaces.GetValueOrDefault(type.Name, Namespace) })
        .ToArray();

    public static SourceFile File { get; } = new(
        Namespace, Position, Namespaces.Values.Distinct().Select(name => new UsingSyntax(null, name, Position)).ToArray(), Declarations, UsesTasks: false);

    public static bool Declares(TypeDefinition definition) => Declarations.Contains(definition.Syntax);
}
