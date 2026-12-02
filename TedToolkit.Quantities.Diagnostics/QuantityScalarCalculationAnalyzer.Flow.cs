// -----------------------------------------------------------------------
// <copyright file="QuantityScalarCalculationAnalyzer.Flow.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TedToolkit.Quantities.Diagnostics;

public sealed partial class QuantityScalarCalculationAnalyzer
{
    private static void AnalyzeBlock(OperationBlockAnalysisContext context, WellKnownSymbols symbols)
    {
        var scalarLocals = new Dictionary<ISymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        var deferredClosures = new List<DeferredClosure>();
        foreach (var block in context.OperationBlocks)
        {
            WalkBlockRoot(block, context, symbols, scalarLocals, deferredClosures);
        }

        for (var index = 0; index < deferredClosures.Count; index++)
        {
            var closure = deferredClosures[index];
            var closureLocals = CloneLocals(closure.SnapshotLocals);
            foreach (var child in closure.Operation.ChildOperations)
            {
                WalkBlockRoot(child, context, symbols, closureLocals, deferredClosures);
            }
        }
    }

    private static void WalkBlockRoot(
        IOperation root,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        List<DeferredClosure> deferredClosures)
    {
        if (!ContainsGoto(root))
        {
            WalkOperation(
                root,
                context,
                symbols,
                scalarLocals,
                enclosingReportedSeverity: null,
                reportDiagnostics: true,
                breakExits: null,
                continueExits: null,
                gotoState: null,
                deferredClosures);
            return;
        }

        var gotoState = new GotoState();
        for (var pass = 0; pass < 16; pass++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            gotoState.BeginPass();
            var passLocals = CloneLocals(scalarLocals);
            WalkOperation(
                root,
                context,
                symbols,
                passLocals,
                enclosingReportedSeverity: null,
                reportDiagnostics: false,
                breakExits: null,
                continueExits: null,
                gotoState,
                deferredClosures: null);

            if (!gotoState.HasBackwardGoto || !gotoState.Changed)
            {
                break;
            }
        }

        gotoState.BeginPass();
        WalkOperation(
            root,
            context,
            symbols,
            scalarLocals,
            enclosingReportedSeverity: null,
            reportDiagnostics: true,
            breakExits: null,
            continueExits: null,
            gotoState,
            deferredClosures);
    }

