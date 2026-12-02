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
        var scalarLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var block in context.OperationBlocks)
        {
            WalkOperation(
                block,
                context,
                symbols,
                scalarLocals,
                insideReportedCalculation: false,
                reportDiagnostics: true,
                breakExits: null,
                continueExits: null);
        }
    }

    private static void WalkOperation(
        IOperation operation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool insideReportedCalculation,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits)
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
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        breakExits,
                        continueExits);
                    var initSource = FindValueSource(
                        declarator.Initializer.Value,
                        scalarLocals,
                        symbols,
                        context.CancellationToken);
                    if (initSource is not null)
                    {
                        scalarLocals[declarator.Symbol] = initSource;
                    }
                    else
                    {
                        scalarLocals.Remove(declarator.Symbol);
                    }
                }

                return;

            case ISimpleAssignmentOperation assignment:
                WalkOperation(
                    assignment.Value,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                if (assignment.Target is ILocalReferenceOperation assignedLocal)
                {
                    var assignedSource = FindValueSource(
                        assignment.Value,
                        scalarLocals,
                        symbols,
                        context.CancellationToken);
                    if (assignedSource is not null)
                    {
                        scalarLocals[assignedLocal.Local] = assignedSource;
                    }
                    else
                    {
                        scalarLocals.Remove(assignedLocal.Local);
                    }
                }
                else
                {
                    WalkOperation(
                        assignment.Target,
                        context,
                        symbols,
                        scalarLocals,
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        breakExits,
                        continueExits);
                }

                return;

            case IDeconstructionAssignmentOperation deconstruction:
                WalkOperation(
                    deconstruction.Value,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                ApplyDeconstructionAssignment(
                    deconstruction.Target,
                    deconstruction.Value,
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                return;

            case IIsPatternOperation isPattern:
                WalkOperation(
                    isPattern.Value,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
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
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                return;

            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr, } logicalBinary:
                WalkOperation(
                    logicalBinary.LeftOperand,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                var rightLocals = CloneLocals(scalarLocals);
                WalkOperation(
                    logicalBinary.RightOperand,
                    context,
                    symbols,
                    rightLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                MergeInto(scalarLocals, rightLocals);
                return;

            case IConditionalOperation conditional:
                WalkOperation(
                    conditional.Condition,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                var branchInsideReported = conditional.Type is not null && insideReportedCalculation;
                var trueLocals = CloneLocals(scalarLocals);
                WalkOperation(
                    conditional.WhenTrue,
                    context,
                    symbols,
                    trueLocals,
                    branchInsideReported,
                    reportDiagnostics,
                    breakExits,
                    continueExits);

                var falseLocals = CloneLocals(scalarLocals);
                if (conditional.WhenFalse is not null)
                {
                    WalkOperation(
                        conditional.WhenFalse,
                        context,
                        symbols,
                        falseLocals,
                        branchInsideReported,
                        reportDiagnostics,
                        breakExits,
                        continueExits);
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

            case ISwitchOperation switchOperation:
                WalkSwitchOperation(switchOperation, context, symbols, scalarLocals, reportDiagnostics, breakExits, continueExits);
                return;

            case ISwitchExpressionOperation switchExpression:
                WalkSwitchExpressionOperation(
                    switchExpression,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                return;

            case ITryOperation tryOperation:
                WalkTryOperation(tryOperation, context, symbols, scalarLocals, reportDiagnostics, breakExits, continueExits);
                return;

            case ILoopOperation loopOperation:
                WalkLoopOperation(loopOperation, context, symbols, scalarLocals, reportDiagnostics, breakExits, continueExits);
                return;

            case IAnonymousFunctionOperation or ILocalFunctionOperation:
                if (!reportDiagnostics)
                {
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
                        insideReportedCalculation: false,
                        reportDiagnostics: true,
                        breakExits: null,
                        continueExits: null);
                }

                return;

            case IArgumentOperation argument when argument.Parameter?.RefKind is RefKind.Ref or RefKind.Out:
                WalkOperation(
                    argument.Value,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
                if (UnwrapLocalReference(argument.Value) is { } refLocal)
                {
                    scalarLocals.Remove(refLocal.Local);
                }

                return;
        }

        if (TryGetCalculationName(operation, symbols, out var calculationName))
        {
            if (reportDiagnostics && !insideReportedCalculation)
            {
                var source = FindCalculationOperandSource(
                    operation,
                    scalarLocals,
                    symbols,
                    context.CancellationToken);
                if (source is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        Rule,
                        operation.Syntax.GetLocation(),
                        source.Name,
                        calculationName));
                    WalkCalculationChildren(
                        operation,
                        context,
                        symbols,
                        scalarLocals,
                        insideReportedCalculation: true,
                        reportDiagnostics,
                        breakExits,
                        continueExits);
                    return;
                }
            }

            WalkCalculationChildren(
                operation,
                context,
                symbols,
                scalarLocals,
                insideReportedCalculation,
                reportDiagnostics,
                breakExits,
                continueExits);
            return;
        }

        var nextInsideReported = insideReportedCalculation && IsTransparentValueNode(operation, symbols);
        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, context, symbols, scalarLocals, nextInsideReported, reportDiagnostics, breakExits, continueExits);
        }
    }

    private static void WalkSwitchOperation(
        ISwitchOperation switchOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BranchExitCollector? outerBreakExits,
        BranchExitCollector? continueExits)
    {
        WalkOperation(
            switchOperation.Value,
            context,
            symbols,
            scalarLocals,
            insideReportedCalculation: false,
            reportDiagnostics,
            outerBreakExits,
            continueExits);

        var initialLocals = CloneLocals(scalarLocals);
        var caseEntryLocals = CloneLocals(initialLocals);
        if (ContainsGoto(switchOperation))
        {
            PropagateTaintedLocals(switchOperation, caseEntryLocals, symbols, context.CancellationToken);
        }

        var mergedLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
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
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits: null,
                    continueExits: null);
            }

            var caseExits = false;
            foreach (var bodyOperation in switchCase.Body)
            {
                WalkOperation(
                    bodyOperation,
                    context,
                    symbols,
                    caseLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    switchBreaks,
                    continueExits);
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
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool insideReportedCalculation,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits)
    {
        WalkOperation(
            switchExpression.Value,
            context,
            symbols,
            scalarLocals,
            insideReportedCalculation: false,
            reportDiagnostics,
            breakExits,
            continueExits);

        if (switchExpression.Arms.Length == 0)
        {
            return;
        }

        var initialLocals = CloneLocals(scalarLocals);
        var mergedLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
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
                insideReportedCalculation: false,
                reportDiagnostics,
                breakExits,
                continueExits);
            if (arm.Guard is not null)
            {
                WalkOperation(
                    arm.Guard,
                    context,
                    symbols,
                    armLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
            }

            WalkOperation(
                arm.Value,
                context,
                symbols,
                armLocals,
                insideReportedCalculation,
                reportDiagnostics,
                breakExits,
                continueExits);
            MergeInto(mergedLocals, armLocals);
        }

        ReplaceLocals(scalarLocals, mergedLocals);
    }

    private static void WalkTryOperation(
        ITryOperation tryOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits)
    {
        var beforeTry = CloneLocals(scalarLocals);
        var tryLocals = CloneLocals(beforeTry);
        WalkOperation(
            tryOperation.Body,
            context,
            symbols,
            tryLocals,
            insideReportedCalculation: false,
            reportDiagnostics,
            breakExits,
            continueExits);

        var catchEntryLocals = CloneLocals(beforeTry);
        MergeInto(catchEntryLocals, tryLocals);
        PropagateTaintedLocals(tryOperation.Body, catchEntryLocals, symbols, context.CancellationToken);

        var mergedLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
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
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
            }

            WalkOperation(
                catchClause.Handler,
                context,
                symbols,
                catchLocals,
                insideReportedCalculation: false,
                reportDiagnostics,
                breakExits,
                continueExits);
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
            insideReportedCalculation: false,
            reportDiagnostics,
            breakExits,
            continueExits);
    }

    private static void WalkLoopOperation(
        ILoopOperation loopOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BranchExitCollector? outerBreakExits,
        BranchExitCollector? outerContinueExits)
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
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        outerBreakExits,
                        outerContinueExits);
                }

                break;

            case IForEachLoopOperation forEachLoop:
                WalkOperation(
                    forEachLoop.Collection,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    outerBreakExits,
                    outerContinueExits);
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
                iterationContinues);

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
                reportContinues);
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
        Dictionary<ILocalSymbol, ITypeSymbol> loopLocals,
        bool reportDiagnostics,
        BranchExitCollector loopBreaks,
        BranchExitCollector loopContinues)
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
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues);
                }

                WalkOperation(
                    forLoop.Body,
                    context,
                    symbols,
                    loopLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    loopBreaks,
                    loopContinues);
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
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues);
                }

                return;

            case IForEachLoopOperation forEachLoop:
                WalkOperation(
                    forEachLoop.LoopControlVariable,
                    context,
                    symbols,
                    loopLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    loopBreaks,
                    loopContinues);
                foreach (var nextVariable in forEachLoop.NextVariables)
                {
                    WalkOperation(
                        nextVariable,
                        context,
                        symbols,
                        loopLocals,
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues);
                }

                WalkOperation(
                    forEachLoop.Body,
                    context,
                    symbols,
                    loopLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    loopBreaks,
                    loopContinues);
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
                            insideReportedCalculation: false,
                            reportDiagnostics,
                            loopBreaks,
                            loopContinues);
                    }

                    WalkOperation(
                        whileLoop.Body,
                        context,
                        symbols,
                        loopLocals,
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues);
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
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues);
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
                            insideReportedCalculation: false,
                            reportDiagnostics,
                            loopBreaks,
                            loopContinues);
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
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks,
                        loopContinues);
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
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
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
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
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

            case ISimpleAssignmentOperation assignment when assignment.Target is ILocalReferenceOperation assignedLocal:
                var assignedSource = FindValueSource(assignment.Value, locals, symbols, cancellationToken);
                if (assignedSource is not null && !locals.ContainsKey(assignedLocal.Local))
                {
                    locals[assignedLocal.Local] = assignedSource;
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
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits)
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
                    continueExits);
            }

            return;
        }

        if (target is ILocalReferenceOperation targetLocal)
        {
            var source = FindValueSource(value, scalarLocals, symbols, context.CancellationToken);
            if (source is not null)
            {
                scalarLocals[targetLocal.Local] = source;
            }
            else
            {
                scalarLocals.Remove(targetLocal.Local);
            }

            return;
        }

        WalkOperation(
            target,
            context,
            symbols,
            scalarLocals,
            insideReportedCalculation: false,
            reportDiagnostics,
            breakExits,
            continueExits);
    }

    private static bool PropagateDeconstructionLocals(
        IOperation target,
        IOperation value,
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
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

        if (target is not ILocalReferenceOperation targetLocal)
        {
            return false;
        }

        var source = FindValueSource(value, locals, symbols, cancellationToken);
        if (source is null || locals.ContainsKey(targetLocal.Local))
        {
            return false;
        }

        locals[targetLocal.Local] = source;
        return true;
    }

    private static void WalkCalculationChildren(
        IOperation operation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool insideReportedCalculation,
        bool reportDiagnostics,
        BranchExitCollector? breakExits,
        BranchExitCollector? continueExits)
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
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
            }

            foreach (var argument in invocation.Arguments)
            {
                WalkOperation(
                    argument,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation,
                    reportDiagnostics,
                    breakExits,
                    continueExits);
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
                insideReportedCalculation,
                reportDiagnostics,
                breakExits,
                continueExits);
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

    private static Dictionary<ILocalSymbol, ITypeSymbol> CloneLocals(
        Dictionary<ILocalSymbol, ITypeSymbol> source)
    {
        return new(source, SymbolEqualityComparer.Default);
    }

    private static void ReplaceLocals(
        Dictionary<ILocalSymbol, ITypeSymbol> target,
        Dictionary<ILocalSymbol, ITypeSymbol> source)
    {
        target.Clear();
        MergeInto(target, source);
    }

    private static void MergeInto(
        Dictionary<ILocalSymbol, ITypeSymbol> target,
        Dictionary<ILocalSymbol, ITypeSymbol> source)
    {
        MergeIntoWithChangeTracking(target, source);
    }

    private static bool MergeIntoWithChangeTracking(
        Dictionary<ILocalSymbol, ITypeSymbol> target,
        Dictionary<ILocalSymbol, ITypeSymbol> source)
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
        Dictionary<ILocalSymbol, ITypeSymbol> target,
        Dictionary<ILocalSymbol, ITypeSymbol> trueLocals,
        Dictionary<ILocalSymbol, ITypeSymbol> falseLocals)
    {
        target.Clear();
        MergeInto(target, trueLocals);
        MergeInto(target, falseLocals);
    }

    private sealed class BranchExitCollector
    {
        public Dictionary<ILocalSymbol, ITypeSymbol> Locals { get; } = new(SymbolEqualityComparer.Default);

        public bool HasExit { get; private set; }

        public void Record(Dictionary<ILocalSymbol, ITypeSymbol> locals)
        {
            HasExit = true;
            MergeInto(Locals, locals);
        }
    }
}