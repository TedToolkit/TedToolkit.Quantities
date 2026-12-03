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
        var localFunctions = new LocalFunctionTracker();
        var localDelegates = new LocalDelegateTracker();
        foreach (var block in context.OperationBlocks)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (block.Kind == OperationKind.Invalid)
            {
                continue;
            }

            if (context.GetControlFlowGraph(block) is { } cfg)
            {
                AnalyzeControlFlowGraph(
                    cfg,
                    context,
                    symbols,
                    initialState: null,
                    localDelegates,
                    localFunctions,
                    reportDiagnostics: true,
                    runFixpoint: true);
            }
        }
    }

    private static void AnalyzeControlFlowGraph(
        ControlFlowGraph? cfg,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<object, QuantitySource>? initialState,
        LocalDelegateTracker localDelegates,
        LocalFunctionTracker localFunctions,
        bool reportDiagnostics,
        bool runFixpoint)
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        if (cfg is null || cfg.Blocks.Length == 0)
        {
            return;
        }

        var blocks = cfg.Blocks;
        var tryToCatchOrdinals = new Dictionary<int, List<int>>();
        var tryToFinallyOrdinals = new Dictionary<int, List<int>>();
        CollectExceptionHandlerRegions(cfg.Root, tryToCatchOrdinals, tryToFinallyOrdinals);

        var captureTargets = new Dictionary<CaptureId, HashSet<ISymbol>>();
        var captureTupleSources = new Dictionary<CaptureId, QuantitySource?[]>();
        var flow = new FlowWorklist(blocks.Length, initialState);
        var finallyExceptionSeeds = tryToFinallyOrdinals.Count > 0
            ? new Dictionary<int, Dictionary<object, QuantitySource>>()
            : null;

        DrainFlowWorklist(
            blocks,
            context,
            symbols,
            captureTargets,
            captureTupleSources,
            tryToCatchOrdinals,
            tryToFinallyOrdinals,
            finallyExceptionSeeds,
            in flow,
            propagateFinallyExits: true);

        if (finallyExceptionSeeds is { Count: > 0, })
        {
            foreach (var pair in finallyExceptionSeeds)
            {
                flow.MergeIntoTarget(pair.Key, pair.Value);
            }

            DrainFlowWorklist(
                blocks,
                context,
                symbols,
                captureTargets,
                captureTupleSources,
                tryToCatchOrdinals,
                tryToFinallyOrdinals: null,
                finallyExceptionSeeds: null,
                in flow,
                propagateFinallyExits: false);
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
            var blockTaint = CloneSymbolState(entryState);
            var pendingDiagnostics = reportDiagnostics ? new List<PendingDiagnostic?>() : null;
            var activeBlockClosures = new Dictionary<ILocalSymbol, DeferredClosure>(SymbolEqualityComparer.Default);
            var walk = new WalkContext(
                context,
                symbols,
                state,
                captureTargets,
                captureTupleSources,
                pendingDiagnostics,
                blockTaint,
                deferredClosures,
                activeBlockClosures,
                localDelegates,
                localFunctions);
            var closuresBeforeBlock = deferredClosures.Count;

            foreach (var operation in block.Operations)
            {
                WalkOperation(operation, in walk);
                FlushPendingDiagnostics(pendingDiagnostics, context);
            }

            if (block.BranchValue is not null)
            {
                WalkOperation(block.BranchValue, in walk);
                FlushPendingDiagnostics(pendingDiagnostics, context);
            }

            if (block.Kind == BasicBlockKind.Block && blockTaint.Count > 0)
            {
                blockTaints[block.Ordinal] = blockTaint;
            }

            for (var index = closuresBeforeBlock; index < deferredClosures.Count; index++)
            {
                deferredClosures[index].BlockOrdinal = block.Ordinal;
            }
        }

        if (runFixpoint && (cfg.LocalFunctions.Length > 0 || deferredClosures.Count > 0))
        {
            bool changed;
            do
            {
                localFunctions.Changed = false;
                localDelegates.Changed = false;
                AnalyzeDeferredClosures(
                    cfg,
                    context,
                    symbols,
                    deferredClosures,
                    blockTaints,
                    tryToCatchOrdinals,
                    tryToFinallyOrdinals,
                    flow.FinallyExitTargets,
                    localDelegates,
                    localFunctions,
                    reportDiagnostics: false);

                foreach (var localFunction in cfg.LocalFunctions)
                {
                    AnalyzeControlFlowGraph(
                        cfg.GetLocalFunctionControlFlowGraph(localFunction),
                        context,
                        symbols,
                        localFunctions.GetState(localFunction),
                        localDelegates,
                        localFunctions,
                        reportDiagnostics: false,
                        runFixpoint: false);
                }

                changed = localFunctions.Changed || localDelegates.Changed;
            }
            while (changed);
        }

        AnalyzeDeferredClosures(
            cfg,
            context,
            symbols,
            deferredClosures,
            blockTaints,
            tryToCatchOrdinals,
            tryToFinallyOrdinals,
            flow.FinallyExitTargets,
            localDelegates,
            localFunctions,
            reportDiagnostics);

        foreach (var localFunction in cfg.LocalFunctions)
        {
            AnalyzeControlFlowGraph(
                cfg.GetLocalFunctionControlFlowGraph(localFunction),
                context,
                symbols,
                localFunctions.GetState(localFunction),
                localDelegates,
                localFunctions,
                reportDiagnostics,
                runFixpoint: false);
        }
    }

    private static void AnalyzeDeferredClosures(
        ControlFlowGraph cfg,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        List<DeferredClosure> deferredClosures,
        Dictionary<object, QuantitySource>?[] blockTaints,
        Dictionary<int, List<int>> tryToCatchOrdinals,
        Dictionary<int, List<int>> tryToFinallyOrdinals,
        IReadOnlyDictionary<ControlFlowRegion, HashSet<int>> finallyExitTargets,
        LocalDelegateTracker localDelegates,
        LocalFunctionTracker localFunctions,
        bool reportDiagnostics)
    {
        foreach (var closure in deferredClosures)
        {
            Dictionary<object, QuantitySource> closureState;
            if (closure.AssignedLocal is { } assignedLocal && !localDelegates.IsEscaped(assignedLocal))
            {
                var sharedInvocationState = closure.OverwrittenInDefiningBlock
                    ? null
                    : localDelegates.GetInvocationState(assignedLocal);
                if (closure.DirectInvocationState is not null || sharedInvocationState is not null)
                {
                    closureState = CreateState();
                    if (closure.DirectInvocationState is not null)
                    {
                        MergeSymbolEntries(closureState, closure.DirectInvocationState);
                    }

                    if (sharedInvocationState is not null)
                    {
                        MergeSymbolEntries(closureState, sharedInvocationState);
                    }
                }
                else
                {
                    closureState = CloneState(closure.Snapshot);
                }
            }
            else
            {
                closureState = CloneState(closure.Snapshot);
                if (closure.SameBlockTaint is not null)
                {
                    MergeSymbolEntries(closureState, closure.SameBlockTaint);
                }

                MergeReachableSymbolTaints(
                    cfg,
                    closure.BlockOrdinal,
                    blockTaints,
                    tryToCatchOrdinals,
                    tryToFinallyOrdinals,
                    finallyExitTargets,
                    closureState);
            }

            if (closure.Lambda is not null)
            {
                AnalyzeControlFlowGraph(
                    cfg.GetAnonymousFunctionControlFlowGraph(closure.Lambda),
                    context,
                    symbols,
                    closureState,
                    localDelegates,
                    localFunctions,
                    reportDiagnostics,
                    runFixpoint: false);
            }
            else if (closure.LocalFunction is not null)
            {
                localFunctions.Record(closure.LocalFunction, closureState);
            }
        }
    }

    private static void DrainFlowWorklist(
        in System.Collections.Immutable.ImmutableArray<BasicBlock> blocks,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<CaptureId, HashSet<ISymbol>> captureTargets,
        Dictionary<CaptureId, QuantitySource?[]> captureTupleSources,
        Dictionary<int, List<int>> tryToCatchOrdinals,
        Dictionary<int, List<int>>? tryToFinallyOrdinals,
        Dictionary<int, Dictionary<object, QuantitySource>>? finallyExceptionSeeds,
        in FlowWorklist flow,
        bool propagateFinallyExits)
    {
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
            var walk = new WalkContext(
                context,
                symbols,
                state,
                captureTargets,
                captureTupleSources,
                pendingDiagnostics: null,
                null,
                null,
                null,
                null,
                null);
            tryToCatchOrdinals.TryGetValue(ordinal, out var catchOrdinals);
            List<int>? finallyOrdinals = null;
            tryToFinallyOrdinals?.TryGetValue(ordinal, out finallyOrdinals);

            PropagateExceptionHandlers(catchOrdinals, finallyOrdinals, finallyExceptionSeeds, state, in flow);

            foreach (var operation in block.Operations)
            {
                WalkOperation(operation, in walk);
                PropagateExceptionHandlers(catchOrdinals, finallyOrdinals, finallyExceptionSeeds, state, in flow);
            }

            if (block.BranchValue is not null)
            {
                WalkOperation(block.BranchValue, in walk);
                PropagateExceptionHandlers(catchOrdinals, finallyOrdinals, finallyExceptionSeeds, state, in flow);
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

            if (propagateFinallyExits && IsFinallyExitBlock(block, out var finallyRegion))
            {
                flow.RecordFinallyExit(finallyRegion, state);
            }
        }
    }

    private static void PropagateExceptionHandlers(
        List<int>? catchOrdinals,
        List<int>? finallyOrdinals,
        Dictionary<int, Dictionary<object, QuantitySource>>? finallyExceptionSeeds,
        Dictionary<object, QuantitySource> state,
        in FlowWorklist flow)
    {
        flow.PropagateToTargets(catchOrdinals, state);
        if (finallyOrdinals is null || finallyExceptionSeeds is null || state.Count == 0)
        {
            return;
        }

        foreach (var finallyOrdinal in finallyOrdinals)
        {
            if (!finallyExceptionSeeds.TryGetValue(finallyOrdinal, out var seed))
            {
                seed = CreateState();
                finallyExceptionSeeds[finallyOrdinal] = seed;
            }

            MergeSymbolEntries(seed, state);
        }
    }

    private static void FlushPendingDiagnostics(
        List<PendingDiagnostic?>? pendingDiagnostics,
        OperationBlockAnalysisContext context)
    {
        if (pendingDiagnostics is not { Count: > 0, })
        {
            return;
        }

        foreach (var entry in pendingDiagnostics)
        {
            if (entry is not { } pending)
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                pending.Descriptor,
                pending.Location,
                pending.TypeName,
                pending.CalculationName));
        }

        pendingDiagnostics.Clear();
    }

    private static WalkResult WalkOperation(IOperation operation, in WalkContext walk)
    {
        var cancellationToken = walk.Context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();

        switch (operation)
        {
            case IFlowCaptureOperation capture:
                var capturedResult = capture.Value is ILocalReferenceOperation { Type.TypeKind: TypeKind.Delegate, }
                    ? default
                    : WalkOperation(capture.Value, in walk);
                AddCaptureTargets(capture.Id, capture.Value, walk.CaptureTargets);
                var tupleSources = GetTupleElementSources(
                    capture.Value,
                    walk.State,
                    walk.CaptureTupleSources,
                    walk.Symbols,
                    cancellationToken);
                if (tupleSources is not null)
                {
                    MergeCaptureTupleSources(capture.Id, tupleSources, walk.CaptureTupleSources);
                }

                SetState(walk.State, capture.Id, capturedResult.Source);
                return capturedResult;

            case IVariableDeclaratorOperation declarator:
                if (declarator.Initializer is not null)
                {
                    var closuresBefore = walk.DeferredClosures?.Count ?? 0;
                    var initSource = WalkOperation(declarator.Initializer.Value, in walk).Source;
                    AssignDeferredClosureLocal(declarator.Symbol, declarator.Initializer.Value, closuresBefore, in walk);
                    SetSymbolState(declarator.Symbol, initSource, in walk);
                }

                return default;

            case ISimpleAssignmentOperation assignment:
                var closuresBeforeAssign = walk.DeferredClosures?.Count ?? 0;
                var assignedResult = WalkOperation(assignment.Value, in walk);
                if (assignment.Target is ILocalReferenceOperation assignedLocal)
                {
                    AssignDeferredClosureLocal(assignedLocal.Local, assignment.Value, closuresBeforeAssign, in walk);
                }

                if (!AssignTrackedTarget(assignment.Target, assignedResult.Source, in walk))
                {
                    WalkOperation(assignment.Target, in walk);
                }

                return assignedResult;

            case IDeconstructionAssignmentOperation deconstruction:
                WalkOperation(deconstruction.Value, in walk);
                var readState = CloneState(walk.State);
                ApplyDeconstructionAssignment(deconstruction.Target, deconstruction.Value, readState, in walk);
                return default;

            case IIsPatternOperation isPattern:
                WalkOperation(isPattern.Value, in walk);
                ApplyPatternBinding(isPattern.Pattern, isPattern.Value, in walk);
                WalkOperation(isPattern.Pattern, in walk);
                return default;

            case IFlowAnonymousFunctionOperation flowLambda:
                walk.DeferredClosures?.Add(new(flowLambda, localFunction: null, CloneSymbolState(walk.State)));
                return default;

            case IMethodReferenceOperation { Method.MethodKind: MethodKind.LocalFunction, } localFuncRef:
                walk.DeferredClosures?.Add(new(lambda: null, localFuncRef.Method, CloneSymbolState(walk.State)));
                return default;

            case IArgumentOperation argument:
                var argValueResult = WalkOperation(argument.Value, in walk);
                if (argument.Parameter?.RefKind == RefKind.Out)
                {
                    if (TryGetSingleTrackedSymbol(argument.Value, walk.CaptureTargets) is { } outSymbol)
                    {
                        walk.State.Remove(outSymbol);
                    }

                    return default;
                }

                return argValueResult;

            case ILocalReferenceOperation local:
                if (local.Type?.TypeKind == TypeKind.Delegate)
                {
                    walk.LocalDelegates?.MarkEscaped(local.Local);
                }

                return walk.State.TryGetValue(local.Local, out var localSource) ? new(localSource) : default;

            case IParameterReferenceOperation parameter:
                return walk.State.TryGetValue(parameter.Parameter, out var paramSource) ? new(paramSource) : default;

            case IFlowCaptureReferenceOperation captureRef:
                if (captureRef.Type?.TypeKind == TypeKind.Delegate
                    && walk.LocalDelegates is not null
                    && walk.CaptureTargets.TryGetValue(captureRef.Id, out var capturedDelegates))
                {
                    foreach (var symbol in capturedDelegates)
                    {
                        if (symbol is ILocalSymbol delegateLocal)
                        {
                            walk.LocalDelegates.MarkEscaped(delegateLocal);
                        }
                    }
                }

                return walk.State.TryGetValue(captureRef.Id, out var captureSource) ? new(captureSource) : default;

            case IIsNullOperation isNull
                when isNull.Operand is IFlowCaptureReferenceOperation { Type.TypeKind: TypeKind.Delegate, }
                    or ILocalReferenceOperation { Type.TypeKind: TypeKind.Delegate, }:
                return default;

            case IParenthesizedOperation parenthesized:
                return WalkOperation(parenthesized.Operand, in walk);

            case IConversionOperation conversion:
                var operandResult = WalkOperation(conversion.Operand, in walk);
                if (!IsNumeric(conversion.Type, walk.Symbols))
                {
                    return default;
                }

                return FindDirectSource(conversion, walk.Symbols) is { } directConversionSource
                    ? new(directConversionSource)
                    : operandResult;

            case IPropertyReferenceOperation property
                when property.Property.Name == "Value"
                    && property.Instance is not null
                    && IsNullableValueType(property.Instance.Type):
                return WalkOperation(property.Instance, in walk);

            case IInvocationOperation nullableGet
                when nullableGet.TargetMethod.Name == "GetValueOrDefault"
                    && nullableGet.Instance is not null
                    && IsNullableValueType(nullableGet.Instance.Type):
                var nullableInstanceResult = WalkOperation(nullableGet.Instance, in walk);
                var fallbackArgResult = nullableGet.Arguments.Length == 1
                    ? WalkOperation(nullableGet.Arguments[0], in walk)
                    : default;
                return nullableInstanceResult.Source is not null ? nullableInstanceResult : fallbackArgResult;

            case IInvocationOperation delegateInvoke
                when delegateInvoke.TargetMethod.ContainingType?.TypeKind == TypeKind.Delegate
                    && delegateInvoke.Instance is not null
                    && TryGetSingleTrackedSymbol(delegateInvoke.Instance, walk.CaptureTargets) is ILocalSymbol delegateLocal:
                foreach (var argument in delegateInvoke.Arguments)
                {
                    WalkOperation(argument, in walk);
                }

                if (walk.ActiveBlockClosures is not null
                    && walk.ActiveBlockClosures.TryGetValue(delegateLocal, out var activeClosure))
                {
                    activeClosure.RecordDirectInvocation(walk.State);
                }
                else
                {
                    walk.LocalDelegates?.RecordInvocation(delegateLocal, walk.State);
                }

                return default;
        }

        if (TryGetCalculationName(operation, walk.Symbols, out var calculationName))
        {
            return WalkCalculation(operation, calculationName!, in walk);
        }

        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, in walk);
        }

        if (operation is IInvocationOperation { TargetMethod.MethodKind: MethodKind.LocalFunction, } localCall)
        {
            walk.LocalFunctions?.Record(localCall.TargetMethod, walk.State);
            return default;
        }

        return new(FindDirectSource(operation, walk.Symbols));
    }

    private static WalkResult WalkCalculation(
        IOperation operation,
        string calculationName,
        in WalkContext walk)
    {
        List<int>? coveredDiagnostics = null;
        QuantitySource? source = null;
        QuantitySource? preservedSource = null;

        switch (operation)
        {
            case IInvocationOperation invocation:
                if (invocation.Instance is not null)
                {
                    WalkOperation(invocation.Instance, in walk);
                }

                var hasSelectedAlternative = false;
                var hasSelectedPreservedAlternative = false;
                for (var index = 0; index < invocation.Arguments.Length; index++)
                {
                    var argument = invocation.Arguments[index];
                    if (argument.Parameter?.RefKind == RefKind.Out)
                    {
                        WalkOperation(argument, in walk);
                        continue;
                    }

                    var argSource = EvaluateOperand(argument, in walk, ref coveredDiagnostics);
                    if (argSource is null)
                    {
                        continue;
                    }

                    var hasArgAlternative = HasQuantityAlternative(invocation, argSource.Value, walk.Symbols);
                    if (!hasSelectedAlternative && hasArgAlternative)
                    {
                        source = argSource;
                        hasSelectedAlternative = true;
                    }
                    else
                    {
                        source ??= argSource;
                    }

                    if (!PreservesArgumentDimension(invocation, index))
                    {
                        continue;
                    }

                    if (!hasSelectedPreservedAlternative && hasArgAlternative)
                    {
                        preservedSource = argSource;
                        hasSelectedPreservedAlternative = true;
                    }
                    else
                    {
                        preservedSource ??= argSource;
                    }
                }

                break;

            case IBinaryOperation binary:
                var leftSource = EvaluateOperand(binary.LeftOperand, in walk, ref coveredDiagnostics);
                var rightSource = EvaluateOperand(binary.RightOperand, in walk, ref coveredDiagnostics);
                source = leftSource ?? rightSource;
                if (PreservesBinaryQuantityDimension(binary.OperatorKind, leftSource is not null, rightSource is not null))
                {
                    preservedSource = source;
                }

                break;

            case ICompoundAssignmentOperation compound:
                var targetSource = EvaluateOperand(compound.Target, in walk, ref coveredDiagnostics);
                var valueSource = EvaluateOperand(compound.Value, in walk, ref coveredDiagnostics);
                source = targetSource ?? valueSource;
                if (PreservesBinaryQuantityDimension(compound.OperatorKind, targetSource is not null, valueSource is not null))
                {
                    preservedSource = source;
                }

                break;

            case IUnaryOperation unary:
                source = EvaluateOperand(unary.Operand, in walk, ref coveredDiagnostics);
                preservedSource = source;
                break;

            case IIncrementOrDecrementOperation increment:
                source = EvaluateOperand(increment.Target, in walk, ref coveredDiagnostics);
                preservedSource = source;
                break;
        }

        if (source is null)
        {
            return default;
        }

        var hasAlternative = HasQuantityAlternative(operation, source.Value, walk.Symbols);
        int? diagnosticIndex = null;
        if (walk.PendingDiagnostics is { } pending)
        {
            var descriptor = hasAlternative ? Rule : UncoveredRule;
            RemoveCoveredDiagnostics(pending, coveredDiagnostics, descriptor.DefaultSeverity);
            diagnosticIndex = pending.Count;
            pending.Add(new PendingDiagnostic(descriptor, operation.Syntax.GetLocation(), source.Value.Type.Name, calculationName));
        }

        QuantitySource? propagatedSource = null;
        if (preservedSource is not null)
        {
            propagatedSource = HasQuantityAlternative(operation, preservedSource.Value, walk.Symbols)
                ? preservedSource
                : new QuantitySource(preservedSource.Value.Type, isBaseValue: false);
        }

        if (operation is ICompoundAssignmentOperation compoundAssignment)
        {
            AssignTrackedTarget(compoundAssignment.Target, propagatedSource, in walk);
        }

        return new(propagatedSource, propagatedSource is not null ? diagnosticIndex : null);
    }

    private static QuantitySource? EvaluateOperand(
        IOperation operand,
        in WalkContext walk,
        ref List<int>? coveredDiagnostics)
    {
        var operandResult = WalkOperation(operand, in walk);
        if (operandResult.Source is not null && operandResult.DiagnosticIndex is { } diagnosticIndex)
        {
            coveredDiagnostics ??= [];
            coveredDiagnostics.Add(diagnosticIndex);
        }

        return operandResult.Source;
    }

    private static void RemoveCoveredDiagnostics(
        List<PendingDiagnostic?> pending,
        List<int>? coveredDiagnostics,
        DiagnosticSeverity severity)
    {
        if (coveredDiagnostics is null)
        {
            return;
        }

        foreach (var diagIndex in coveredDiagnostics)
        {
            if (pending[diagIndex] is { } diag && diag.Descriptor.DefaultSeverity <= severity)
            {
                pending[diagIndex] = null;
            }
        }
    }

    private static void ApplyDeconstructionAssignment(
        IOperation target,
        IOperation value,
        Dictionary<object, QuantitySource> readState,
        in WalkContext walk)
    {
        if (target is IDeclarationExpressionOperation declaration)
        {
            target = declaration.Expression;
        }

        if (target is ITupleOperation targetTuple)
        {
            if (UnwrapTuple(value) is { } valueTuple)
            {
                var count = Math.Min(targetTuple.Elements.Length, valueTuple.Elements.Length);
                for (var index = 0; index < count; index++)
                {
                    ApplyDeconstructionAssignment(targetTuple.Elements[index], valueTuple.Elements[index], readState, in walk);
                }

                for (var index = count; index < targetTuple.Elements.Length; index++)
                {
                    ClearDeconstructionTarget(targetTuple.Elements[index], in walk);
                }

                return;
            }

            if (GetTupleElementSources(value, readState, walk.CaptureTupleSources, walk.Symbols, walk.Context.CancellationToken)
                is { } tupleSources)
            {
                var count = Math.Min(targetTuple.Elements.Length, tupleSources.Length);
                for (var index = 0; index < count; index++)
                {
                    var elementTarget = targetTuple.Elements[index] is IDeclarationExpressionOperation elementDecl
                        ? elementDecl.Expression
                        : targetTuple.Elements[index];
                    if (elementTarget is ITupleOperation)
                    {
                        ClearDeconstructionTarget(elementTarget, in walk);
                    }
                    else if (!AssignTrackedTarget(elementTarget, tupleSources[index], in walk))
                    {
                        WalkOperation(elementTarget, in walk);
                    }
                }

                for (var index = count; index < targetTuple.Elements.Length; index++)
                {
                    ClearDeconstructionTarget(targetTuple.Elements[index], in walk);
                }

                return;
            }

            ClearDeconstructionTarget(targetTuple, in walk);
            return;
        }

        var source = FindSource(value, readState, walk.Symbols, walk.Context.CancellationToken);
        if (AssignTrackedTarget(target, source, in walk))
        {
            return;
        }

        WalkOperation(target, in walk);
    }

    private static void ClearDeconstructionTarget(IOperation target, in WalkContext walk)
    {
        if (target is IDeclarationExpressionOperation declaration)
        {
            target = declaration.Expression;
        }

        if (target is ITupleOperation tuple)
        {
            foreach (var element in tuple.Elements)
            {
                ClearDeconstructionTarget(element, in walk);
            }

            return;
        }

        if (AssignTrackedTarget(target, source: null, in walk))
        {
            return;
        }

        WalkOperation(target, in walk);
    }

    private static bool AssignTrackedTarget(IOperation target, QuantitySource? source, in WalkContext walk)
    {
        switch (target)
        {
            case ILocalReferenceOperation local:
                SetSymbolState(local.Local, source, in walk);
                return true;

            case IParameterReferenceOperation parameter:
                SetSymbolState(parameter.Parameter, source, in walk);
                return true;

            case IFlowCaptureReferenceOperation capture:
                SetState(walk.State, capture.Id, source);
                if (walk.CaptureTargets.TryGetValue(capture.Id, out var targets))
                {
                    if (source is not null)
                    {
                        foreach (var symbol in targets)
                        {
                            if (targets.Count == 1)
                            {
                                SetState(walk.State, symbol, source);
                            }
                            else
                            {
                                MergeEntry(walk.State, symbol, source.Value);
                            }

                            RecordSymbolTaint(symbol, source.Value, in walk);
                        }
                    }
                    else if (targets.Count == 1)
                    {
                        walk.State.Remove(GetSingleSymbol(targets));
                    }
                }

                return true;

            default:
                return false;
        }
    }

    private static void SetSymbolState(ISymbol symbol, QuantitySource? source, in WalkContext walk)
    {
        SetState(walk.State, symbol, source);
        if (source is null)
        {
            return;
        }

        RecordSymbolTaint(symbol, source.Value, in walk);
    }

    private static void AssignDeferredClosureLocal(
        ILocalSymbol local,
        IOperation value,
        int closuresBefore,
        in WalkContext walk)
    {
        if (walk.ActiveBlockClosures is not null
            && walk.ActiveBlockClosures.TryGetValue(local, out var previousClosure))
        {
            previousClosure.OverwrittenInDefiningBlock = true;
            walk.ActiveBlockClosures.Remove(local);
        }

        if (walk.DeferredClosures is null
            || walk.DeferredClosures.Count != closuresBefore + 1
            || !IsDirectDelegateExpression(value))
        {
            return;
        }

        var closure = walk.DeferredClosures[closuresBefore];
        closure.AssignedLocal = local;
        if (walk.ActiveBlockClosures is null)
        {
            return;
        }

        walk.ActiveBlockClosures[local] = closure;
    }

    private static bool IsDirectDelegateExpression(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IDelegateCreationOperation creation:
                    operation = creation.Target;
                    continue;

                case IConversionOperation conversion:
                    operation = conversion.Operand;
                    continue;

                case IParenthesizedOperation parenthesized:
                    operation = parenthesized.Operand;
                    continue;

                case IFlowAnonymousFunctionOperation:
                case IMethodReferenceOperation { Method.MethodKind: MethodKind.LocalFunction, }:
                    return true;

                default:
                    return false;
            }
        }
    }

    private static void RecordSymbolTaint(ISymbol symbol, in QuantitySource source, in WalkContext walk)
    {
        if (walk.BlockTaint is not null)
        {
            MergeEntry(walk.BlockTaint, symbol, source);
        }

        if (walk.DeferredClosures is null)
        {
            return;
        }

        foreach (var closure in walk.DeferredClosures)
        {
            if (closure.BlockOrdinal < 0)
            {
                closure.RecordSameBlockTaint(symbol, source);
            }
        }
    }

    private static bool IsAlwaysMatchingPattern(IOperation? branchValue)
    {
        if (branchValue is not IIsPatternOperation isPattern)
        {
            return false;
        }

        var valueType = isPattern.Value.Type;
        var isNonNullableValue = valueType is { IsValueType: true, } && !IsNullableValueType(valueType);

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

    private static void CollectExceptionHandlerRegions(
        ControlFlowRegion region,
        Dictionary<int, List<int>> catchMap,
        Dictionary<int, List<int>> finallyMap)
    {
        if (region.Kind is ControlFlowRegionKind.TryAndCatch or ControlFlowRegionKind.TryAndFinally)
        {
            ControlFlowRegion? tryRegion = null;
            List<int>? handlerEntries = null;
            var targetMap = region.Kind == ControlFlowRegionKind.TryAndCatch ? catchMap : finallyMap;

            foreach (var nested in region.NestedRegions)
            {
                if (nested.Kind == ControlFlowRegionKind.Try)
                {
                    tryRegion = nested;
                }
                else if (nested.Kind is ControlFlowRegionKind.Catch
                    or ControlFlowRegionKind.FilterAndHandler
                    or ControlFlowRegionKind.Finally)
                {
                    handlerEntries ??= [];
                    handlerEntries.Add(nested.FirstBlockOrdinal);
                }
            }

            if (tryRegion is not null && handlerEntries is not null)
            {
                for (var ordinal = tryRegion.FirstBlockOrdinal; ordinal <= tryRegion.LastBlockOrdinal; ordinal++)
                {
                    if (!targetMap.TryGetValue(ordinal, out var list))
                    {
                        list = [];
                        targetMap[ordinal] = list;
                    }

                    list.AddRange(handlerEntries);
                }
            }
        }

        foreach (var nested in region.NestedRegions)
        {
            CollectExceptionHandlerRegions(nested, catchMap, finallyMap);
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
        Dictionary<int, List<int>> tryToFinallyOrdinals,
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
        EnqueueReachableSuccessors(
            cfg.Blocks[startOrdinal],
            tryToCatchOrdinals,
            tryToFinallyOrdinals,
            finallyExitTargets,
            visited,
            queue);

        while (queue.Count > 0)
        {
            var ordinal = queue.Dequeue();
            if (blockTaints[ordinal] is { } blockState)
            {
                MergeSymbolEntries(target, blockState);
            }

            EnqueueReachableSuccessors(
                cfg.Blocks[ordinal],
                tryToCatchOrdinals,
                tryToFinallyOrdinals,
                finallyExitTargets,
                visited,
                queue);
        }
    }

    private static void EnqueueReachableSuccessors(
        BasicBlock block,
        Dictionary<int, List<int>> tryToCatchOrdinals,
        Dictionary<int, List<int>> tryToFinallyOrdinals,
        IReadOnlyDictionary<ControlFlowRegion, HashSet<int>> finallyExitTargets,
        bool[] visited,
        Queue<int> queue)
    {
        EnqueueBranch(block.FallThroughSuccessor);
        EnqueueBranch(block.ConditionalSuccessor);
        EnqueueHandlers(tryToCatchOrdinals);
        EnqueueHandlers(tryToFinallyOrdinals);

        if (!IsFinallyExitBlock(block, out var finallyRegion)
            || !finallyExitTargets.TryGetValue(finallyRegion, out var exitTargets))
        {
            return;
        }

        foreach (var exitTarget in exitTargets)
        {
            Enqueue(exitTarget);
        }

        void EnqueueHandlers(Dictionary<int, List<int>> map)
        {
            if (!map.TryGetValue(block.Ordinal, out var ordinals))
            {
                return;
            }

            foreach (var handlerOrdinal in ordinals)
            {
                Enqueue(handlerOrdinal);
            }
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

    private static bool MergeSymbolEntries(
        Dictionary<object, QuantitySource> target,
        Dictionary<object, QuantitySource> source)
    {
        var changed = false;
        foreach (var pair in source)
        {
            if (pair.Key is ISymbol && MergeEntry(target, pair.Key, pair.Value))
            {
                changed = true;
            }
        }

        return changed;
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

    private sealed class LocalFunctionTracker
    {
        private readonly Dictionary<IMethodSymbol, Dictionary<object, QuantitySource>> _states = new(SymbolEqualityComparer.Default);

        public bool Changed { get; set; }

        public Dictionary<object, QuantitySource>? GetState(IMethodSymbol method)
        {
            return _states.TryGetValue(method, out var state) ? state : null;
        }

        public void Record(IMethodSymbol method, Dictionary<object, QuantitySource> state)
        {
            if (!_states.TryGetValue(method, out var target))
            {
                target = CreateState();
                _states[method] = target;
            }

            if (!MergeSymbolEntries(target, state))
            {
                return;
            }

            Changed = true;
        }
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

            if (branch.Destination is not { } destination)
            {
                return;
            }

            MergeIntoTarget(destination.Ordinal, state);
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

        public void MergeIntoTarget(int targetOrdinal, Dictionary<object, QuantitySource> source)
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

    private static void MergeCaptureTupleSources(
        CaptureId captureId,
        QuantitySource?[] incoming,
        Dictionary<CaptureId, QuantitySource?[]> captureTupleSources)
    {
        if (!captureTupleSources.TryGetValue(captureId, out var existing) || existing.Length != incoming.Length)
        {
            captureTupleSources[captureId] = incoming;
            return;
        }

        for (var index = 0; index < incoming.Length; index++)
        {
            if (incoming[index] is not { } incomingSource)
            {
                continue;
            }

            if (existing[index] is not { } existingSource)
            {
                existing[index] = incomingSource;
                continue;
            }

            var preferredType = existingSource.Type.TypeKind == TypeKind.TypeParameter
                && incomingSource.Type.TypeKind != TypeKind.TypeParameter
                ? incomingSource.Type
                : existingSource.Type;
            existing[index] = new(preferredType, existingSource.IsBaseValue && incomingSource.IsBaseValue);
        }
    }

    private readonly struct WalkContext(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<object, QuantitySource> state,
        Dictionary<CaptureId, HashSet<ISymbol>> captureTargets,
        Dictionary<CaptureId, QuantitySource?[]> captureTupleSources,
        List<PendingDiagnostic?>? pendingDiagnostics,
        Dictionary<object, QuantitySource>? blockTaint,
        List<DeferredClosure>? deferredClosures,
        Dictionary<ILocalSymbol, DeferredClosure>? activeBlockClosures,
        LocalDelegateTracker? localDelegates,
        LocalFunctionTracker? localFunctions)
    {
        public OperationBlockAnalysisContext Context { get; } = context;

        public WellKnownSymbols Symbols { get; } = symbols;

        public Dictionary<object, QuantitySource> State { get; } = state;

        public Dictionary<CaptureId, HashSet<ISymbol>> CaptureTargets { get; } = captureTargets;

        public Dictionary<CaptureId, QuantitySource?[]> CaptureTupleSources { get; } = captureTupleSources;

        public List<PendingDiagnostic?>? PendingDiagnostics { get; } = pendingDiagnostics;

        public Dictionary<object, QuantitySource>? BlockTaint { get; } = blockTaint;

        public List<DeferredClosure>? DeferredClosures { get; } = deferredClosures;

        public Dictionary<ILocalSymbol, DeferredClosure>? ActiveBlockClosures { get; } = activeBlockClosures;

        public LocalDelegateTracker? LocalDelegates { get; } = localDelegates;

        public LocalFunctionTracker? LocalFunctions { get; } = localFunctions;
    }

    private sealed class LocalDelegateTracker
    {
        private readonly HashSet<ILocalSymbol> _escaped = new(SymbolEqualityComparer.Default);

        private readonly Dictionary<ILocalSymbol, Dictionary<object, QuantitySource>> _invocationStates =
            new(SymbolEqualityComparer.Default);

        public bool Changed { get; set; }

        public void MarkEscaped(ILocalSymbol local)
        {
            if (!_escaped.Add(local))
            {
                return;
            }

            Changed = true;
        }

        public bool IsEscaped(ILocalSymbol local)
        {
            return _escaped.Contains(local);
        }

        public void RecordInvocation(ILocalSymbol local, Dictionary<object, QuantitySource> state)
        {
            if (!_invocationStates.TryGetValue(local, out var target))
            {
                target = CreateState();
                _invocationStates[local] = target;
            }

            if (!MergeSymbolEntries(target, state))
            {
                return;
            }

            Changed = true;
        }

        public Dictionary<object, QuantitySource>? GetInvocationState(ILocalSymbol local)
        {
            return _invocationStates.TryGetValue(local, out var state) ? state : null;
        }
    }

    private readonly struct WalkResult(QuantitySource? source, int? diagnosticIndex = null)
    {
        public QuantitySource? Source { get; } = source;

        public int? DiagnosticIndex { get; } = diagnosticIndex;
    }

    private readonly struct PendingDiagnostic(
        DiagnosticDescriptor descriptor,
        Location location,
        string typeName,
        string calculationName)
    {
        public DiagnosticDescriptor Descriptor { get; } = descriptor;

        public Location Location { get; } = location;

        public string TypeName { get; } = typeName;

        public string CalculationName { get; } = calculationName;
    }

    private sealed class TaintKeyComparer : IEqualityComparer<object>
    {
        public static TaintKeyComparer Instance { get; } = new();

        public new bool Equals(object? x, object? y)
        {
            return x is ISymbol sx && y is ISymbol sy
                ? SymbolEqualityComparer.Default.Equals(sx, sy)
                : EqualityComparer<object?>.Default.Equals(x, y);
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

        public Dictionary<object, QuantitySource>? SameBlockTaint { get; private set; }

        public ILocalSymbol? AssignedLocal { get; set; }

        public bool OverwrittenInDefiningBlock { get; set; }

        public Dictionary<object, QuantitySource>? DirectInvocationState { get; private set; }

        public int BlockOrdinal { get; set; } = -1;

        public void RecordSameBlockTaint(ISymbol symbol, in QuantitySource source)
        {
            SameBlockTaint ??= CreateState();
            MergeEntry(SameBlockTaint, symbol, source);
        }

        public void RecordDirectInvocation(Dictionary<object, QuantitySource> state)
        {
            DirectInvocationState ??= CreateState();
            MergeSymbolEntries(DirectInvocationState, state);
        }
    }
}