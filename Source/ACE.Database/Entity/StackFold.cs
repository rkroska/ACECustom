using System.Collections.Generic;

namespace ACE.Database.Entity
{
    /// <summary>
    /// One fold of stacks into another stack, for ShardDatabase.FoldStacks (item bounties at login, 2026-12-05): the target as
    /// it was read (its container and stack size), what its StackSize, EncumbranceVal and Value become, and the stacks folded
    /// into it - deleted - each as it was read. NewSize is the target's size and its sources' sizes together.
    /// </summary>
    public sealed record StackFold(uint TargetId, uint TargetContainer, int TargetSize, int NewSize, int NewBurden, int NewValue,
        IReadOnlyList<StackFoldSource> Sources);

    /// <summary>A stack folded into a StackFold's target, as it was read: its container and its stack size.</summary>
    public readonly record struct StackFoldSource(uint Id, uint Container, int Size);
}
