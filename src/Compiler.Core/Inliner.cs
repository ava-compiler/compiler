namespace Ava.Compiler;

/// <summary>Puts the code of functions in place of calls of them.</summary>
internal static class Inliner
{
    /// <summary>
    /// Replaces the chosen calls. The values that these gave become phis, and each block with such calls is divided,
    /// so that other passes have to clean up afterwards.
    /// </summary>
    /// <param name="choose">The function whose code to use for a call, or null to keep the call.</param>
    public static MirFunction Run(MirFunction function, Func<MirCall, MirFunction?> choose, InlinedLocations locations)
    {
        // A call that a panic follows is not worth it.
        var chosen = new Dictionary<MirCall, MirFunction>(ReferenceEqualityComparer.Instance);
        foreach (var call in function.Blocks
                     .Where(block => block.Terminator is not MirUnreachable)
                     .SelectMany(block => block.Instructions)
                     .Select(located => located.Instruction)
                     .OfType<MirCall>())
        {
            if (choose(call) is { } called)
                chosen.Add(call, called);
        }
        return chosen.Count == 0 ? function : new Caller(function, chosen, locations).Build();
    }

    /// <summary>
    /// Whether the function's code can be part of another one. C functions have wrappers that the collector knows, and
    /// an async function is called again and again to go on where it paused.
    /// </summary>
    public static bool CanInline(MirFunction function) =>
        !function.IsCallback && !function.IsKept && function.Pauses.Count == 0 &&
        function.Blocks.Any(block => block.Terminator is MirReturn) &&
        !function.Blocks.SelectMany(block => block.Instructions).Any(located =>
            located.Instruction is MirCall call && (call.Foreign != ForeignCall.None || call.Symbol == function.Symbol));

    private sealed class Caller(MirFunction function, IReadOnlyDictionary<MirCall, MirFunction> chosen, InlinedLocations locations)
    {
        private readonly List<MirBasicBlock> blocks = [];

        // The last part of each divided block, which is where its successors now come from.
        private readonly Dictionary<int, int> lastParts = [];
        private int nextValue = function.NextValue;
        private int nextBlock = function.Blocks.Max(block => block.Id) + 1;

        public MirFunction Build()
        {
            var firstAdded = nextBlock;
            foreach (var block in function.Blocks)
                AddBlock(block);

            // The added blocks already name the right part.
            return function with { Blocks = [.. blocks.Select(block => block.Id < firstAdded ? RenamePredecessors(block) : block)] };
        }

        private void AddBlock(MirBasicBlock block)
        {
            var part = block with { Instructions = [] };
            var instructions = new List<LocatedMirInstruction>();
            foreach (var located in block.Instructions)
            {
                if (located.Instruction is not MirCall call || !chosen.TryGetValue(call, out var called))
                {
                    instructions.Add(located);
                    continue;
                }
                var next = nextBlock++;
                var place = blocks.Count;
                var (entry, returns) = AddCode(called, call, located.SourceOffset, part.Id, next);
                blocks.Insert(place, part with { Instructions = instructions, Terminator = new MirGoto(entry), TerminatorOffset = located.SourceOffset });
                var phis = call.ReturnType.Leaves.Select((leaf, index) => new MirPhi(
                    call.Destinations[index], leaf.Type, returns.ToDictionary(item => item.Block, item => item.Values[index])));
                part = block with { Id = next, Phis = [.. phis], Predecessors = [.. returns.Select(item => item.Block)] };
                instructions = [];
            }
            blocks.Add(part with { Instructions = instructions });
            if (part.Id != block.Id)
                lastParts.Add(block.Id, part.Id);
        }

        /// <summary>Adds the blocks of the called function with numbers of their own, which go to the next block instead of returning.</summary>
        private (int Entry, List<(int Block, IReadOnlyList<int> Values)> Returns) AddCode(MirFunction called, MirCall call, int location, int caller, int next)
        {
            IEnumerable<int> arguments = call.Arguments.SelectMany(argument => argument.Values);
            if (called.Dictionary is not null)
                arguments = arguments.Append(call.Hidden!.Value);
            var values = arguments.Index().ToDictionary(item => item.Index, item => item.Item);
            var numbers = called.Blocks.ToDictionary(block => block.Id, _ => nextBlock++);
            var returns = new List<(int, IReadOnlyList<int>)>();
            foreach (var block in called.Blocks)
            {
                var isEntry = block == called.Blocks[0];
                IEnumerable<LocatedMirInstruction> instructions = block.Instructions;

                // That is for recursion, in which the caller now takes the part of the called function.
                if (isEntry && StartsWithSafepoint(block))
                    instructions = instructions.Skip(1);
                var terminator = block.Terminator switch
                {
                    MirGoto jump => new MirGoto(numbers[jump.Target]),
                    MirBranch branch => new MirBranch(Rename(branch.Condition), numbers[branch.TrueTarget], numbers[branch.FalseTarget]),
                    MirReturn => new MirGoto(next),
                    var other => other,
                };
                if (block.Terminator is MirReturn result)
                    returns.Add((numbers[block.Id], [.. result.Values.Select(Rename)]));
                blocks.Add(new MirBasicBlock(
                    numbers[block.Id],
                    [.. block.Phis.Select(phi => new MirPhi(
                        Rename(phi.Destination), phi.Type, phi.Sources.ToDictionary(source => numbers[source.Key], source => Rename(source.Value))))],
                    [.. instructions.Select(located => new LocatedMirInstruction(
                        MirValues.ReplaceDefinitions(MirValues.ReplaceUses(located.Instruction, Rename), Rename), Move(located.SourceOffset)))],
                    isEntry ? [caller] : [.. block.Predecessors.Select(predecessor => numbers[predecessor])],
                    terminator,
                    Move(block.TerminatorOffset)));
            }
            return (numbers[called.Blocks[0].Id], returns);

            int Rename(int value)
            {
                if (!values.TryGetValue(value, out var renamed))
                    values.Add(value, renamed = nextValue++);
                return renamed;
            }

            // Code that already was put in place of a call in the called function now has one more call around it.
            int Move(int place) => locations.CallOf(place) is var (inner, name)
                ? locations.Add(locations.OffsetOf(place), Move(inner), name)
                : locations.Add(place, location, called.Symbol);
        }

        private MirBasicBlock RenamePredecessors(MirBasicBlock block) => block with
        {
            Predecessors = [.. block.Predecessors.Select(FindLastPart)],
            Phis = [.. block.Phis.Select(phi => phi with { Sources = phi.Sources.ToDictionary(source => FindLastPart(source.Key), source => source.Value) })],
        };

        private int FindLastPart(int block) => lastParts.GetValueOrDefault(block, block);
    }

    /// <summary>Whether the block, the first one of a function, has the safepoint that recursion needs.</summary>
    public static bool StartsWithSafepoint(MirBasicBlock entry) => entry.Instructions is [{ Instruction: MirSafepoint }, ..];
}
