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
        var localFunctionStates = new Dictionary<IMethodSymbol, Dictionary<object, QuantitySource>>(SymbolEqualityComparer.Default);
        foreach (var block in context.OperationBlocks)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (block.Kind == OperationKind.Invalid)
            {
                continue;
            }

            if (context.GetControlFlowGraph(block) is { } cfg)
            {
                AnalyzeControlFlowGraph(cfg, context, symbols, initialState: null, localFunctionStates);
            }
        }
    }

    private static void AnalyzeControlFlowGraph(
        ControlFlowGraph? cfg,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<object, QuantitySource>? initialState,
        Dictionary<IMethodSymbol, Dictionary<object, QuantitySource>> localFunctionStates)
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        if (cfg is null || cfg.Blocks.Length == 0)
        {
            return;
        }

        var blocks = cfg.Blocks;
        var tryToCatchOrdinals = BuildTryToCatchMap(cfg.Root);
        var captureTargets = new Dictionary<CaptureId, ISymbol>();
        var flow = new FlowWorklist(blocks.Length, initialState);

        while (flow.TryDequeue(out var ordinal))
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            var block = blocks[ordinal];
            var entryState = flow.EntryStates[ordinal];
            if (!block.IsReachable || entryState is null)
            {
                continue;
            }

            var state = CloneState(entryState);
            var walk = new WalkContext(context, symbols, state, captureTargets, reportDiagnostics: false, null, null);
            tryToCatchOrdinals.TryGetValue(ordinal, out var catchOrdinals);
            flow.PropagateToTargets(catchOrdinals, state);

            foreach (var operation in block.Operations)
            {
                WalkOperation(operation, in walk, enclosingReportedSeverity: null);
                flow.PropagateToTargets(catchOrdinals, state);
            }

            if (block.BranchValue is not null)
            {
                WalkOperation(block.BranchValue, in walk, enclosingReportedSeverity: null);
                flow.PropagateToTargets(catchOrdinals, state);
            }

            var alwaysTrueBranch = IsAlwaysMatchingPattern(block.BranchValue);
            if (!alwaysTrueBranch || block.ConditionKind != ControlFlowConditionKind.WhenTrue)
            {
                flow.PropagateBranch(block.FallThroughSuccessor, state);
            }

            if (!alwaysTrueBranch || block.ConditionKind != ControlFlowConditionKind.WhenFalse)
            {
                flow.PropagateBranch(block.ConditionalSuccessor, state);
            }

            if (IsFinallyExitBlock(block, out var finallyRegion))
            {
                flow.RecordFinallyExit(finallyRegion, state);
            }
        }

        var deferredClosures = new List<DeferredClosure>();
        var blockTaints = new Dictionary<object, QuantitySource>?[blocks.Length];

        foreach (var block in blocks)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var entryState = flow.EntryStates[block.Ordinal];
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
                deferredClosures,
                localFunctionStates);
            var closuresBeforeBlock = deferredClosures.Count;

            foreach (var operation in block.Operations)
            {
                WalkOperation(operation, in walk, enclosingReportedSeverity: null);
            }

            if (block.BranchValue is not null)
            {
                WalkOperation(block.BranchValue, in walk, enclosingReportedSeverity: null);
            }

            if (block.Kind == BasicBlockKind.Block && state.Count > 0)
            {
                blockTaints[block.Ordinal] = state;
            }

            for (var index = closuresBeforeBlock; index < deferredClosures.Count; index++)
            {
                deferredClosures[index].BlockOrdinal = block.Ordinal;
            }
        }

        foreach (var closure in deferredClosures)
        {
            var closureState = CloneState(closure.Snapshot);
            MergeReachableSymbolTaints(cfg, closure.BlockOrdinal, blockTaints, tryToCatchOrdinals, flow.FinallyExitTargets, closureState);
            if (closure.Lambda is not null)
            {
                AnalyzeControlFlowGraph(
                    cfg.GetAnonymousFunctionControlFlowGraph(closure.Lambda),
                    context,
                    symbols,
                    closureState,
                    localFunctionStates);
            }
            else if (closure.LocalFunction is not null)
            {
                RecordLocalFunctionState(closure.LocalFunction, closureState, localFunctionStates);
            }
        }

        foreach (var localFunction in cfg.LocalFunctions)
        {
            localFunctionStates.TryGetValue(localFunction, out var callState);
            AnalyzeControlFlowGraph(
                cfg.GetLocalFunctionControlFlowGraph(localFunction),
                context,
                symbols,
                callState,
                localFunctionStates);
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

                SetState(walk.State, capture.Id, FindSource(capture.Value, walk.State, walk.Symbols, cancellationToken));
                return;

            case IVariableDeclaratorOperation declarator:
                if (declarator.Initializer is not null)
                {
                    WalkOperation(declarator.Initializer.Value, in walk, enclosingReportedSeverity: null);
                    var initSource = FindSource(declarator.Initializer.Value, walk.State, walk.Symbols, cancellationToken);
                    SetTrackedState(walk.State, declarator.Symbol, declarator.Symbol, initSource, walk.DeferredClosures);
                }

                return;

            case ISimpleAssignmentOperation assignment:
                WalkOperation(assignment.Value, in walk, enclosingReportedSeverity);
                if (TryGetTrackedKey(assignment.Target, walk.CaptureTargets, out var assignedKey, out var assignedSymbol))
                {
                    var assignedSource = FindSource(assignment.Value, walk.State, walk.Symbols, cancellationToken);
                    SetTrackedState(walk.State, assignedKey, assignedSymbol, assignedSource, walk.DeferredClosures);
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
                walk.DeferredClosures?.Add(new(flowLambda, localFunction: null, CloneSymbolState(walk.State)));
                return;

            case IMethodReferenceOperation { Method.MethodKind: MethodKind.LocalFunction, } localFuncRef:
                walk.DeferredClosures?.Add(new(lambda: null, localFuncRef.Method, CloneSymbolState(walk.State)));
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
                var descriptor = HasQuantityAlternative(operation, source.Value, walk.Symbols) ? Rule : UncoveredRule;
                var severity = descriptor.DefaultSeverity;
                if (enclosingReportedSeverity is null || severity > enclosingReportedSeverity)
                {
                    walk.Context.ReportDiagnostic(Diagnostic.Create(
                        descriptor,
                        operation.Syntax.GetLocation(),
                        source.Value.Type.Name,
                        calculationName));
                    nextSeverity = severity;
                }
            }

            WalkCalculationChildren(operation, in walk, nextSeverity);
            if (operation is ICompoundAssignmentOperation compound
                && source is not null
                && TryGetTrackedKey(compound.Target, walk.CaptureTargets, out var compoundKey, out var compoundSymbol))
            {
                SetTrackedState(walk.State, compoundKey, compoundSymbol, source, walk.DeferredClosures);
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
            var source = FindSource(value, walk.State, walk.Symbols, walk.Context.CancellationToken);
            SetTrackedState(walk.State, targetKey, targetSymbol, source, walk.DeferredClosures);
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

    private static bool IsFinallyExitBlock(BasicBlock block, out ControlFlowRegion finallyRegion)
    {
        if (block.Kind == BasicBlockKind.Block
            && block.FallThroughSuccessor is { Destination: null, Semantics: ControlFlowBranchSemantics.StructuredExceptionHandling, }
            && FindEnclosingRegion(block.EnclosingRegion, ControlFlowRegionKind.Finally) is { } region)
        {
            finallyRegion = region;
            return true;
        }

        finallyRegion = null!;
        return false;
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

    private static void MergeReachableSymbolTaints(
        ControlFlowGraph cfg,
        int startOrdinal,
        Dictionary<object, QuantitySource>?[] blockTaints,
        Dictionary<int, List<int>> tryToCatchOrdinals,
        IReadOnlyDictionary<ControlFlowRegion, HashSet<int>> finallyExitTargets,
        Dictionary<object, QuantitySource> target)
    {
        if (startOrdinal < 0)
        {
            return;
        }

        var visited = new bool[cfg.Blocks.Length];
        var queue = new Queue<int>();
        visited[startOrdinal] = true;
        EnqueueReachableSuccessors(cfg.Blocks[startOrdinal], tryToCatchOrdinals, finallyExitTargets, visited, queue);

        while (queue.Count > 0)
        {
            var ordinal = queue.Dequeue();
            if (blockTaints[ordinal] is { } blockState)
            {
                MergeSymbolEntries(target, blockState);
            }

            EnqueueReachableSuccessors(cfg.Blocks[ordinal], tryToCatchOrdinals, finallyExitTargets, visited, queue);
        }
    }

    private static void EnqueueReachableSuccessors(
        BasicBlock block,
        Dictionary<int, List<int>> tryToCatchOrdinals,
        IReadOnlyDictionary<ControlFlowRegion, HashSet<int>> finallyExitTargets,
        bool[] visited,
        Queue<int> queue)
    {
        EnqueueBranch(block.FallThroughSuccessor);
        EnqueueBranch(block.ConditionalSuccessor);

        if (tryToCatchOrdinals.TryGetValue(block.Ordinal, out var catchOrdinals))
        {
            foreach (var catchOrdinal in catchOrdinals)
            {
                Enqueue(catchOrdinal);
            }
        }

        if (!IsFinallyExitBlock(block, out var finallyRegion)
            || !finallyExitTargets.TryGetValue(finallyRegion, out var exitTargets))
        {
            return;
        }

        foreach (var exitTarget in exitTargets)
        {
            Enqueue(exitTarget);
        }

        void EnqueueBranch(ControlFlowBranch? branch)
        {
            if (branch is null)
            {
                return;
            }

            if (branch.FinallyRegions.Length > 0)
            {
                Enqueue(branch.FinallyRegions[0].FirstBlockOrdinal);
            }

            if (branch.Destination is not { } destination)
            {
                return;
            }

            Enqueue(destination.Ordinal);
        }

        void Enqueue(int ordinal)
        {
            if (visited[ordinal])
            {
                return;
            }

            visited[ordinal] = true;
            queue.Enqueue(ordinal);
        }
    }

    private static void RecordLocalFunctionState(
        IMethodSymbol localFunction,
        Dictionary<object, QuantitySource> state,
        Dictionary<IMethodSymbol, Dictionary<object, QuantitySource>>? localFunctionStates)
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
        Dictionary<object, QuantitySource> state,
        object key,
        ISymbol? underlyingSymbol,
        QuantitySource? source,
        List<DeferredClosure>? deferredClosures)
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

        if (source is null || deferredClosures is null)
        {
            return;
        }

        foreach (var closure in deferredClosures)
        {
            if (closure.BlockOrdinal >= 0)
            {
                continue;
            }

            MergeEntry(closure.Snapshot, underlyingSymbol, source.Value);
        }
    }

    private static void SetState(Dictionary<object, QuantitySource> state, object key, QuantitySource? source)
    {
        if (source is not null)
        {
            state[key] = source.Value;
        }
        else
        {
            state.Remove(key);
        }
    }

    private static Dictionary<object, QuantitySource> CreateState()
    {
        return new(TaintKeyComparer.Instance);
    }

    private static Dictionary<object, QuantitySource> CloneState(Dictionary<object, QuantitySource> source)
    {
        return new(source, TaintKeyComparer.Instance);
    }

    private static Dictionary<object, QuantitySource> CloneSymbolState(Dictionary<object, QuantitySource> source)
    {
        var copy = CreateState();
        MergeSymbolEntries(copy, source);
        return copy;
    }

    private static void MergeSymbolEntries(
        Dictionary<object, QuantitySource> target,
        Dictionary<object, QuantitySource> source)
    {
        foreach (var pair in source)
        {
            if (pair.Key is ISymbol)
            {
                MergeEntry(target, pair.Key, pair.Value);
            }
        }
    }

    private static bool MergeIntoWithChangeTracking(
        Dictionary<object, QuantitySource> target,
        Dictionary<object, QuantitySource> source)
    {
        var changed = false;
        foreach (var pair in source)
        {
            if (MergeEntry(target, pair.Key, pair.Value))
            {
                changed = true;
            }
        }

        return changed;
    }

    private static bool MergeEntry(Dictionary<object, QuantitySource> target, object key, in QuantitySource incoming)
    {
        if (!target.TryGetValue(key, out var existing))
        {
            target[key] = incoming;
            return true;
        }

        var preferredType = existing.Type.TypeKind == TypeKind.TypeParameter
            && incoming.Type.TypeKind != TypeKind.TypeParameter
            ? incoming.Type
            : existing.Type;
        var isBaseValue = existing.IsBaseValue && incoming.IsBaseValue;
        if (SymbolEqualityComparer.Default.Equals(preferredType, existing.Type)
            && isBaseValue == existing.IsBaseValue)
        {
            return false;
        }

        target[key] = new(preferredType, isBaseValue);
        return true;
    }

    private readonly struct FlowWorklist
    {
        private readonly Dictionary<ControlFlowRegion, HashSet<int>> _finallyExitTargets;

        private readonly Dictionary<ControlFlowRegion, Dictionary<object, QuantitySource>> _finallyExitStates;

        private readonly Queue<int> _worklist;

        private readonly bool[] _inQueue;

        public FlowWorklist(int blockCount, Dictionary<object, QuantitySource>? initialState)
        {
            EntryStates = new Dictionary<object, QuantitySource>?[blockCount];
            EntryStates[0] = initialState is not null ? CloneState(initialState) : CreateState();
            _finallyExitTargets = [];
            _finallyExitStates = [];
            _worklist = [];
            _inQueue = new bool[blockCount];
            Enqueue(0);
        }

        public Dictionary<object, QuantitySource>?[] EntryStates { get; }

        public IReadOnlyDictionary<ControlFlowRegion, HashSet<int>> FinallyExitTargets
        {
            get
            {
                return _finallyExitTargets;
            }
        }

        public bool TryDequeue(out int ordinal)
        {
            if (_worklist.Count == 0)
            {
                ordinal = -1;
                return false;
            }

            ordinal = _worklist.Dequeue();
            _inQueue[ordinal] = false;
            return true;
        }

        public void PropagateBranch(ControlFlowBranch? branch, Dictionary<object, QuantitySource> state)
        {
            if (branch is null)
            {
                return;
            }

            if (branch.FinallyRegions.Length > 0)
            {
                MergeIntoTarget(branch.FinallyRegions[0].FirstBlockOrdinal, state);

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

                    if (!_finallyExitTargets.TryGetValue(currentFinally, out var targets))
                    {
                        targets = [];
                        _finallyExitTargets[currentFinally] = targets;
                    }

                    if (!targets.Add(nextOrdinal)
                        || !_finallyExitStates.TryGetValue(currentFinally, out var exitState))
                    {
                        continue;
                    }

                    MergeIntoTarget(nextOrdinal, exitState);
                }

                return;
            }

            if (branch.Destination is null)
            {
                return;
            }

            MergeIntoTarget(branch.Destination.Ordinal, state);
        }

        public void RecordFinallyExit(ControlFlowRegion finallyRegion, Dictionary<object, QuantitySource> state)
        {
            if (!_finallyExitStates.TryGetValue(finallyRegion, out var exitState))
            {
                _finallyExitStates[finallyRegion] = CloneState(state);
            }
            else
            {
                MergeIntoWithChangeTracking(exitState, state);
            }

            if (!_finallyExitTargets.TryGetValue(finallyRegion, out var targets))
            {
                return;
            }

            PropagateToTargets(targets, state);
        }

        public void PropagateToTargets(IEnumerable<int>? targets, Dictionary<object, QuantitySource> state)
        {
            if (targets is null)
            {
                return;
            }

            foreach (var targetOrdinal in targets)
            {
                MergeIntoTarget(targetOrdinal, state);
            }
        }

        private void MergeIntoTarget(int targetOrdinal, Dictionary<object, QuantitySource> source)
        {
            var target = EntryStates[targetOrdinal];
            if (target is null)
            {
                EntryStates[targetOrdinal] = CloneState(source);
                Enqueue(targetOrdinal);
                return;
            }

            if (!MergeIntoWithChangeTracking(target, source))
            {
                return;
            }

            Enqueue(targetOrdinal);
        }

        private void Enqueue(int ordinal)
        {
            if (_inQueue[ordinal])
            {
                return;
            }

            _inQueue[ordinal] = true;
            _worklist.Enqueue(ordinal);
        }
    }

    private readonly struct WalkContext(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<object, QuantitySource> state,
        Dictionary<CaptureId, ISymbol> captureTargets,
        bool reportDiagnostics,
        List<DeferredClosure>? deferredClosures,
        Dictionary<IMethodSymbol, Dictionary<object, QuantitySource>>? localFunctionStates)
    {
        public OperationBlockAnalysisContext Context { get; } = context;

        public WellKnownSymbols Symbols { get; } = symbols;

        public Dictionary<object, QuantitySource> State { get; } = state;

        public Dictionary<CaptureId, ISymbol> CaptureTargets { get; } = captureTargets;

        public bool ReportDiagnostics { get; } = reportDiagnostics;

        public List<DeferredClosure>? DeferredClosures { get; } = deferredClosures;

        public Dictionary<IMethodSymbol, Dictionary<object, QuantitySource>>? LocalFunctionStates { get; } = localFunctionStates;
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

    private sealed class DeferredClosure(
        IFlowAnonymousFunctionOperation? lambda,
        IMethodSymbol? localFunction,
        Dictionary<object, QuantitySource> snapshot)
    {
        public IFlowAnonymousFunctionOperation? Lambda { get; } = lambda;

        public IMethodSymbol? LocalFunction { get; } = localFunction;

        public Dictionary<object, QuantitySource> Snapshot { get; } = snapshot;

        public int BlockOrdinal { get; set; } = -1;
    }
}