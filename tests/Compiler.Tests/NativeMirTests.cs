using System.Globalization;
using System.Text;

namespace Ava.Compiler.Tests;

/// <summary>
/// Runs machine code of random functions, with many and with few registers, and compares what it does with what the
/// functions mean. This finds mistakes of instruction selection and register allocation.
/// </summary>
internal static class NativeMirTests
{
    private static readonly PhysicalRegister[][] RegisterSets =
    [
        [.. RegisterAllocator.AllRegisters],
        [PhysicalRegister.Rsi, PhysicalRegister.Rdi, PhysicalRegister.Rcx, PhysicalRegister.Rbx, PhysicalRegister.R12],
        [PhysicalRegister.Rax, PhysicalRegister.Rcx, PhysicalRegister.Rdx, PhysicalRegister.Rbx],
        [PhysicalRegister.Rcx, PhysicalRegister.Rbx],
        [],
    ];

    // Stands in for the runtime. Its functions change every register that they may change, and panics go back to main.
    // An array is one of twelve places whose number is the array's length.
    private const string Driver = """
        #include <setjmp.h>
        #include <stdio.h>
        #include <string.h>
        #define ARRAY_SIZE 128
        char arrays[12][ARRAY_SIZE];
        unsigned ava_safepoint_requested;
        unsigned char *ava_cards;
        static jmp_buf end;
        static int seen;
        void record(int first, int second) {
            printf(" %d,%d", first, second);
            seen++;
            for (int array = 0; array < 12; array++) arrays[array][16] += seen;
        }
        static void panic(void) { longjmp(end, 1); }
        void ava_panic(void) { panic(); }
        void ava_panic_overflow(void) { panic(); }
        void ava_panic_remainder_by_zero(void) { panic(); }
        void ava_panic_index_out_of_range(void) { panic(); }
        void ava_panic_no_enum_member(void) { panic(); }
        void ava_panic_shift_count(void) { panic(); }
        void ava_set_arguments(void) {}
        void ava_thread_register(void) {}
        void ava_thread_enter(void) {}
        void ava_allocate_object(void) {}
        void too_long(void) { printf(" too long"); panic(); }
        int invoke(void (*function)(void *, int, int, unsigned, long), void *array, int a, int b, unsigned c, long d);
        __asm__(
            ".intel_syntax noprefix\n"
            ".globl F\nF:\n push rbp\n mov rbp, rsp\n call record\n mov eax, 0x7fffffff\n movq xmm0, rax\n"
            " mov rcx, -5\n mov rdx, rcx\n mov rsi, rcx\n mov rdi, rcx\n mov r8, rcx\n mov r9, rcx\n mov r10, rcx\n mov r11, rcx\n"
            " leave\n ret\n"
            ".globl ava_safepoint\nava_safepoint:\n mov r11, -7\n movq xmm15, r11\n movq xmm14, r11\n ret\n"
            ".globl ava_allocate_array\nava_allocate_array:\n cmp rax, 12\n jae too_long\n shl rax, 7\n lea r11, arrays[rip]\n add rax, r11\n mov r11, -9\n ret\n"
            // Returns whether the function kept what it must.
            ".globl invoke\ninvoke:\n push rbp\n push rbx\n push r12\n push r13\n push r14\n push r15\n sub rsp, 8\n"
            " mov rax, rdi\n mov rdi, rsi\n mov esi, edx\n mov edx, ecx\n mov ecx, r8d\n mov r8, r9\n"
            " mov ebx, 101\n mov r12d, 102\n mov r13d, 103\n mov r14d, 104\n mov r15d, 105\n"
            " call rax\n"
            " xor ebx, 101\n xor r12d, 102\n xor r13d, 103\n xor r14d, 104\n xor r15d, 105\n"
            " or ebx, r12d\n or ebx, r13d\n or ebx, r14d\n or ebx, r15d\n xor eax, eax\n test ebx, ebx\n sete al\n"
            " add rsp, 8\n pop r15\n pop r14\n pop r13\n pop r12\n pop rbx\n pop rbp\n ret\n"
            ".att_syntax prefix\n");
        static void run(const char *name, void (*function)(void *, int, int, unsigned, long), int array, int a, int b, unsigned c, long d) {
            memset(arrays, 0, sizeof arrays);
            for (int length = 0; length < 12; length++) arrays[length][12] = (char)length;
            seen = 0;
            ava_safepoint_requested = b & 1;
            printf("%s:", name);
            if (setjmp(end)) printf(" panic");
            else printf(invoke(function, arrays[array], a, b, c, d) ? " return" : " changed a register");
            unsigned sum = 17;
            for (int length = 0; length < 12; length++)
                for (int index = 16; index < 32; index++)
                    sum = sum * 31 + (unsigned char)arrays[length][index];
            printf(" %u\n", sum);
        }

        """;

