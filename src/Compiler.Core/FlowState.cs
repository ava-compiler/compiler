namespace Ava.Compiler;

/// <summary>Names a local, or a readonly field reached from a local through readonly fields only.</summary>
internal readonly record struct StablePath(int VariableId, string Fields);

/// <summary>What a condition proves when it has a certain result.</summary>
internal sealed record FlowFacts(IReadOnlyCollection<StablePath> NonNull, IReadOnlyCollection<VariableSymbol> Assigned)
{
    public static readonly FlowFacts Nothing = new([], []);

    public FlowFacts And(FlowFacts other) =>
        new(NonNull.Union(other.NonNull).ToArray(), Assigned.Union(other.Assigned).ToArray());

    public FlowFacts Or(FlowFacts other) =>
        new(NonNull.Intersect(other.NonNull).ToArray(), Assigned.Intersect(other.Assigned).ToArray());
}

/// <summary>What is known at one point in a function.</summary>
internal sealed class FlowState
{
    private HashSet<(int VariableId, int Leaf)> assigned = new();
    private HashSet<StablePath> nonNull = new();

    public bool CanContinue { get; set; } = true;

    public FlowState Clone() => new() { assigned = [.. assigned], nonNull = [.. nonNull], CanContinue = CanContinue };

    /// <summary>Assignment is tracked per scalar, so a struct can be initialized one field at a time.</summary>
    public void Assign(int variableId, int firstLeaf, AvaType type)
    {
        for (var leaf = 0; leaf < type.Leaves.Count; leaf++)
            assigned.Add((variableId, firstLeaf + leaf));
    }

    public bool IsAssigned(int variableId, int firstLeaf, AvaType type) =>
        Enumerable.Range(firstLeaf, type.Leaves.Count).All(leaf => assigned.Contains((variableId, leaf)));

    public bool IsNonNull(StablePath path) => nonNull.Contains(path);

    public void AddNonNull(IEnumerable<StablePath> paths) => nonNull.UnionWith(paths);

    public void Add(FlowFacts facts)
    {
        AddNonNull(facts.NonNull);
        foreach (var variable in facts.Assigned)
            Assign(variable.Id, 0, variable.Type);
    }

    /// <summary>Drops null facts about a local, and everything reached from it, when it is reassigned.</summary>
    public void ForgetNullState(int variableId) => nonNull.RemoveWhere(path => path.VariableId == variableId);

    /// <summary>Drops null facts about fields, but keeps those about locals.</summary>
    public void ForgetFields() => nonNull.RemoveWhere(path => path.Fields.Length != 0);

    /// <summary>Continues from whichever of the given states are reachable, keeping what holds in all of them.</summary>
    public void ReplaceWithMerged(IEnumerable<FlowState> states)
    {
        var reachable = states.Where(state => state.CanContinue).ToArray();
        CanContinue = reachable.Length != 0;
        if (!CanContinue)
            return;
        var merged = reachable[0].Clone();
        foreach (var state in reachable.Skip(1))
        {
            merged.assigned.IntersectWith(state.assigned);
            merged.nonNull.IntersectWith(state.nonNull);
        }
        assigned = merged.assigned;
        nonNull = merged.nonNull;
    }
}
