namespace Ava.Compiler;

/// <summary>
/// Replaces loads of constant data by what they give: slots of dictionaries, the type index of objects that the function
/// creates itself, and the results of type tests. Dispatched calls that can only reach one function then call it
/// directly. Loads that this makes useless are left for <see cref="DeadCode"/>.
/// </summary>
internal static class Devirtualization
{
    /// <summary>Returns the same function if there is nothing to improve.</summary>
    public static MirFunction Run(MirFunction function, ProgramFacts facts)
    {
        var result = new Resolver(function, facts).Run();
        MirVerifier.Check(result.Blocks, new Optimizer.Context(result.Pauses, result.ParameterCount), nameof(Devirtualization));
        return result;
    }

    /// <summary>The type index of an object: a number if it is known, and otherwise the value that holds it.</summary>
    private readonly record struct TypeIndex(ulong? Number, int? Value);

    private sealed class Resolver(MirFunction function, ProgramFacts facts)
    {
        // What is known about values. Each block comes after those that dominate it, so what an instruction uses is already here.
        private readonly Dictionary<int, ulong> numbers = [];
        private readonly Dictionary<int, string> labels = [];
        private readonly Dictionary<int, TypeIndex> objects = [];
        private readonly Dictionary<int, DispatchTarget> targets = [];
        private int nextValue = function.NextValue;
        private bool changed;

        public MirFunction Run()
        {
            var blocks = function.Blocks.ToDictionary(block => block.Id);
            foreach (var id in new Dominators(function.Blocks).Order)
                blocks[id] = Rewrite(blocks[id]);
            return changed ? function with { Blocks = [.. function.Blocks.Select(block => blocks[block.Id])] } : function;
        }

        private MirBasicBlock Rewrite(MirBasicBlock block)
        {
            foreach (var phi in block.Phis)
                LearnFrom(phi);
            var instructions = new List<LocatedMirInstruction>(block.Instructions.Count);
            foreach (var located in block.Instructions)
            {
                var instruction = located.Instruction;
                if (instruction is MirLoad load)
                {
                    instruction = Resolve(load);
                }
                else if (instruction is MirCall { Symbol: null, Hidden: int address } call && targets.TryGetValue(address, out var target))
                {
                    int? dictionary = null;
                    if (target.Dictionary is { } label)
                    {
                        dictionary = nextValue++;
                        instructions.Add(located with { Instruction = new MirSymbolAddress(dictionary.Value, label, ScalarType.Long) });
                    }
                    instruction = call with { Symbol = target.Symbol, Hidden = dictionary };
                }
                else if (instruction is MirCall { Symbol: { } symbol, Hidden: not null } direct && facts.Unshared.Contains(symbol))
                {
                    instruction = direct with { Hidden = null };
                }
                changed |= !ReferenceEquals(instruction, located.Instruction);
                LearnFrom(instruction);
                instructions.Add(located with { Instruction = instruction });
            }
            return block with { Instructions = instructions };
        }

        /// <summary>A phi of objects with the same type index has it too. What a loop passes back is not known yet.</summary>
        private void LearnFrom(MirPhi phi)
        {
            TypeIndex? common = null;
            foreach (var source in phi.Sources.Values)
            {
                if (!objects.TryGetValue(source, out var typeIndex) || (common is not null && common != typeIndex))
                    return;
                common = typeIndex;
            }
            if (common is { } same)
                objects.Add(phi.Destination, same);
        }

        private void LearnFrom(MirInstruction instruction)
        {
            switch (instruction)
            {
                case MirConstant { Type: ScalarType.Long } constant:
                    numbers.Add(constant.Destination, constant.Value);
                    break;
                case MirSymbolAddress { Type: ScalarType.Reference } text:
                    objects.Add(text.Destination, new TypeIndex(ObjectTypeTable.StringIndex, null));
                    break;
                case MirSymbolAddress address:
                    labels.Add(address.Destination, address.Symbol);
                    break;
                case MirAllocateObject allocation:
                    objects.Add(allocation.Destination, Describe(allocation.TypeIndex));
                    break;
                case MirAllocateArray allocation:
                    objects.Add(allocation.Destination, Describe(allocation.TypeIndex));
                    break;
            }
        }

        private TypeIndex Describe(int value) => numbers.TryGetValue(value, out var number) ? new TypeIndex(number, null) : new TypeIndex(null, value);

        /// <summary>Returns what gives the same value without reading memory, or the load itself.</summary>
        private MirInstruction Resolve(MirLoad load)
        {
            var address = load.Address;
            if (address is { Index: null, Displacement: 0 } && objects.TryGetValue(address.Base, out var typeIndex))
            {
                // Copy propagation removes the conversion, which changes nothing.
                return typeIndex.Value is int value
                    ? new MirConversion(load.Destination, value, ScalarType.Long, ScalarType.Long)
                    : new MirConstant(load.Destination, typeIndex.Number!.Value, load.Type);
            }
            if (!labels.TryGetValue(address.Base, out var label))
                return load;

            var offset = FindOffset(address);
            if (facts.Dictionaries.TryGetValue(label, out var slots) && offset is long position)
            {
                var slot = slots[checked((int)(position / 8))];
                return slot.Label is null
                    ? new MirConstant(load.Destination, slot.Number, load.Type)
                    : new MirSymbolAddress(load.Destination, slot.Label, load.Type);
            }
            if (facts.TypeTests.TryGetValue(label, out var matches) && (offset is not null || matches.Count == 0))
                return new MirConstant(load.Destination, offset is long index && matches.Contains((int)index) ? 1UL : 0, load.Type);
            if (facts.Dispatch.TryGetValue(label, out var row) && FindTarget(row, offset / 8) is { } target)
                targets.Add(load.Destination, target);
            return load;
        }

        private long? FindOffset(MirAddress address)
        {
            if (address.Index is not int index)
                return address.Displacement;
            return numbers.TryGetValue(index, out var number) ? (long)number * address.Scale + address.Displacement : null;
        }

        /// <summary>
        /// A known type can be missing from the row where the code cannot be reached, such as after a failed type test.
        /// </summary>
        private static DispatchTarget? FindTarget(IReadOnlyDictionary<int, DispatchTarget> row, long? typeIndex)
        {
            if (typeIndex is long index && row.TryGetValue((int)index, out var target))
                return target;
            if (row.Count == 0)
                return null;
            var first = row.Values.First();
            return row.Values.All(other => other == first) ? first : null;
        }
    }
}
