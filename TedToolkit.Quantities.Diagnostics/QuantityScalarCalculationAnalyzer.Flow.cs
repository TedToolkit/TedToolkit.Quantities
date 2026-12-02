// -----------------------------------------------------------------------
// <copyright file="QuantityScalarCalculationAnalyzer.Flow.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace TedToolkit.Quantities.Diagnostics;

public sealed partial class QuantityScalarCalculationAnalyzer
{
    private static void AnalyzeBlock(OperationBlockAnalysisContext context, WellKnownSymbols symbols)
    {
        foreach (var block in context.OperationBlocks)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var cfg = context.GetControlFlowGraph(block);
            AnalyzeControlFlowGraph(cfg, context, symbols, initialState: null);
        }
    }

    private static void AnalyzeControlFlowGraph(
        ControlFlowGraph cfg,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<object, ITypeSymbol>? initialState)
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        var blocks = cfg.Blocks;
        if (blocks.Length == 0)
        {
            return;
        }

        var tryToCatchOrdinals = BuildTryToCatchMap(cfg.Root);
        var entryStates = new Dictionary<object, ITypeSymbol>?[blocks.Length];
        entryStates[0] = initialState is not null ? CloneState(initialState) : CreateState();

        var captureTargets = new Dictionary<CaptureId, ISymbol>();
        var finallyExitTargets = new Dictionary<ControlFlowRegion, HashSet<int>>();
        var worklist = new Queue<int>();
        var inQueue = new bool[blocks.Length];
        Enqueue(0, worklist, inQueue);

        while (worklist.Count > 0)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var ordinal = worklist.Dequeue();
            inQueue[ordinal] = false;

            var block = blocks[ordinal];
            var entryState = entryStates[ordinal];
            if (!block.IsReachable || entryState is null)
            {
                continue;
            }

            var state = CloneState(entryState);
            var walk = new WalkContext(context, symbols, state, captureTargets, reportDiagnostics: false, null, null);
            tryToCatchOrdinals.TryGetValue(ordinal, out var catchOrdinals);
            PropagateToTargets(catchOrdinals, state, entryStates, worklist, inQueue);

            foreach (var operation in block.Operations)
            {
                WalkOperation(operation, in walk, enclosingReportedSeverity: null);
                PropagateToTargets(catchOrdinals, state, entryStates, worklist, inQueue);
            }

            if (block.BranchValue is not null)
            {
                WalkOperation(block.BranchValue, in walk, enclosingReportedSeverity: null);
                PropagateToTargets(catchOrdinals, state, entryStates, worklist, inQueue);
            }

            var alwaysTrueBranch = IsAlwaysMatchingPattern(block.BranchValue);
            if (!alwaysTrueBranch || block.ConditionKind != ControlFlowConditionKind.WhenTrue)
            {
                PropagateBranch(block.FallThroughSuccessor, state, entryStates, finallyExitTargets, worklist, inQueue);
            }

            if (!alwaysTrueBranch || block.ConditionKind != ControlFlowConditionKind.WhenFalse)
            {
                PropagateBranch(block.ConditionalSuccessor, state, entryStates, finallyExitTargets, worklist, inQueue);
            }

            if (block.FallThroughSuccessor is null
                && block.ConditionalSuccessor is null
                && block.Kind == BasicBlockKind.Block
                && FindEnclosingRegion(block.EnclosingRegion, ControlFlowRegionKind.Finally) is { } finallyRegion
                && finallyExitTargets.TryGetValue(finallyRegion, out var targets))
            {
                PropagateToTargets(targets, state, entryStates, worklist, inQueue);
            }
        }

        var deferredLambdas = new List<DeferredLambda>();
        var localFunctionStates = new Dictionary<IMethodSymbol, Dictionary<object, ITypeSymbol>>(SymbolEqualityComparer.Default);
        var blockTaints = new Dictionary<object, ITypeSymbol>?[blocks.Length];

        foreach (var block in blocks)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var entryState = entryStates[block.Ordinal];
            if (!block.IsReachable || entryState is null)
            {
                continue;
            }

            var state = CloneState(entryState);
            var walk = new WalkContext(
                context,
                symbols,
                state,
                captureTargets,
                reportDiagnostics: true,
                deferredLambdas,
                localFunctionStates);
            var lambdasBeforeBlock = deferredLambdas.Count;

            foreach (var operation in block.Operations)
            {
                WalkOperation(operation, in walk, enclosingReportedSeverity: null);
            }

            if (block.BranchValue is not null)
            {
                WalkOperation(block.BranchValue, in walk, enclosingReportedSeverity: null);
            }

            if (state.Count > 0)
            {
                blockTaints[block.Ordinal] = state;
            }

            for (var index = lambdasBeforeBlock; index < deferredLambdas.Count; index++)
            {
                deferredLambdas[index].BlockOrdinal = block.Ordinal;
            }
        }

        foreach (var lambda in deferredLambdas)
        {
            var lambdaState = CloneState(lambda.Snapshot);
            MergeReachableSymbolTaints(cfg, lambda.BlockOrdinal, blockTaints, lambdaState);
            AnalyzeControlFlowGraph(cfg.GetAnonymousFunctionControlFlowGraph(lambda.Operation), context, symbols, lambdaState);
        }

        foreach (var localFunction in cfg.LocalFunctions)
        {
            localFunctionStates.TryGetValue(localFunction, out var callState);
            AnalyzeControlFlowGraph(cfg.GetLocalFunctionControlFlowGraph(localFunction), context, symbols, callState);
        }
    }

    private static void WalkOperation(
        IOperation operation,
        in WalkContext walk,
        DiagnosticSeverity? enclosingReportedSeverity)
    {
        var cancellationToken = walk.Context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();

        switch (operation)
        {
            case IFlowCaptureOperation capture:
                WalkOperation(capture.Value, in walk, enclosingReportedSeverity: null);
                if (UnwrapTrackedSymbol(capture.Value, walk.CaptureTargets) is { } capturedSymbol)
                {
                    walk.CaptureTargets[capture.Id] = capturedSymbol;
                }

                SetState(walk.State, capture.Id, FindValueSource(capture.Value, walk.State, walk.Symbols, cancellationToken));
                return;

            case IVariableDeclaratorOperation declarator:
                if (declarator.Initializer is not null)
                {
                    WalkOperation(declarator.Initializer.Value, in walk, enclosingReportedSeverity: null);
                    var initSource = FindValueSource(declarator.Initializer.Value, walk.State, walk.Symbols, cancellationToken);
                    SetTrackedState(walk.State, declarator.Symbol, declarator.Symbol, initSource, walk.DeferredLambdas);
                }

                return;

            case ISimpleAssignmentOperation assignment:
                WalkOperation(assignment.Value, in walk, enclosingReportedSeverity);
                if (TryGetTrackedKey(assignment.Target, walk.CaptureTargets, out var assignedKey, out var assignedSymbol))
                {
                    var assignedSource = FindValueSource(assignment.Value, walk.State, walk.Symbols, cancellationToken);
                    SetTrackedState(walk.State, assignedKey, assignedSymbol, assignedSource, walk.DeferredLambdas);
                }
                else
                {
                    WalkOperation(assignment.Target, in walk, enclosingReportedSeverity: null);
                }

                return;

            case IDeconstructionAssignmentOperation deconstruction:
                WalkOperation(deconstruction.Value, in walk, enclosingReportedSeverity: null);
                ApplyDeconstructionAssignment(deconstruction.Target, deconstruction.Value, in walk);
                return;

            case IIsPatternOperation isPattern:
                WalkOperation(isPattern.Value, in walk, enclosingReportedSeverity: null);
                ApplyPatternBinding(isPattern.Pattern, isPattern.Value, walk.State, walk.Symbols, cancellationToken);
                WalkOperation(isPattern.Pattern, in walk, enclosingReportedSeverity: null);
                return;

            case IFlowAnonymousFunctionOperation flowLambda:
                walk.DeferredLambdas?.Add(new(flowLambda, CloneSymbolState(walk.State)));
                return;

            case IMethodReferenceOperation { Method.MethodKind: MethodKind.LocalFunction, } localFuncRef:
                RecordLocalFunctionState(localFuncRef.Method, walk.State, walk.LocalFunctionStates);
                return;

            case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out, } argument:
                WalkOperation(argument.Value, in walk, enclosingReportedSeverity: null);
                if (UnwrapTrackedSymbol(argument.Value, walk.CaptureTargets) is { } refSymbol)
                {
                    walk.State.Remove(refSymbol);
                }

                return;
        }

        if (operation is IInvocationOperation { TargetMethod.MethodKind: MethodKind.LocalFunction, } localCall)
        {
            RecordLocalFunctionState(localCall.TargetMethod, walk.State, walk.LocalFunctionStates);
        }

        if (TryGetCalculationName(operation, walk.Symbols, out var calculationName))
        {
            var source = FindCalculationOperandSource(operation, walk.State, walk.Symbols, cancellationToken);
            var nextSeverity = enclosingReportedSeverity;
            if (walk.ReportDiagnostics && source is not null)
            {
                var descriptor = HasQuantityAlternative(operation, source, walk.Symbols) ? Rule : UncoveredRule;
                var severity = descriptor.DefaultSeverity;
                if (enclosingReportedSeverity is null || severity > enclosingReportedSeverity)
                {
                    walk.Context.ReportDiagnostic(Diagnostic.Create(
                        descriptor,
                        operation.Syntax.GetLocation(),
                        source.Name,
                        calculationName));
                    nextSeverity = severity;
                }
            }

            WalkCalculationChildren(operation, in walk, nextSeverity);
            if (operation is ICompoundAssignmentOperation compound
                && source is not null
                && TryGetTrackedKey(compound.Target, walk.CaptureTargets, out var compoundKey, out var compoundSymbol))
            {
                SetTrackedState(walk.State, compoundKey, compoundSymbol, source, walk.DeferredLambdas);
            }

            return;
        }

        var childSeverity = IsTransparentValueNode(operation, walk.Symbols) ? enclosingReportedSeverity : null;
        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, in walk, childSeverity);
        }
    }

    private static void ApplyDeconstructionAssignment(IOperation target, IOperation value, in WalkContext walk)
    {
        if (target is IDeclarationExpressionOperation declaration)
        {
            target = declaration.Expression;
        }

        if (target is ITupleOperation targetTuple && UnwrapTuple(value) is { } valueTuple)
        {
            var count = Math.Min(targetTuple.Elements.Length, valueTuple.Elements.Length);
            for (var index = 0; index < count; index++)
            {
                ApplyDeconstructionAssignment(targetTuple.Elements[index], valueTuple.Elements[index], in walk);
            }

            return;
        }

        if (TryGetTrackedKey(target, walk.CaptureTargets, out var targetKey, out var targetSymbol))
        {
            var source = FindValueSource(value, walk.State, walk.Symbols, walk.Context.CancellationToken);
            SetTrackedState(walk.State, targetKey, targetSymbol, source, walk.DeferredLambdas);
            return;
        }

        WalkOperation(target, in walk, enclosingReportedSeverity: null);
    }

    private static void WalkCalculationChildren(
        IOperation operation,
        in WalkContext walk,
        DiagnosticSeverity? enclosingReportedSeverity)
    {
        if (operation is IInvocationOperation invocation)
        {
            if (invocation.Instance is not null)
            {
                WalkOperation(invocation.Instance, in walk, enclosingReportedSeverity: null);
            }

            foreach (var argument in invocation.Arguments)
            {
                WalkOperation(argument, in walk, enclosingReportedSeverity);
            }

            return;
        }

        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, in walk, enclosingReportedSeverity);
        }
    }

    private static bool IsAlwaysMatchingPattern(IOperation? branchValue)
    {
        if (branchValue is not IIsPatternOperation isPattern)
        {
            return false;
        }

        var valueType = isPattern.Value.Type;
        var isNonNullableValue = valueType is { IsValueType: true, }
            && valueType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;

        return isPattern.Pattern switch
        {
            IDiscardPatternOperation => true,
            IDeclarationPatternOperation declaration =>
                declaration.MatchesNull
                || (isNonNullableValue && SymbolEqualityComparer.Default.Equals(declaration.MatchedType, valueType)),
            ITypePatternOperation typePattern =>
                isNonNullableValue && SymbolEqualityComparer.Default.Equals(typePattern.MatchedType, valueType),
            _ => false,
        };
    }

    private static Dictionary<int, List<int>> BuildTryToCatchMap(ControlFlowRegion root)
    {
        var map = new Dictionary<int, List<int>>();
        CollectTryCatchRegions(root, map);
        return map;
    }

    private static void CollectTryCatchRegions(ControlFlowRegion region, Dictionary<int, List<int>> map)
    {
        if (region.Kind == ControlFlowRegionKind.TryAndCatch)
        {
            ControlFlowRegion? tryRegion = null;
            List<int>? catchEntries = null;
            foreach (var nested in region.NestedRegions)
            {
                if (nested.Kind == ControlFlowRegionKind.Try)
                {
                    tryRegion = nested;
                }
                else if (nested.Kind is ControlFlowRegionKind.Catch or ControlFlowRegionKind.FilterAndHandler)
                {
                    catchEntries ??= [];
                    catchEntries.Add(nested.FirstBlockOrdinal);
                }
            }

            if (tryRegion is not null && catchEntries is not null)
            {
                for (var ordinal = tryRegion.FirstBlockOrdinal; ordinal <= tryRegion.LastBlockOrdinal; ordinal++)
                {
                    if (!map.TryGetValue(ordinal, out var list))
                    {
                        list = [];
                        map[ordinal] = list;
                    }

                    list.AddRange(catchEntries);
                }
            }
        }

        foreach (var nested in region.NestedRegions)
        {
            CollectTryCatchRegions(nested, map);
        }
    }

    private static ControlFlowRegion? FindEnclosingRegion(ControlFlowRegion? region, ControlFlowRegionKind kind)
    {
        while (region is not null)
        {
            if (region.Kind == kind)
            {
                return region;
            }

            region = region.EnclosingRegion;
        }

        return null;
    }

    private static void PropagateBranch(
        ControlFlowBranch? branch,
        Dictionary<object, ITypeSymbol> state,
        Dictionary<object, ITypeSymbol>?[] entryStates,
        Dictionary<ControlFlowRegion, HashSet<int>> finallyExitTargets,
        Queue<int> worklist,
        bool[] inQueue)
    {
        if (branch is null)
        {
            return;
        }

        if (branch.FinallyRegions.Length > 0)
        {
            MergeIntoTarget(branch.FinallyRegions[0].FirstBlockOrdinal, state, entryStates, worklist, inQueue);

            for (var index = 0; index < branch.FinallyRegions.Length; index++)
            {
                var currentFinally = branch.FinallyRegions[index];
                var nextOrdinal = index + 1 < branch.FinallyRegions.Length
                    ? branch.FinallyRegions[index + 1].FirstBlockOrdinal
                    : branch.Destination?.Ordinal ?? -1;
                if (nextOrdinal < 0)
                {
                    continue;
                }

                if (!finallyExitTargets.TryGetValue(currentFinally, out var targets))
                {
                    targets = [];
                    finallyExitTargets[currentFinally] = targets;
                }

                targets.Add(nextOrdinal);
            }

            return;
        }

        if (branch.Destination is null)
        {
            return;
        }

        MergeIntoTarget(branch.Destination.Ordinal, state, entryStates, worklist, inQueue);
    }

    private static void PropagateToTargets(
        IEnumerable<int>? targets,
        Dictionary<object, ITypeSymbol> state,
        Dictionary<object, ITypeSymbol>?[] entryStates,
        Queue<int> worklist,
        bool[] inQueue)
    {
        if (targets is null)
        {
            return;
        }

        foreach (var targetOrdinal in targets)
        {
            MergeIntoTarget(targetOrdinal, state, entryStates, worklist, inQueue);
        }
    }

    private static void MergeIntoTarget(
        int targetOrdinal,
        Dictionary<object, ITypeSymbol> source,
        Dictionary<object, ITypeSymbol>?[] entryStates,
        Queue<int> worklist,
        bool[] inQueue)
    {
        var target = entryStates[targetOrdinal];
        if (target is null)
        {
            entryStates[targetOrdinal] = CloneState(source);
            Enqueue(targetOrdinal, worklist, inQueue);
            return;
        }

        if (!MergeIntoWithChangeTracking(target, source))
        {
            return;
        }

        Enqueue(targetOrdinal, worklist, inQueue);
    }

    private static void Enqueue(int ordinal, Queue<int> worklist, bool[] inQueue)
    {
        if (inQueue[ordinal])
        {
            return;
        }

        inQueue[ordinal] = true;
        worklist.Enqueue(ordinal);
    }

    private static void MergeReachableSymbolTaints(
        ControlFlowGraph cfg,
        int startOrdinal,
        Dictionary<object, ITypeSymbol>?[] blockTaints,
        Dictionary<object, ITypeSymbol> target)
    {
        if (startOrdinal < 0)
        {
            return;
        }

        var visited = new bool[cfg.Blocks.Length];
        var queue = new Queue<int>();
        visited[startOrdinal] = true;
        EnqueueSuccessors(cfg.Blocks[startOrdinal], visited, queue);

        while (queue.Count > 0)
        {
            var ordinal = queue.Dequeue();
            if (blockTaints[ordinal] is { } blockState)
            {
                MergeSymbolEntries(target, blockState);
            }

            EnqueueSuccessors(cfg.Blocks[ordinal], visited, queue);
        }
    }

    private static void EnqueueSuccessors(BasicBlock block, bool[] visited, Queue<int> queue)
    {
        EnqueueBranchTarget(block.FallThroughSuccessor, visited, queue);
        EnqueueBranchTarget(block.ConditionalSuccessor, visited, queue);
    }

    private static void EnqueueBranchTarget(ControlFlowBranch? branch, bool[] visited, Queue<int> queue)
    {
        if (branch?.Destination is not { } destination || visited[destination.Ordinal])
        {
            return;
        }

        visited[destination.Ordinal] = true;
        queue.Enqueue(destination.Ordinal);
    }

    private static void RecordLocalFunctionState(
        IMethodSymbol localFunction,
        Dictionary<object, ITypeSymbol> state,
        Dictionary<IMethodSymbol, Dictionary<object, ITypeSymbol>>? localFunctionStates)
    {
        if (localFunctionStates is null)
        {
            return;
        }

        if (!localFunctionStates.TryGetValue(localFunction, out var target))
        {
            target = CreateState();
            localFunctionStates[localFunction] = target;
        }

        MergeSymbolEntries(target, state);
    }

    private static void SetTrackedState(
        Dictionary<object, ITypeSymbol> state,
        object key,
        ISymbol? underlyingSymbol,
        ITypeSymbol? source,
        List<DeferredLambda>? deferredLambdas)
    {
        SetState(state, key, source);
        if (underlyingSymbol is null)
        {
            return;
        }

        if (!ReferenceEquals(key, underlyingSymbol))
        {
            SetState(state, underlyingSymbol, source);
        }

        if (source is null || deferredLambdas is null)
        {
            return;
        }

        foreach (var lambda in deferredLambdas)
        {
            if (!lambda.Snapshot.ContainsKey(underlyingSymbol))
            {
                lambda.Snapshot[underlyingSymbol] = source;
            }
        }
    }

    private static void SetState(Dictionary<object, ITypeSymbol> state, object key, ITypeSymbol? source)
    {
        if (source is not null)
        {
            state[key] = source;
        }
        else
        {
            state.Remove(key);
        }
    }

    private static Dictionary<object, ITypeSymbol> CreateState()
    {
        return new(TaintKeyComparer.Instance);
    }

    private static Dictionary<object, ITypeSymbol> CloneState(Dictionary<object, ITypeSymbol> source)
    {
        return new(source, TaintKeyComparer.Instance);
    }

    private static Dictionary<object, ITypeSymbol> CloneSymbolState(Dictionary<object, ITypeSymbol> source)
    {
        var copy = CreateState();
        MergeSymbolEntries(copy, source);
        return copy;
    }

    private static void MergeSymbolEntries(
        Dictionary<object, ITypeSymbol> target,
        Dictionary<object, ITypeSymbol> source)
    {
        foreach (var pair in source)
        {
            if (pair.Key is ISymbol && !target.ContainsKey(pair.Key))
            {
                target[pair.Key] = pair.Value;
            }
        }
    }

    private static bool MergeIntoWithChangeTracking(
        Dictionary<object, ITypeSymbol> target,
        Dictionary<object, ITypeSymbol> source)
    {
        var changed = false;
        foreach (var pair in source)
        {
            if (!target.ContainsKey(pair.Key))
            {
                target[pair.Key] = pair.Value;
                changed = true;
            }
        }

        return changed;
    }

    private readonly struct WalkContext(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<object, ITypeSymbol> state,
        Dictionary<CaptureId, ISymbol> captureTargets,
        bool reportDiagnostics,
        List<DeferredLambda>? deferredLambdas,
        Dictionary<IMethodSymbol, Dictionary<object, ITypeSymbol>>? localFunctionStates)
    {
        public OperationBlockAnalysisContext Context { get; } = context;

        public WellKnownSymbols Symbols { get; } = symbols;

        public Dictionary<object, ITypeSymbol> State { get; } = state;

        public Dictionary<CaptureId, ISymbol> CaptureTargets { get; } = captureTargets;

        public bool ReportDiagnostics { get; } = reportDiagnostics;

        public List<DeferredLambda>? DeferredLambdas { get; } = deferredLambdas;

        public Dictionary<IMethodSymbol, Dictionary<object, ITypeSymbol>>? LocalFunctionStates { get; } = localFunctionStates;
    }

    private sealed class TaintKeyComparer : IEqualityComparer<object>
    {
        public static TaintKeyComparer Instance { get; } = new();

        public new bool Equals(object? x, object? y)
        {
            if (x is ISymbol sx && y is ISymbol sy)
            {
                return SymbolEqualityComparer.Default.Equals(sx, sy);
            }

            return EqualityComparer<object?>.Default.Equals(x, y);
        }

        public int GetHashCode(object obj)
        {
            return obj is ISymbol symbol
                ? SymbolEqualityComparer.Default.GetHashCode(symbol)
                : obj.GetHashCode();
        }
    }

    private sealed class DeferredLambda(
        IFlowAnonymousFunctionOperation operation,
        Dictionary<object, ITypeSymbol> snapshot)
    {
        public IFlowAnonymousFunctionOperation Operation { get; } = operation;

        public Dictionary<object, ITypeSymbol> Snapshot { get; } = snapshot;

        public int BlockOrdinal { get; set; } = -1;
    }
}