    public static readonly (string Name, Action Body)[] All =
    [
        ("native code: random functions", () => Compare(firstSeed: 1, count: 1500)),
    ];

    private static void Compare(int firstSeed, int count)
    {
        var functions = new List<MirFunction>();
        var driver = new StringBuilder(Driver);
        var main = new StringBuilder("int main(void) {\nsetvbuf(stdout, NULL, _IOLBF, 0);\n");
        var expected = new List<string>();
        AvaType[] parameters = [new ArrayType(AvaType.Int), AvaType.Int, AvaType.Int, AvaType.UInt, AvaType.Long];
        for (var seed = firstSeed; seed < firstSeed + count; seed++)
        {
            var (blocks, runs) = RandomMir.CreateNative(seed);
            if (runs.Count == 0)
                continue;
            var symbol = $"Random_{seed}";
            functions.Add(new MirFunction(symbol, parameters, null, AvaType.Unit, blocks, 0));
            driver.AppendLine(CultureInfo.InvariantCulture, $"void {symbol}(void *, int, int, unsigned, long);");
            foreach (var (inputs, output) in runs)
            {
                main.AppendLine(CultureInfo.InvariantCulture,
                    $"run(\"{symbol}\", {symbol}, {inputs[0]}, {(uint)inputs[1]}u, {(uint)inputs[2]}u, {(uint)inputs[3]}u, (long){inputs[4]}ul);");
                expected.Add($"{symbol}: {output}");
            }
        }
        Assert.True(expected.Count > count, $"Only {expected.Count} runs came to an end.");

        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var driverPath = Path.Combine(directory, "driver.c");
            var assemblyPath = Path.Combine(directory, "random.s");
            var executablePath = Path.Combine(directory, "random");
            File.WriteAllText(driverPath, driver.Append(main).AppendLine("}").ToString());
            var program = new MirProgram(functions, [], [], new ObjectTypeTable(), new RuntimeTables(), new InlinedLocations(), new Dictionary<string, string>(), functions[0].Symbol, false);
            foreach (var registers in RegisterSets)
            {
                var assembly = X86AssemblyEmitter.Emit(program, new SourceSet([new SourceText("random.ava", "")]), registers)
                    .Replace(".globl main", $".globl {string.Join(", ", functions.Select(function => function.Symbol))}", StringComparison.Ordinal);
                File.WriteAllText(assemblyPath, assembly);
                Assert.Equal(0, Program.Run("cc", ["-w", driverPath, assemblyPath, "-o", executablePath]).ExitCode, "Native build failed.");
                var (exitCode, _) = Program.Run("sh", ["-c", $"'{executablePath}' > '{executablePath}.txt'"]);
                var actual = File.ReadAllLines($"{executablePath}.txt");
                for (var index = 0; index < Math.Max(expected.Count, actual.Length); index++)
                {
                    var (wanted, found) = (expected.ElementAtOrDefault(index) ?? "nothing", actual.ElementAtOrDefault(index) ?? "nothing");
                    Assert.Equal(wanted, found, $"Run {index} with {registers.Length} registers, exit code {exitCode}: expected '{wanted}', got '{found}'.");
                }
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