    private static void WalkOperation(
        IOperation operation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        DiagnosticSeverity? enclosingReportedSeverity,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures)
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        switch (operation)
        {
            case IVariableDeclaratorOperation declarator:
                if (declarator.Initializer is not null)
                {
                    WalkOperation(
                        declarator.Initializer.Value,
                        context,
                        symbols,
                        scalarLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        breakExits,
                        continueExits,
                        gotoState,
                        deferredClosures);
                    var initSource = FindValueSource(
                        declarator.Initializer.Value,
                        scalarLocals,
                        symbols,
                        context.CancellationToken);
                    SetTrackedSymbol(scalarLocals, declarator.Symbol, initSource, deferredClosures);
                }

                return;

            case ISimpleAssignmentOperation assignment:
                WalkOperation(
                    assignment.Value,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                if (TryGetTrackedSymbol(assignment.Target, out var assignedSymbol))
                {
                    var assignedSource = FindValueSource(
                        assignment.Value,
                        scalarLocals,
                        symbols,
                        context.CancellationToken);
                    SetTrackedSymbol(scalarLocals, assignedSymbol, assignedSource, deferredClosures);
                }
                else
                {
                    WalkOperation(
                        assignment.Target,
                        context,
                        symbols,
                        scalarLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        breakExits,
                        continueExits,
                        gotoState,
                        deferredClosures);
                }

                return;

            case ICoalesceAssignmentOperation coalesceAssignment:
                WalkOperation(
                    coalesceAssignment.Value,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                if (TryGetTrackedSymbol(coalesceAssignment.Target, out var coalesceSymbol))
                {
                    var coalesceSource = FindValueSource(
                        coalesceAssignment.Value,
                        scalarLocals,
                        symbols,
                        context.CancellationToken);
                    if (coalesceSource is not null)
                    {
                        if (!scalarLocals.ContainsKey(coalesceSymbol))
                        {
                            scalarLocals[coalesceSymbol] = coalesceSource;
                        }

                        PropagateTaintToDeferredClosures(coalesceSymbol, coalesceSource, deferredClosures);
                    }
                }
                else
                {
                    WalkOperation(
                        coalesceAssignment.Target,
                        context,
                        symbols,
                        scalarLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        breakExits,
                        continueExits,
                        gotoState,
                        deferredClosures);
                }

                return;

            case IDeconstructionAssignmentOperation deconstruction:
                WalkOperation(
                    deconstruction.Value,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                ApplyDeconstructionAssignment(
                    deconstruction.Target,
                    deconstruction.Value,
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                return;

            case IIsPatternOperation isPattern:
                WalkOperation(
                    isPattern.Value,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                ApplyPatternBinding(
                    isPattern.Pattern,
                    isPattern.Value,
                    scalarLocals,
                    symbols,
                    monotonic: false,
                    context.CancellationToken);
                WalkOperation(
                    isPattern.Pattern,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                return;

            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr, } logicalBinary:
                WalkCondition(
                    logicalBinary,
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures,
                    out var logicalTrueLocals,
                    out var logicalFalseLocals);
                MergeBranchLocals(scalarLocals, logicalTrueLocals, logicalFalseLocals);
                return;

            case IConditionalOperation conditional:
                WalkCondition(
                    conditional.Condition,
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures,
                    out var trueLocals,
                    out var falseLocals);
                var branchReportedSeverity = conditional.Type is not null ? enclosingReportedSeverity : null;
                WalkOperation(
                    conditional.WhenTrue,
                    context,
                    symbols,
                    trueLocals,
                    branchReportedSeverity,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);

                if (conditional.WhenFalse is not null)
                {
                    WalkOperation(
                        conditional.WhenFalse,
                        context,
                        symbols,
                        falseLocals,
                        branchReportedSeverity,
                        reportDiagnostics,
                        breakExits,
                        continueExits,
                        gotoState,
                        deferredClosures);
                }

                if (conditional.Type is null)
                {
                    var trueExits = AlwaysExits(conditional.WhenTrue);
                    var falseExits = conditional.WhenFalse is not null && AlwaysExits(conditional.WhenFalse);
                    if (trueExits && !falseExits)
                    {
                        ReplaceLocals(scalarLocals, falseLocals);
                    }
                    else if (!trueExits && falseExits)
                    {
                        ReplaceLocals(scalarLocals, trueLocals);
                    }
                    else
                    {
                        MergeBranchLocals(scalarLocals, trueLocals, falseLocals);
                    }
                }
                else
                {
                    MergeBranchLocals(scalarLocals, trueLocals, falseLocals);
                }

                return;

            case IBranchOperation { BranchKind: BranchKind.Break, }:
                breakExits?.Record(scalarLocals);
                return;

            case IBranchOperation { BranchKind: BranchKind.Continue, }:
                continueExits?.Record(scalarLocals);
                return;

            case IBranchOperation { BranchKind: BranchKind.GoTo, Target: { } targetLabel, }:
                gotoState?.RecordGoto(targetLabel, scalarLocals);
                return;

            case ILabeledOperation labeled:
                gotoState?.VisitLabel(labeled.Label, scalarLocals);
                if (labeled.Operation is not null)
                {
                    WalkOperation(
                        labeled.Operation,
                        context,
                        symbols,
                        scalarLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        breakExits,
                        continueExits,
                        gotoState,
                        deferredClosures);
                }

                return;

            case ISwitchOperation switchOperation:
                WalkSwitchOperation(
                    switchOperation,
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                return;

            case ISwitchExpressionOperation switchExpression:
                WalkSwitchExpressionOperation(
                    switchExpression,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                return;

            case ITryOperation tryOperation:
                WalkTryOperation(
                    tryOperation,
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                return;

            case ILoopOperation loopOperation:
                WalkLoopOperation(
                    loopOperation,
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                return;

            case IAnonymousFunctionOperation or ILocalFunctionOperation:
                if (!reportDiagnostics)
                {
                    return;
                }

                if (deferredClosures is not null)
                {
                    deferredClosures.Add(new(operation, CloneLocals(scalarLocals)));
                    return;
                }

                var capturedLocals = CloneLocals(scalarLocals);
                foreach (var child in operation.ChildOperations)
                {
                    WalkOperation(
                        child,
                        context,
                        symbols,
                        capturedLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics: true,
                        breakExits: null,
                        continueExits: null,
                        gotoState: null,
                        deferredClosures: null);
                }

                return;

            case IArgumentOperation argument when argument.Parameter?.RefKind is RefKind.Ref or RefKind.Out:
                WalkOperation(
                    argument.Value,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                if (UnwrapTrackedSymbol(argument.Value) is { } refSymbol)
                {
                    scalarLocals.Remove(refSymbol);
                }

                return;
        }

        if (TryGetCalculationName(operation, symbols, out var calculationName))
        {
            var nextSeverity = enclosingReportedSeverity;
            if (reportDiagnostics)
            {
                var source = FindCalculationOperandSource(
                    operation,
                    scalarLocals,
                    symbols,
                    context.CancellationToken);
                if (source is not null)
                {
                    var descriptor = HasQuantityAlternative(operation, source) ? Rule : UncoveredRule;
                    var severity = descriptor.DefaultSeverity;
                    if (enclosingReportedSeverity is null || severity > enclosingReportedSeverity)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            descriptor,
                            operation.Syntax.GetLocation(),
                            source.Name,
                            calculationName));
                        nextSeverity = severity;
                    }
                }
            }

            WalkCalculationChildren(
                operation,
                context,
                symbols,
                scalarLocals,
                nextSeverity,
                reportDiagnostics,
                breakExits,
                continueExits,
                gotoState,
                deferredClosures);
            return;
        }

        var childReportedSeverity = IsTransparentValueNode(operation, symbols)
            ? enclosingReportedSeverity
            : null;
        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(
                child,
                context,
                symbols,
                scalarLocals,
                childReportedSeverity,
                reportDiagnostics,
                breakExits,
                continueExits,
                gotoState,
                deferredClosures);
        }
    }

    private static void WalkCondition(
        IOperation condition,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> inputLocals,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures,
        out Dictionary<ISymbol, ITypeSymbol> trueLocals,
        out Dictionary<ISymbol, ITypeSymbol> falseLocals)
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        switch (condition)
        {
            case IParenthesizedOperation parenthesized:
                WalkCondition(
                    parenthesized.Operand,
                    context,
                    symbols,
                    inputLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures,
                    out trueLocals,
                    out falseLocals);
                return;

            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not, } notOperation:
                WalkCondition(
                    notOperation.Operand,
                    context,
                    symbols,
                    inputLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures,
                    out falseLocals,
                    out trueLocals);
                return;

            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd, } andOperation:
                WalkCondition(
                    andOperation.LeftOperand,
                    context,
                    symbols,
                    inputLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures,
                    out var andLeftTrue,
                    out var andLeftFalse);
                WalkCondition(
                    andOperation.RightOperand,
                    context,
                    symbols,
                    andLeftTrue,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures,
                    out trueLocals,
                    out var andRightFalse);
                falseLocals = CloneLocals(andLeftFalse);
                MergeInto(falseLocals, andRightFalse);
                return;

            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalOr, } orOperation:
                WalkCondition(
                    orOperation.LeftOperand,
                    context,
                    symbols,
                    inputLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures,
                    out var orLeftTrue,
                    out var orLeftFalse);
                WalkCondition(
                    orOperation.RightOperand,
                    context,
                    symbols,
                    orLeftFalse,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures,
                    out var orRightTrue,
                    out falseLocals);
                trueLocals = CloneLocals(orLeftTrue);
                MergeInto(trueLocals, orRightTrue);
                return;

            default:
                var nextLocals = CloneLocals(inputLocals);
                WalkOperation(
                    condition,
                    context,
                    symbols,
                    nextLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
                trueLocals = nextLocals;
                falseLocals = CloneLocals(nextLocals);
                return;
        }
    }

    private static void WalkSwitchOperation(
        ISwitchOperation switchOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BranchExitCollector? outerBreakExits,
        BranchExitCollector? continueExits,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures)
    {
        WalkOperation(
            switchOperation.Value,
            context,
            symbols,
            scalarLocals,
            enclosingReportedSeverity: null,
            reportDiagnostics,
            outerBreakExits,
            continueExits,
            gotoState,
            deferredClosures);

        var initialLocals = CloneLocals(scalarLocals);
        var caseEntryLocals = CloneLocals(initialLocals);
        if (ContainsGoto(switchOperation))
        {
            PropagateTaintedLocals(switchOperation, caseEntryLocals, symbols, context.CancellationToken);
        }

        var mergedLocals = new Dictionary<ISymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        var switchBreaks = new BranchExitCollector();
        var hasReachableExit = false;
        var hasDefaultClause = false;

        foreach (var switchCase in switchOperation.Cases)
        {
            var caseLocals = CloneLocals(caseEntryLocals);
            foreach (var clause in switchCase.Clauses)
            {
                if (IsCatchAllSwitchClause(clause, switchOperation.Value.Type))
                {
                    hasDefaultClause = true;
                }

                if (clause is IPatternCaseClauseOperation patternClause)
                {
                    ApplyPatternBinding(
                        patternClause.Pattern,
                        switchOperation.Value,
                        caseLocals,
                        symbols,
                        monotonic: false,
                        context.CancellationToken);
                }

                WalkOperation(
                    clause,
                    context,
                    symbols,
                    caseLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits: null,
                    continueExits: null,
                    gotoState,
                    deferredClosures);
            }

            var caseExits = false;
            foreach (var bodyOperation in switchCase.Body)
            {
                WalkOperation(
                    bodyOperation,
                    context,
                    symbols,
                    caseLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    switchBreaks,
                    continueExits,
                    gotoState,
                    deferredClosures);
                if (AlwaysExits(bodyOperation, treatBreakAsExit: true))
                {
                    caseExits = true;
                }
            }

            if (!caseExits)
            {
                MergeInto(mergedLocals, caseLocals);
                hasReachableExit = true;
            }
        }

        if (switchBreaks.HasExit)
        {
            MergeInto(mergedLocals, switchBreaks.Locals);
            hasReachableExit = true;
        }

        if (!hasDefaultClause)
        {
            MergeInto(mergedLocals, initialLocals);
            hasReachableExit = true;
        }

        if (!hasReachableExit)
        {
            return;
        }

        ReplaceLocals(scalarLocals, mergedLocals);
    }

    private static void WalkSwitchExpressionOperation(
        ISwitchExpressionOperation switchExpression,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        DiagnosticSeverity? enclosingReportedSeverity,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures)
    {
        WalkOperation(
            switchExpression.Value,
            context,
            symbols,
            scalarLocals,
            enclosingReportedSeverity: null,
            reportDiagnostics,
            breakExits,
            continueExits,
            gotoState,
            deferredClosures);

        if (switchExpression.Arms.Length == 0)
        {
            return;
        }

        var initialLocals = CloneLocals(scalarLocals);
        var mergedLocals = new Dictionary<ISymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var arm in switchExpression.Arms)
        {
            var armLocals = CloneLocals(initialLocals);
            ApplyPatternBinding(
                arm.Pattern,
                switchExpression.Value,
                armLocals,
                symbols,
                monotonic: false,
                context.CancellationToken);
            WalkOperation(
                arm.Pattern,
                context,
                symbols,
                armLocals,
                enclosingReportedSeverity: null,
                reportDiagnostics,
                breakExits,
                continueExits,
                gotoState,
                deferredClosures);
            if (arm.Guard is not null)
            {
                WalkOperation(
                    arm.Guard,
                    context,
                    symbols,
                    armLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
            }

            WalkOperation(
                arm.Value,
                context,
                symbols,
                armLocals,
                enclosingReportedSeverity,
                reportDiagnostics,
                breakExits,
                continueExits,
                gotoState,
                deferredClosures);
            MergeInto(mergedLocals, armLocals);
        }

        ReplaceLocals(scalarLocals, mergedLocals);
    }

    private static void WalkTryOperation(
        ITryOperation tryOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures)
    {
        var beforeTry = CloneLocals(scalarLocals);
        var tryLocals = CloneLocals(beforeTry);
        WalkOperation(
            tryOperation.Body,
            context,
            symbols,
            tryLocals,
            enclosingReportedSeverity: null,
            reportDiagnostics,
            breakExits,
            continueExits,
            gotoState,
            deferredClosures);

        var catchEntryLocals = CloneLocals(beforeTry);
        MergeInto(catchEntryLocals, tryLocals);
        PropagateTaintedLocals(tryOperation.Body, catchEntryLocals, symbols, context.CancellationToken);

        var mergedLocals = new Dictionary<ISymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        var hasReachableExit = false;

        if (!AlwaysExits(tryOperation.Body))
        {
            MergeInto(mergedLocals, tryLocals);
            hasReachableExit = true;
        }

        foreach (var catchClause in tryOperation.Catches)
        {
            var catchLocals = CloneLocals(catchEntryLocals);
            if (catchClause.Filter is not null)
            {
                WalkOperation(
                    catchClause.Filter,
                    context,
                    symbols,
                    catchLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
            }

            WalkOperation(
                catchClause.Handler,
                context,
                symbols,
                catchLocals,
                enclosingReportedSeverity: null,
                reportDiagnostics,
                breakExits,
                continueExits,
                gotoState,
                deferredClosures);
            if (!AlwaysExits(catchClause.Handler))
            {
                MergeInto(mergedLocals, catchLocals);
                hasReachableExit = true;
            }
        }

        if (hasReachableExit)
        {
            ReplaceLocals(scalarLocals, mergedLocals);
        }
        else
        {
            ReplaceLocals(scalarLocals, catchEntryLocals);
        }

        if (tryOperation.Finally is null)
        {
            return;
        }

        WalkOperation(
            tryOperation.Finally,
            context,
            symbols,
            scalarLocals,
            enclosingReportedSeverity: null,
            reportDiagnostics,
            breakExits,
            continueExits,
            gotoState,
            deferredClosures);
    }

    private static void WalkLoopOperation(
        ILoopOperation loopOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BranchExitCollector? outerBreakExits,
        BranchExitCollector? outerContinueExits,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures)
    {
        switch (loopOperation)
        {
            case IForLoopOperation forLoop:
                foreach (var before in forLoop.Before)
                {
                    WalkOperation(
                        before,
                        context,
                        symbols,
                        scalarLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        outerBreakExits,
                        outerContinueExits,
                        gotoState,
                        deferredClosures);
                }

                break;

            case IForEachLoopOperation forEachLoop:
                WalkOperation(
                    forEachLoop.Collection,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    outerBreakExits,
                    outerContinueExits,
                    gotoState,
                    deferredClosures);
                break;
        }

        var beforeLoop = CloneLocals(scalarLocals);
        var loopLocals = CloneLocals(beforeLoop);
        var loopBreaks = new BranchExitCollector();

        for (var pass = 0; pass < 16; pass++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var iterationLocals = CloneLocals(loopLocals);
            var iterationBreaks = new BranchExitCollector();
            var iterationContinues = new BranchExitCollector();
            WalkLoopIteration(
                loopOperation,
                context,
                symbols,
                iterationLocals,
                reportDiagnostics: false,
                iterationBreaks,
                iterationContinues,
                gotoState,
                deferredClosures: null);

            var changed = MergeIntoWithChangeTracking(loopLocals, iterationLocals);
            if (iterationContinues.HasExit)
            {
                changed |= MergeIntoWithChangeTracking(loopLocals, iterationContinues.Locals);
            }

            if (iterationBreaks.HasExit)
            {
                loopBreaks.Record(iterationBreaks.Locals);
            }

            if (!changed)
            {
                break;
            }
        }

        if (reportDiagnostics)
        {
            var reportContinues = new BranchExitCollector();
            WalkLoopIteration(
                loopOperation,
                context,
                symbols,
                loopLocals,
                reportDiagnostics: true,
                loopBreaks,
                reportContinues,
                gotoState,
                deferredClosures);
        }

        MergeBranchLocals(scalarLocals, beforeLoop, loopLocals);
        if (!loopBreaks.HasExit)
        {
            return;
        }

        MergeInto(scalarLocals, loopBreaks.Locals);
    }

    private static void WalkLoopIteration(
        ILoopOperation loopOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> loopLocals,
        bool reportDiagnostics,
        BranchExitCollector loopBreaks,
        BranchExitCollector loopContinues,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures)
    {
        switch (loopOperation)
        {
            case IForLoopOperation forLoop:
                if (forLoop.Condition is not null)
                {
                    WalkOperation(
                        forLoop.Condition,
                        context,
                        symbols,
                        loopLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues,
                        gotoState,
                        deferredClosures);
                }

                WalkOperation(
                    forLoop.Body,
                    context,
                    symbols,
                    loopLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    loopBreaks,
                    loopContinues,
                    gotoState,
                    deferredClosures);
                if (loopContinues.HasExit)
                {
                    MergeInto(loopLocals, loopContinues.Locals);
                }

                foreach (var atBottom in forLoop.AtLoopBottom)
                {
                    WalkOperation(
                        atBottom,
                        context,
                        symbols,
                        loopLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues,
                        gotoState,
                        deferredClosures);
                }

                return;

            case IForEachLoopOperation forEachLoop:
                WalkOperation(
                    forEachLoop.LoopControlVariable,
                    context,
                    symbols,
                    loopLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    loopBreaks,
                    loopContinues,
                    gotoState,
                    deferredClosures);
                foreach (var nextVariable in forEachLoop.NextVariables)
                {
                    WalkOperation(
                        nextVariable,
                        context,
                        symbols,
                        loopLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues,
                        gotoState,
                        deferredClosures);
                }

                WalkOperation(
                    forEachLoop.Body,
                    context,
                    symbols,
                    loopLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    loopBreaks,
                    loopContinues,
                    gotoState,
                    deferredClosures);
                if (loopContinues.HasExit)
                {
                    MergeInto(loopLocals, loopContinues.Locals);
                }

                return;

            case IWhileLoopOperation whileLoop:
                if (whileLoop.ConditionIsTop)
                {
                    if (whileLoop.Condition is not null)
                    {
                        WalkOperation(
                            whileLoop.Condition,
                            context,
                            symbols,
                            loopLocals,
                            enclosingReportedSeverity: null,
                            reportDiagnostics,
                            loopBreaks,
                            loopContinues,
                            gotoState,
                            deferredClosures);
                    }

                    WalkOperation(
                        whileLoop.Body,
                        context,
                        symbols,
                        loopLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues,
                        gotoState,
                        deferredClosures);
                    if (loopContinues.HasExit)
                    {
                        MergeInto(loopLocals, loopContinues.Locals);
                    }
                }
                else
                {
                    WalkOperation(
                        whileLoop.Body,
                        context,
                        symbols,
                        loopLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues,
                        gotoState,
                        deferredClosures);
                    if (loopContinues.HasExit)
                    {
                        MergeInto(loopLocals, loopContinues.Locals);
                    }

                    if (whileLoop.Condition is not null)
                    {
                        WalkOperation(
                            whileLoop.Condition,
                            context,
                            symbols,
                            loopLocals,
                            enclosingReportedSeverity: null,
                            reportDiagnostics,
                            loopBreaks,
                            loopContinues,
                            gotoState,
                            deferredClosures);
                    }
                }

                return;

            default:
                foreach (var child in loopOperation.ChildOperations)
                {
                    WalkOperation(
                        child,
                        context,
                        symbols,
                        loopLocals,
                        enclosingReportedSeverity: null,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues,
                        gotoState,
                        deferredClosures);
                }

                if (loopContinues.HasExit)
                {
                    MergeInto(loopLocals, loopContinues.Locals);
                }

                return;
        }
    }

    private static void PropagateTaintedLocals(
        IOperation operation,
        Dictionary<ISymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        while (PropagateTaintedLocalsPass(operation, locals, symbols, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static bool PropagateTaintedLocalsPass(
        IOperation operation,
        Dictionary<ISymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (operation is IAnonymousFunctionOperation or ILocalFunctionOperation)
        {
            return false;
        }

        var changed = false;
        switch (operation)
        {
            case IVariableDeclaratorOperation declarator when declarator.Initializer is not null:
                var initSource = FindValueSource(
                    declarator.Initializer.Value,
                    locals,
                    symbols,
                    cancellationToken);
                if (initSource is not null && !locals.ContainsKey(declarator.Symbol))
                {
                    locals[declarator.Symbol] = initSource;
                    changed = true;
                }

                break;

            case ISimpleAssignmentOperation assignment when TryGetTrackedSymbol(assignment.Target, out var assignedSymbol):
                var assignedSource = FindValueSource(assignment.Value, locals, symbols, cancellationToken);
                if (assignedSource is not null && !locals.ContainsKey(assignedSymbol))
                {
                    locals[assignedSymbol] = assignedSource;
                    changed = true;
                }

                break;

            case ICoalesceAssignmentOperation coalesceAssignment
                when TryGetTrackedSymbol(coalesceAssignment.Target, out var coalesceSymbol):
                var coalesceSource = FindValueSource(coalesceAssignment.Value, locals, symbols, cancellationToken);
                if (coalesceSource is not null && !locals.ContainsKey(coalesceSymbol))
                {
                    locals[coalesceSymbol] = coalesceSource;
                    changed = true;
                }

                break;

            case IDeconstructionAssignmentOperation deconstruction:
                changed |= PropagateDeconstructionLocals(deconstruction.Target, deconstruction.Value, locals, symbols, cancellationToken);
                break;

            case IIsPatternOperation isPattern:
                changed |= ApplyPatternBinding(
                    isPattern.Pattern,
                    isPattern.Value,
                    locals,
                    symbols,
                    monotonic: true,
                    cancellationToken);
                break;

            case ISwitchOperation switchOperation:
                foreach (var switchCase in switchOperation.Cases)
                {
                    foreach (var clause in switchCase.Clauses)
                    {
                        if (clause is IPatternCaseClauseOperation patternClause)
                        {
                            changed |= ApplyPatternBinding(
                                patternClause.Pattern,
                                switchOperation.Value,
                                locals,
                                symbols,
                                monotonic: true,
                                cancellationToken);
                        }
                    }
                }

                break;

            case ISwitchExpressionOperation switchExpression:
                foreach (var arm in switchExpression.Arms)
                {
                    changed |= ApplyPatternBinding(
                        arm.Pattern,
                        switchExpression.Value,
                        locals,
                        symbols,
                        monotonic: true,
                        cancellationToken);
                }

                break;
        }

        foreach (var child in operation.ChildOperations)
        {
            changed |= PropagateTaintedLocalsPass(child, locals, symbols, cancellationToken);
        }

        return changed;
    }

    private static void ApplyDeconstructionAssignment(
        IOperation target,
        IOperation value,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures)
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
                ApplyDeconstructionAssignment(
                    targetTuple.Elements[index],
                    valueTuple.Elements[index],
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
            }

            return;
        }

        if (TryGetTrackedSymbol(target, out var targetSymbol))
        {
            var source = FindValueSource(value, scalarLocals, symbols, context.CancellationToken);
            SetTrackedSymbol(scalarLocals, targetSymbol, source, deferredClosures);
            return;
        }

        WalkOperation(
            target,
            context,
            symbols,
            scalarLocals,
            enclosingReportedSeverity: null,
            reportDiagnostics,
            breakExits,
            continueExits,
            gotoState,
            deferredClosures);
    }

    private static bool PropagateDeconstructionLocals(
        IOperation target,
        IOperation value,
        Dictionary<ISymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (target is IDeclarationExpressionOperation declaration)
        {
            target = declaration.Expression;
        }

        if (target is ITupleOperation targetTuple && UnwrapTuple(value) is { } valueTuple)
        {
            var changed = false;
            var count = Math.Min(targetTuple.Elements.Length, valueTuple.Elements.Length);
            for (var index = 0; index < count; index++)
            {
                changed |= PropagateDeconstructionLocals(
                    targetTuple.Elements[index],
                    valueTuple.Elements[index],
                    locals,
                    symbols,
                    cancellationToken);
            }

            return changed;
        }

        if (!TryGetTrackedSymbol(target, out var targetSymbol))
        {
            return false;
        }

        var source = FindValueSource(value, locals, symbols, cancellationToken);
        if (source is null || locals.ContainsKey(targetSymbol))
        {
            return false;
        }

        locals[targetSymbol] = source;
        return true;
    }

    private static void WalkCalculationChildren(
        IOperation operation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        DiagnosticSeverity? enclosingReportedSeverity,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits,
        GotoState? gotoState,
        List<DeferredClosure>? deferredClosures)
    {
        if (operation is IInvocationOperation invocation)
        {
            if (invocation.Instance is not null)
            {
                WalkOperation(
                    invocation.Instance,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity: null,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
            }

            foreach (var argument in invocation.Arguments)
            {
                WalkOperation(
                    argument,
                    context,
                    symbols,
                    scalarLocals,
                    enclosingReportedSeverity,
                    reportDiagnostics,
                    breakExits,
                    continueExits,
                    gotoState,
                    deferredClosures);
            }

            return;
        }

        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(
                child,
                context,
                symbols,
                scalarLocals,
                enclosingReportedSeverity,
                reportDiagnostics,
                breakExits,
                continueExits,
                gotoState,
                deferredClosures);
        }
    }

    private static bool IsCatchAllSwitchClause(ICaseClauseOperation clause, ITypeSymbol? switchValueType)
    {
        if (clause is IDefaultCaseClauseOperation)
        {
            return true;
        }

        if (clause is not IPatternCaseClauseOperation { Guard: null, } patternClause)
        {
            return false;
        }

        return patternClause.Pattern switch
        {
            IDiscardPatternOperation => true,
            IDeclarationPatternOperation declaration =>
                declaration.MatchesNull
                || (IsNonNullableValueType(switchValueType)
                    && SymbolEqualityComparer.Default.Equals(declaration.MatchedType, switchValueType)),
            ITypePatternOperation typePattern =>
                IsNonNullableValueType(switchValueType)
                && SymbolEqualityComparer.Default.Equals(typePattern.MatchedType, switchValueType),
            _ => false,
        };
    }

    private static bool ContainsGoto(IOperation operation)
    {
        if (operation is IAnonymousFunctionOperation or ILocalFunctionOperation)
        {
            return false;
        }

        if (operation is IBranchOperation { BranchKind: BranchKind.GoTo, })
        {
            return true;
        }

        foreach (var child in operation.ChildOperations)
        {
            if (ContainsGoto(child))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AlwaysExits(IOperation? operation, bool treatBreakAsExit = true)
    {
        switch (operation)
        {
            case null:
                return false;

            case IReturnOperation or IThrowOperation:
                return true;

            case IBranchOperation branch:
                return branch.BranchKind switch
                {
                    BranchKind.Break => treatBreakAsExit,
                    BranchKind.Continue or BranchKind.GoTo => true,
                    _ => false,
                };

            case IBlockOperation block:
                foreach (var statement in block.Operations)
                {
                    if (AlwaysExits(statement, treatBreakAsExit))
                    {
                        return true;
                    }
                }

                return false;

            case ILabeledOperation labeled:
                return AlwaysExits(labeled.Operation, treatBreakAsExit);

            case IConditionalOperation conditional when conditional.Type is null:
                return conditional.WhenFalse is not null
                    && AlwaysExits(conditional.WhenTrue, treatBreakAsExit)
                    && AlwaysExits(conditional.WhenFalse, treatBreakAsExit);

            case ISwitchOperation switchOperation:
                var hasCatchAll = false;
                foreach (var switchCase in switchOperation.Cases)
                {
                    foreach (var clause in switchCase.Clauses)
                    {
                        if (IsCatchAllSwitchClause(clause, switchOperation.Value.Type))
                        {
                            hasCatchAll = true;
                        }
                    }

                    var caseAlwaysExits = false;
                    foreach (var bodyOperation in switchCase.Body)
                    {
                        if (AlwaysExits(bodyOperation, treatBreakAsExit: false))
                        {
                            caseAlwaysExits = true;
                            break;
                        }
                    }

                    if (!caseAlwaysExits)
                    {
                        return false;
                    }
                }

                return hasCatchAll;

            case ITryOperation tryOperation:
                if (AlwaysExits(tryOperation.Finally, treatBreakAsExit))
                {
                    return true;
                }

                if (!AlwaysExits(tryOperation.Body, treatBreakAsExit))
                {
                    return false;
                }

                foreach (var catchClause in tryOperation.Catches)
                {
                    if (!AlwaysExits(catchClause.Handler, treatBreakAsExit))
                    {
                        return false;
                    }
                }

                return true;

            default:
                return false;
        }
    }

    private static void SetTrackedSymbol(
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        ISymbol symbol,
        ITypeSymbol? source,
        List<DeferredClosure>? deferredClosures)
    {
        if (source is not null)
        {
            scalarLocals[symbol] = source;
            PropagateTaintToDeferredClosures(symbol, source, deferredClosures);
        }
        else
        {
            scalarLocals.Remove(symbol);
        }
    }

    private static void PropagateTaintToDeferredClosures(
        ISymbol symbol,
        ITypeSymbol source,
        List<DeferredClosure>? deferredClosures)
    {
        if (deferredClosures is null)
        {
            return;
        }

        foreach (var closure in deferredClosures)
        {
            if (!closure.SnapshotLocals.ContainsKey(symbol))
            {
                closure.SnapshotLocals[symbol] = source;
            }
        }
    }

    private static Dictionary<ISymbol, ITypeSymbol> CloneLocals(
        Dictionary<ISymbol, ITypeSymbol> source)
    {
        return new(source, SymbolEqualityComparer.Default);
    }

    private static void ReplaceLocals(
        Dictionary<ISymbol, ITypeSymbol> target,
        Dictionary<ISymbol, ITypeSymbol> source)
    {
        target.Clear();
        MergeInto(target, source);
    }

    private static void MergeInto(
        Dictionary<ISymbol, ITypeSymbol> target,
        Dictionary<ISymbol, ITypeSymbol> source)
    {
        MergeIntoWithChangeTracking(target, source);
    }

    private static bool MergeIntoWithChangeTracking(
        Dictionary<ISymbol, ITypeSymbol> target,
        Dictionary<ISymbol, ITypeSymbol> source)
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

    private static void MergeBranchLocals(
        Dictionary<ISymbol, ITypeSymbol> target,
        Dictionary<ISymbol, ITypeSymbol> trueLocals,
        Dictionary<ISymbol, ITypeSymbol> falseLocals)
    {
        target.Clear();
        MergeInto(target, trueLocals);
        MergeInto(target, falseLocals);
    }

    private sealed class BranchExitCollector
    {
        public Dictionary<ISymbol, ITypeSymbol> Locals { get; } = new(SymbolEqualityComparer.Default);

        public bool HasExit { get; private set; }

        public void Record(Dictionary<ISymbol, ITypeSymbol> locals)
        {
            HasExit = true;
            MergeInto(Locals, locals);
        }
    }

    private sealed class GotoState
    {
        private readonly Dictionary<ILabelSymbol, Dictionary<ISymbol, ITypeSymbol>> _labelLocals =
            new(SymbolEqualityComparer.Default);

        private readonly HashSet<ILabelSymbol> _visitedLabels = new(SymbolEqualityComparer.Default);

        public bool Changed { get; private set; }

        public bool HasBackwardGoto { get; private set; }

        public void BeginPass()
        {
            _visitedLabels.Clear();
            Changed = false;
            HasBackwardGoto = false;
        }

        public void RecordGoto(ILabelSymbol label, Dictionary<ISymbol, ITypeSymbol> locals)
        {
            if (_visitedLabels.Contains(label))
            {
                HasBackwardGoto = true;
            }

            if (!_labelLocals.TryGetValue(label, out var targetLocals))
            {
                targetLocals = new(SymbolEqualityComparer.Default);
                _labelLocals[label] = targetLocals;
            }

            Changed |= MergeIntoWithChangeTracking(targetLocals, locals);
        }

        public void VisitLabel(ILabelSymbol label, Dictionary<ISymbol, ITypeSymbol> locals)
        {
            _visitedLabels.Add(label);
            if (!_labelLocals.TryGetValue(label, out var incomingLocals))
            {
                return;
            }

            MergeInto(locals, incomingLocals);
        }
    }

    private sealed class DeferredClosure(IOperation operation, Dictionary<ISymbol, ITypeSymbol> snapshotLocals)
    {
        public IOperation Operation { get; } = operation;

        public Dictionary<ISymbol, ITypeSymbol> SnapshotLocals { get; } = snapshotLocals;
    }
}