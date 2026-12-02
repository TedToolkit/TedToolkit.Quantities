// -----------------------------------------------------------------------
// <copyright file="QuantityScalarCalculationAnalyzer.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TedToolkit.Quantities.Diagnostics;

/// <summary>
/// Reports raw numeric calculations performed on values extracted from <c>TedToolkit.Quantities.IQuantity</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class QuantityScalarCalculationAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// Diagnostic identifier for raw scalar calculations on values extracted from quantities.
    /// </summary>
    public const string DiagnosticId = "TTQ0001";

    private static readonly HashSet<string> NumericMathMethodNames = new(StringComparer.Ordinal)
    {
        "Abs",
        "Acos",
        "Acosh",
        "AcosPi",
        "Asin",
        "Asinh",
        "AsinPi",
        "Atan",
        "Atan2",
        "Atan2Pi",
        "Atanh",
        "AtanPi",
        "Cbrt",
        "Ceiling",
        "Clamp",
        "CopySign",
        "Cos",
        "Cosh",
        "CosPi",
        "DivRem",
        "Exp",
        "Exp10",
        "Exp10M1",
        "Exp2",
        "Exp2M1",
        "ExpM1",
        "Floor",
        "FusedMultiplyAdd",
        "Hypot",
        "Ieee754Remainder",
        "ILogB",
        "Lerp",
        "Log",
        "Log10",
        "Log10P1",
        "Log2",
        "Log2P1",
        "LogP1",
        "Max",
        "MaxMagnitude",
        "MaxMagnitudeNumber",
        "MaxNumber",
        "Min",
        "MinMagnitude",
        "MinMagnitudeNumber",
        "MinNumber",
        "Pow",
        "ReciprocalEstimate",
        "ReciprocalSqrtEstimate",
        "RootN",
        "Round",
        "ScaleB",
        "Sign",
        "Sin",
        "SinCos",
        "SinCosPi",
        "Sinh",
        "SinPi",
        "Sqrt",
        "Tan",
        "Tanh",
        "TanPi",
        "Truncate",
    };

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        "Keep calculations in quantity types",
        "Do not use the raw numeric value of {0} in {1}; use TedToolkit.Quantities operations when available instead of raw scalar calculations",
        "TedToolkit.Quantities",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Extracting a raw numeric value from a quantity and passing it to raw arithmetic or math methods discards dimensional safety. Prefer TedToolkit.Quantities operations when available, or suppress TTQ0001 at intentional dimensional boundaries.",
        helpLinkUri: "https://github.com/TedToolkit/TedToolkit.Quantities#diagnostics");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
    {
        get
        {
            return ImmutableArray.Create(Rule);
        }
    }

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(startContext =>
        {
            var quantityInterface = startContext.Compilation.GetTypeByMetadataName("TedToolkit.Quantities.IQuantity");
            if (quantityInterface is null)
            {
                return;
            }

            var symbols = new WellKnownSymbols(
                quantityInterface,
                startContext.Compilation.GetTypeByMetadataName("TedToolkit.Quantities.IQuantityValue`1"),
                startContext.Compilation.GetTypeByMetadataName("System.Math"),
                startContext.Compilation.GetTypeByMetadataName("System.MathF"),
                startContext.Compilation.GetTypeByMetadataName("System.Half"),
                startContext.Compilation.GetTypeByMetadataName("System.Int128"),
                startContext.Compilation.GetTypeByMetadataName("System.UInt128"),
                startContext.Compilation.GetTypeByMetadataName("System.Numerics.INumberBase`1"));

            startContext.RegisterOperationBlockAction(blockContext => AnalyzeBlock(blockContext, symbols));
        });
    }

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
                breakExits: null);
        }
    }

    private static void WalkOperation(
        IOperation operation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool insideReportedCalculation,
        bool reportDiagnostics,
        BreakExitCollector? breakExits)
    {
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
                        breakExits);
                    var initSource = FindValueSource(declarator.Initializer.Value, scalarLocals, symbols);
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
                WalkOperation(assignment.Value, context, symbols, scalarLocals, insideReportedCalculation, reportDiagnostics, breakExits);
                if (assignment.Target is ILocalReferenceOperation assignedLocal)
                {
                    var assignedSource = FindValueSource(assignment.Value, scalarLocals, symbols);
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
                        breakExits);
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
                    breakExits);
                ApplyDeconstructionAssignment(
                    deconstruction.Target,
                    deconstruction.Value,
                    context,
                    symbols,
                    scalarLocals,
                    reportDiagnostics,
                    breakExits);
                return;

            case IIsPatternOperation isPattern:
                WalkOperation(
                    isPattern.Value,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits);
                ApplyPatternBinding(isPattern.Pattern, isPattern.Value, scalarLocals, symbols);
                WalkOperation(
                    isPattern.Pattern,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits);
                return;

            case IConditionalOperation conditional:
                WalkOperation(
                    conditional.Condition,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    breakExits);
                var branchInsideReported = conditional.Type is not null && insideReportedCalculation;
                var trueLocals = CloneLocals(scalarLocals);
                WalkOperation(conditional.WhenTrue, context, symbols, trueLocals, branchInsideReported, reportDiagnostics, breakExits);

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
                        breakExits);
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

            case ISwitchOperation switchOperation:
                WalkSwitchOperation(switchOperation, context, symbols, scalarLocals, reportDiagnostics, breakExits);
                return;

            case ISwitchExpressionOperation switchExpression:
                WalkSwitchExpressionOperation(
                    switchExpression,
                    context,
                    symbols,
                    scalarLocals,
                    insideReportedCalculation,
                    reportDiagnostics,
                    breakExits);
                return;

            case ITryOperation tryOperation:
                WalkTryOperation(tryOperation, context, symbols, scalarLocals, reportDiagnostics, breakExits);
                return;

            case ILoopOperation loopOperation:
                WalkLoopOperation(loopOperation, context, symbols, scalarLocals, reportDiagnostics, breakExits);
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
                        breakExits: null);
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
                    breakExits);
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
                var source = FindCalculationOperandSource(operation, scalarLocals, symbols);
                if (source is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Rule, operation.Syntax.GetLocation(), source.Name, calculationName));
                    WalkCalculationChildren(
                        operation,
                        context,
                        symbols,
                        scalarLocals,
                        insideReportedCalculation: true,
                        reportDiagnostics,
                        breakExits);
                    return;
                }
            }

            WalkCalculationChildren(operation, context, symbols, scalarLocals, insideReportedCalculation, reportDiagnostics, breakExits);
            return;
        }

        var nextInsideReported = insideReportedCalculation && IsTransparentValueNode(operation, symbols);
        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, context, symbols, scalarLocals, nextInsideReported, reportDiagnostics, breakExits);
        }
    }

    private static void WalkSwitchOperation(
        ISwitchOperation switchOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BreakExitCollector? outerBreakExits)
    {
        WalkOperation(
            switchOperation.Value,
            context,
            symbols,
            scalarLocals,
            insideReportedCalculation: false,
            reportDiagnostics,
            outerBreakExits);

        var initialLocals = CloneLocals(scalarLocals);
        var caseEntryLocals = CloneLocals(initialLocals);
        if (ContainsGoto(switchOperation))
        {
            PropagateTaintedLocals(switchOperation, caseEntryLocals, symbols);
        }

        var mergedLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        var switchBreaks = new BreakExitCollector();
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
                    ApplyPatternBinding(patternClause.Pattern, switchOperation.Value, caseLocals, symbols);
                }

                WalkOperation(clause, context, symbols, caseLocals, insideReportedCalculation: false, reportDiagnostics, breakExits: null);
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
                    switchBreaks);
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

        if (switchBreaks.HasBreak)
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
        BreakExitCollector? breakExits)
    {
        WalkOperation(
            switchExpression.Value,
            context,
            symbols,
            scalarLocals,
            insideReportedCalculation: false,
            reportDiagnostics,
            breakExits);

        if (switchExpression.Arms.Length == 0)
        {
            return;
        }

        var initialLocals = CloneLocals(scalarLocals);
        var mergedLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var arm in switchExpression.Arms)
        {
            var armLocals = CloneLocals(initialLocals);
            ApplyPatternBinding(arm.Pattern, switchExpression.Value, armLocals, symbols);
            WalkOperation(arm.Pattern, context, symbols, armLocals, insideReportedCalculation: false, reportDiagnostics, breakExits);
            if (arm.Guard is not null)
            {
                WalkOperation(arm.Guard, context, symbols, armLocals, insideReportedCalculation: false, reportDiagnostics, breakExits);
            }

            WalkOperation(arm.Value, context, symbols, armLocals, insideReportedCalculation, reportDiagnostics, breakExits);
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
        BreakExitCollector? breakExits)
    {
        var beforeTry = CloneLocals(scalarLocals);
        var tryLocals = CloneLocals(beforeTry);
        WalkOperation(tryOperation.Body, context, symbols, tryLocals, insideReportedCalculation: false, reportDiagnostics, breakExits);

        var catchEntryLocals = CloneLocals(beforeTry);
        MergeInto(catchEntryLocals, tryLocals);
        PropagateTaintedLocals(tryOperation.Body, catchEntryLocals, symbols);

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
                    breakExits);
            }

            WalkOperation(
                catchClause.Handler,
                context,
                symbols,
                catchLocals,
                insideReportedCalculation: false,
                reportDiagnostics,
                breakExits);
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
            breakExits);
    }

    private static void WalkLoopOperation(
        ILoopOperation loopOperation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool reportDiagnostics,
        BreakExitCollector? outerBreakExits)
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
                        outerBreakExits);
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
                    outerBreakExits);
                break;
        }

        var beforeLoop = CloneLocals(scalarLocals);
        var loopLocals = CloneLocals(beforeLoop);
        var loopBreaks = new BreakExitCollector();

        for (var pass = 0; pass < 16; pass++)
        {
            var iterationLocals = CloneLocals(loopLocals);
            var iterationBreaks = new BreakExitCollector();
            WalkLoopIteration(loopOperation, context, symbols, iterationLocals, reportDiagnostics: false, iterationBreaks);

            var changed = MergeIntoWithChangeTracking(loopLocals, iterationLocals);
            if (iterationBreaks.HasBreak)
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
            WalkLoopIteration(loopOperation, context, symbols, loopLocals, reportDiagnostics: true, loopBreaks);
        }

        MergeBranchLocals(scalarLocals, beforeLoop, loopLocals);
        if (!loopBreaks.HasBreak)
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
        BreakExitCollector loopBreaks)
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
                        loopBreaks);
                }

                WalkOperation(
                    forLoop.Body,
                    context,
                    symbols,
                    loopLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    loopBreaks);
                foreach (var atBottom in forLoop.AtLoopBottom)
                {
                    WalkOperation(
                        atBottom,
                        context,
                        symbols,
                        loopLocals,
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks);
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
                    loopBreaks);
                foreach (var nextVariable in forEachLoop.NextVariables)
                {
                    WalkOperation(
                        nextVariable,
                        context,
                        symbols,
                        loopLocals,
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks);
                }

                WalkOperation(
                    forEachLoop.Body,
                    context,
                    symbols,
                    loopLocals,
                    insideReportedCalculation: false,
                    reportDiagnostics,
                    loopBreaks);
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
                            loopBreaks);
                    }

                    WalkOperation(
                        whileLoop.Body,
                        context,
                        symbols,
                        loopLocals,
                        insideReportedCalculation: false,
                        reportDiagnostics,
                        loopBreaks);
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
                        loopBreaks);
                    if (whileLoop.Condition is not null)
                    {
                        WalkOperation(
                            whileLoop.Condition,
                            context,
                            symbols,
                            loopLocals,
                            insideReportedCalculation: false,
                            reportDiagnostics,
                            loopBreaks);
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
                        loopBreaks);
                }

                return;
        }
    }

    private static void PropagateTaintedLocals(
        IOperation operation,
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols)
    {
        while (PropagateTaintedLocalsPass(operation, locals, symbols))
        {
        }
    }

    private static bool PropagateTaintedLocalsPass(
        IOperation operation,
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols)
    {
        if (operation is IAnonymousFunctionOperation or ILocalFunctionOperation)
        {
            return false;
        }

        var changed = false;
        switch (operation)
        {
            case IVariableDeclaratorOperation declarator when declarator.Initializer is not null:
                var initSource = FindValueSource(declarator.Initializer.Value, locals, symbols);
                if (initSource is not null && !locals.ContainsKey(declarator.Symbol))
                {
                    locals[declarator.Symbol] = initSource;
                    changed = true;
                }

                break;

            case ISimpleAssignmentOperation assignment when assignment.Target is ILocalReferenceOperation assignedLocal:
                var assignedSource = FindValueSource(assignment.Value, locals, symbols);
                if (assignedSource is not null && !locals.ContainsKey(assignedLocal.Local))
                {
                    locals[assignedLocal.Local] = assignedSource;
                    changed = true;
                }

                break;

            case IDeconstructionAssignmentOperation deconstruction:
                changed |= PropagateDeconstructionLocals(deconstruction.Target, deconstruction.Value, locals, symbols);
                break;

            case IIsPatternOperation isPattern:
                changed |= PropagatePatternBinding(isPattern.Pattern, isPattern.Value, locals, symbols);
                break;

            case ISwitchOperation switchOperation:
                foreach (var switchCase in switchOperation.Cases)
                {
                    foreach (var clause in switchCase.Clauses)
                    {
                        if (clause is IPatternCaseClauseOperation patternClause)
                        {
                            changed |= PropagatePatternBinding(patternClause.Pattern, switchOperation.Value, locals, symbols);
                        }
                    }
                }

                break;

            case ISwitchExpressionOperation switchExpression:
                foreach (var arm in switchExpression.Arms)
                {
                    changed |= PropagatePatternBinding(arm.Pattern, switchExpression.Value, locals, symbols);
                }

                break;
        }

        foreach (var child in operation.ChildOperations)
        {
            changed |= PropagateTaintedLocalsPass(child, locals, symbols);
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
        BreakExitCollector? breakExits)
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
                    breakExits);
            }

            return;
        }

        if (target is ILocalReferenceOperation targetLocal)
        {
            var source = FindValueSource(value, scalarLocals, symbols);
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

        WalkOperation(target, context, symbols, scalarLocals, insideReportedCalculation: false, reportDiagnostics, breakExits);
    }

    private static bool PropagateDeconstructionLocals(
        IOperation target,
        IOperation value,
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols)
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
                    symbols);
            }

            return changed;
        }

        if (target is not ILocalReferenceOperation targetLocal)
        {
            return false;
        }

        var source = FindValueSource(value, locals, symbols);
        if (source is null || locals.ContainsKey(targetLocal.Local))
        {
            return false;
        }

        locals[targetLocal.Local] = source;
        return true;
    }

    private static void ApplyPatternBinding(
        IPatternOperation pattern,
        IOperation value,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        var source = FindValueSource(value, scalarLocals, symbols);
        ApplyPatternBindingFromSource(pattern, source, value.Type, scalarLocals, symbols);
    }

    private static void ApplyPatternBindingFromSource(
        IPatternOperation pattern,
        ITypeSymbol? source,
        ITypeSymbol? inputType,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        switch (pattern)
        {
            case IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declaredLocal, }:
                if (source is not null)
                {
                    scalarLocals[declaredLocal] = source;
                }
                else
                {
                    scalarLocals.Remove(declaredLocal);
                }

                break;

            case IBinaryPatternOperation binaryPattern:
                ApplyPatternBindingFromSource(binaryPattern.LeftPattern, source, inputType, scalarLocals, symbols);
                ApplyPatternBindingFromSource(binaryPattern.RightPattern, source, inputType, scalarLocals, symbols);
                break;

            case IRecursivePatternOperation recursivePattern:
                if (recursivePattern.DeclaredSymbol is ILocalSymbol recursiveLocal)
                {
                    if (source is not null)
                    {
                        scalarLocals[recursiveLocal] = source;
                    }
                    else
                    {
                        scalarLocals.Remove(recursiveLocal);
                    }
                }

                var matchedType = recursivePattern.MatchedType ?? inputType;
                foreach (var subpattern in recursivePattern.PropertySubpatterns)
                {
                    ITypeSymbol? memberSource = null;
                    if (subpattern.Member is IPropertyReferenceOperation propRef)
                    {
                        memberSource = FindQuantityPropertySource(
                            propRef.Instance?.Type ?? matchedType,
                            propRef.Property,
                            propRef.Type,
                            symbols);
                    }

                    ApplyPatternBindingFromSource(subpattern.Pattern, memberSource, subpattern.Member.Type, scalarLocals, symbols);
                }

                break;
        }
    }

    private static bool PropagatePatternBinding(
        IPatternOperation pattern,
        IOperation value,
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols)
    {
        var source = FindValueSource(value, locals, symbols);
        return PropagatePatternBindingFromSource(pattern, source, value.Type, locals, symbols);
    }

    private static bool PropagatePatternBindingFromSource(
        IPatternOperation pattern,
        ITypeSymbol? source,
        ITypeSymbol? inputType,
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols)
    {
        switch (pattern)
        {
            case IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declaredLocal, }:
                if (source is null || locals.ContainsKey(declaredLocal))
                {
                    return false;
                }

                locals[declaredLocal] = source;
                return true;

            case IBinaryPatternOperation binaryPattern:
                var leftChanged = PropagatePatternBindingFromSource(binaryPattern.LeftPattern, source, inputType, locals, symbols);
                var rightChanged = PropagatePatternBindingFromSource(binaryPattern.RightPattern, source, inputType, locals, symbols);
                return leftChanged || rightChanged;

            case IRecursivePatternOperation recursivePattern:
                var changed = false;
                if (recursivePattern.DeclaredSymbol is ILocalSymbol recursiveLocal
                    && source is not null
                    && !locals.ContainsKey(recursiveLocal))
                {
                    locals[recursiveLocal] = source;
                    changed = true;
                }

                var matchedType = recursivePattern.MatchedType ?? inputType;
                foreach (var subpattern in recursivePattern.PropertySubpatterns)
                {
                    ITypeSymbol? memberSource = null;
                    if (subpattern.Member is IPropertyReferenceOperation propRef)
                    {
                        memberSource = FindQuantityPropertySource(
                            propRef.Instance?.Type ?? matchedType,
                            propRef.Property,
                            propRef.Type,
                            symbols);
                    }

                    changed |= PropagatePatternBindingFromSource(subpattern.Pattern, memberSource, subpattern.Member.Type, locals, symbols);
                }

                return changed;

            default:
                return false;
        }
    }

    private static ITupleOperation? UnwrapTuple(IOperation operation)
    {
        return operation switch
        {
            ITupleOperation tuple => tuple,
            IConversionOperation conversion => UnwrapTuple(conversion.Operand),
            IParenthesizedOperation parenthesized => UnwrapTuple(parenthesized.Operand),
            _ => null,
        };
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

    private static bool IsNonNullableValueType(ITypeSymbol? type)
    {
        return type?.IsValueType == true
            && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;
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

    private static void WalkCalculationChildren(
        IOperation operation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool insideReportedCalculation,
        bool reportDiagnostics,
        BreakExitCollector? breakExits)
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
                    breakExits);
            }

            foreach (var argument in invocation.Arguments)
            {
                WalkOperation(argument, context, symbols, scalarLocals, insideReportedCalculation, reportDiagnostics, breakExits);
            }

            return;
        }

        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, context, symbols, scalarLocals, insideReportedCalculation, reportDiagnostics, breakExits);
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

    private static ILocalReferenceOperation? UnwrapLocalReference(IOperation operation)
    {
        return operation switch
        {
            ILocalReferenceOperation local => local,
            IConversionOperation conversion => UnwrapLocalReference(conversion.Operand),
            _ => null,
        };
    }

    private static bool IsTransparentValueNode(IOperation operation, WellKnownSymbols symbols)
    {
        return operation is IParenthesizedOperation
            or ICoalesceOperation
            or IConditionalAccessOperation
            or IArgumentOperation
            || (operation is IConversionOperation conversion && IsNumeric(conversion.Type, symbols));
    }

    private static bool TryGetCalculationName(IOperation operation, WellKnownSymbols symbols, out string? name)
    {
        if (operation is IInvocationOperation invocation)
        {
            var containingType = invocation.TargetMethod.ContainingType;
            if (SymbolEqualityComparer.Default.Equals(containingType, symbols.Math))
            {
                name = "System.Math";
                return true;
            }

            if (SymbolEqualityComparer.Default.Equals(containingType, symbols.MathF))
            {
                name = "System.MathF";
                return true;
            }

            if (invocation.TargetMethod.IsStatic
                && IsNumeric(containingType, symbols)
                && NumericMathMethodNames.Contains(invocation.TargetMethod.Name))
            {
                name = containingType.Name + "." + invocation.TargetMethod.Name;
                return true;
            }
        }

        if (operation is IBinaryOperation binary
            && IsNumeric(binary.Type, symbols)
            && IsNumericOperatorMethod(binary.OperatorMethod, symbols)
            && binary.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply
                or BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder)
        {
            name = "an arithmetic operation";
            return true;
        }

        if (operation is ICompoundAssignmentOperation compound
            && IsNumeric(compound.Type, symbols)
            && IsNumericOperatorMethod(compound.OperatorMethod, symbols)
            && compound.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply
                or BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder)
        {
            name = "an arithmetic operation";
            return true;
        }

        if (operation is IUnaryOperation unary
            && IsNumeric(unary.Type, symbols)
            && IsNumericOperatorMethod(unary.OperatorMethod, symbols)
            && unary.OperatorKind is UnaryOperatorKind.Plus or UnaryOperatorKind.Minus)
        {
            name = "an arithmetic operation";
            return true;
        }

        if (operation is IIncrementOrDecrementOperation increment
            && IsNumeric(increment.Type, symbols)
            && IsNumericOperatorMethod(increment.OperatorMethod, symbols))
        {
            name = "an arithmetic operation";
            return true;
        }

        name = null;
        return false;
    }

    private static ITypeSymbol? FindCalculationOperandSource(
        IOperation operation,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        return operation switch
        {
            IInvocationOperation invocation => FindAnyArgumentSource(invocation.Arguments, scalarLocals, symbols),
            IBinaryOperation binary => FindOperandSource(binary.LeftOperand, scalarLocals, symbols)
                ?? FindOperandSource(binary.RightOperand, scalarLocals, symbols),
            ICompoundAssignmentOperation compound => FindOperandSource(compound.Target, scalarLocals, symbols)
                ?? FindOperandSource(compound.Value, scalarLocals, symbols),
            IUnaryOperation unary => FindOperandSource(unary.Operand, scalarLocals, symbols),
            IIncrementOrDecrementOperation increment => FindOperandSource(increment.Target, scalarLocals, symbols),
            _ => null,
        };
    }

    private static ITypeSymbol? FindAnyArgumentSource(
        in ImmutableArray<IArgumentOperation> arguments,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        foreach (var argument in arguments)
        {
            if (argument.Parameter?.RefKind == RefKind.Out)
            {
                continue;
            }

            var source = FindOperandSource(argument.Value, scalarLocals, symbols);
            if (source is not null)
            {
                return source;
            }
        }

        return null;
    }

    private static ITypeSymbol? FindOperandSource(
        IOperation operation,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        var valueSource = FindValueSource(operation, scalarLocals, symbols);
        if (valueSource is not null)
        {
            return valueSource;
        }

        if (TryGetCalculationName(operation, symbols, out _))
        {
            return FindCalculationOperandSource(operation, scalarLocals, symbols);
        }

        return operation switch
        {
            IConversionOperation conversion when IsNumeric(conversion.Type, symbols) =>
                FindOperandSource(conversion.Operand, scalarLocals, symbols),
            IParenthesizedOperation parenthesized =>
                FindOperandSource(parenthesized.Operand, scalarLocals, symbols),
            ISimpleAssignmentOperation assignment =>
                FindOperandSource(assignment.Value, scalarLocals, symbols),
            IConditionalOperation conditional =>
                FindConditionalOperandSource(conditional, scalarLocals, symbols),
            ISwitchExpressionOperation switchExpression =>
                FindSwitchExpressionOperandSource(switchExpression, scalarLocals, symbols),
            ICoalesceOperation coalesce =>
                FindOperandSource(coalesce.Value, scalarLocals, symbols)
                ?? FindOperandSource(coalesce.WhenNull, scalarLocals, symbols),
            IConditionalAccessOperation conditionalAccess =>
                FindOperandSource(conditionalAccess.WhenNotNull, scalarLocals, symbols),
            _ => null,
        };
    }

    private static ITypeSymbol? FindConditionalOperandSource(
        IConditionalOperation conditional,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        var trueLocals = CloneLocals(scalarLocals);
        ApplyConditionPatternBindings(conditional.Condition, trueLocals, symbols);
        return FindOperandSource(conditional.WhenTrue, trueLocals, symbols)
            ?? (conditional.WhenFalse is not null
                ? FindOperandSource(conditional.WhenFalse, scalarLocals, symbols)
                : null);
    }

    private static ITypeSymbol? FindSwitchExpressionOperandSource(
        ISwitchExpressionOperation switchExpression,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        foreach (var arm in switchExpression.Arms)
        {
            var armLocals = CloneLocals(scalarLocals);
            ApplyPatternBinding(arm.Pattern, switchExpression.Value, armLocals, symbols);
            var source = FindOperandSource(arm.Value, armLocals, symbols);
            if (source is not null)
            {
                return source;
            }
        }

        return null;
    }

    private static ITypeSymbol? FindValueSource(
        IOperation operation,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        return FindDirectSource(operation, symbols) ?? operation switch
        {
            ILocalReferenceOperation local when scalarLocals.TryGetValue(local.Local, out var source) => source,
            IConversionOperation conversion when IsNumeric(conversion.Type, symbols) =>
                FindValueSource(conversion.Operand, scalarLocals, symbols),
            IParenthesizedOperation parenthesized =>
                FindValueSource(parenthesized.Operand, scalarLocals, symbols),
            ISimpleAssignmentOperation assignment =>
                FindValueSource(assignment.Value, scalarLocals, symbols),
            IConditionalOperation conditional =>
                FindConditionalValueSource(conditional, scalarLocals, symbols),
            ISwitchExpressionOperation switchExpression =>
                FindSwitchExpressionValueSource(switchExpression, scalarLocals, symbols),
            ICoalesceOperation coalesce =>
                FindValueSource(coalesce.Value, scalarLocals, symbols)
                ?? FindValueSource(coalesce.WhenNull, scalarLocals, symbols),
            IConditionalAccessOperation conditionalAccess =>
                FindValueSource(conditionalAccess.WhenNotNull, scalarLocals, symbols),
            _ => null,
        };
    }

    private static ITypeSymbol? FindConditionalValueSource(
        IConditionalOperation conditional,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        var trueLocals = CloneLocals(scalarLocals);
        ApplyConditionPatternBindings(conditional.Condition, trueLocals, symbols);
        return FindValueSource(conditional.WhenTrue, trueLocals, symbols)
            ?? (conditional.WhenFalse is not null
                ? FindValueSource(conditional.WhenFalse, scalarLocals, symbols)
                : null);
    }

    private static ITypeSymbol? FindSwitchExpressionValueSource(
        ISwitchExpressionOperation switchExpression,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        foreach (var arm in switchExpression.Arms)
        {
            var armLocals = CloneLocals(scalarLocals);
            ApplyPatternBinding(arm.Pattern, switchExpression.Value, armLocals, symbols);
            var source = FindValueSource(arm.Value, armLocals, symbols);
            if (source is not null)
            {
                return source;
            }
        }

        return null;
    }

    private static void ApplyConditionPatternBindings(
        IOperation condition,
        Dictionary<ILocalSymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols)
    {
        switch (condition)
        {
            case IIsPatternOperation isPattern:
                ApplyPatternBinding(isPattern.Pattern, isPattern.Value, locals, symbols);
                break;

            case IParenthesizedOperation parenthesized:
                ApplyConditionPatternBindings(parenthesized.Operand, locals, symbols);
                break;

            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd, } binary:
                ApplyConditionPatternBindings(binary.LeftOperand, locals, symbols);
                ApplyConditionPatternBindings(binary.RightOperand, locals, symbols);
                break;
        }
    }

    private static ITypeSymbol? FindDirectSource(IOperation operation, WellKnownSymbols symbols)
    {
        switch (operation)
        {
            case IPropertyReferenceOperation property:
                return FindQuantityPropertySource(property.Instance?.Type, property.Property, property.Type, symbols);

            case IInvocationOperation invocation when invocation.TargetMethod.Name == "As" && IsNumeric(invocation.Type, symbols):
                return GetQuantityType(invocation.Instance?.Type, symbols);

            case IConversionOperation conversion when IsNumeric(conversion.Type, symbols):
                return GetQuantityType(conversion.Operand.Type, symbols);

            default:
                return null;
        }
    }

    private static ITypeSymbol? FindQuantityPropertySource(
        ITypeSymbol? instanceType,
        IPropertySymbol property,
        ITypeSymbol? propertyType,
        WellKnownSymbols symbols)
    {
        if (!IsNumeric(propertyType, symbols) || property.Name == "Sign")
        {
            return null;
        }

        var quantityType = GetQuantityType(instanceType, symbols);
        if (quantityType is null)
        {
            return null;
        }

        if (property.Name == "Value")
        {
            return quantityType;
        }

        var valueType = GetQuantityValueType(quantityType, symbols);
        return valueType is null
            || SymbolEqualityComparer.Default.Equals(UnwrapNullable(propertyType), UnwrapNullable(valueType))
            ? quantityType
            : null;
    }

    private static ITypeSymbol? GetQuantityType(ITypeSymbol? type, WellKnownSymbols symbols)
    {
        type = UnwrapNullable(type);
        if (type is null)
        {
            return null;
        }

        if (SymbolEqualityComparer.Default.Equals(type, symbols.QuantityInterface))
        {
            return type;
        }

        foreach (var candidate in type.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(candidate, symbols.QuantityInterface))
            {
                return type;
            }
        }

        if (type is not ITypeParameterSymbol typeParameter)
        {
            return null;
        }

        foreach (var constraint in typeParameter.ConstraintTypes)
        {
            if (GetQuantityType(constraint, symbols) is not null)
            {
                return typeParameter;
            }
        }

        return null;
    }

    private static ITypeSymbol? GetQuantityValueType(ITypeSymbol quantityType, WellKnownSymbols symbols)
    {
        if (symbols.QuantityValueInterface is null)
        {
            return null;
        }

        if (quantityType is INamedTypeSymbol named
            && named.IsGenericType
            && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, symbols.QuantityValueInterface))
        {
            return named.TypeArguments[0];
        }

        foreach (var candidate in quantityType.AllInterfaces)
        {
            if (candidate.IsGenericType
                && SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, symbols.QuantityValueInterface))
            {
                return candidate.TypeArguments[0];
            }
        }

        if (quantityType is not ITypeParameterSymbol typeParameter)
        {
            return null;
        }

        foreach (var constraint in typeParameter.ConstraintTypes)
        {
            var valueType = GetQuantityValueType(constraint, symbols);
            if (valueType is not null)
            {
                return valueType;
            }
        }

        return null;
    }

    private static ITypeSymbol? UnwrapNullable(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol nullable
            && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && nullable.TypeArguments.Length == 1)
        {
            return nullable.TypeArguments[0];
        }

        return type;
    }

    private static bool IsNumericOperatorMethod(IMethodSymbol? operatorMethod, WellKnownSymbols symbols)
    {
        if (operatorMethod is null)
        {
            return true;
        }

        var containingType = operatorMethod.ContainingType;
        if (IsNumeric(containingType, symbols))
        {
            return true;
        }

        return containingType is not null
            && containingType.TypeKind == TypeKind.Interface
            && containingType.ContainingNamespace?.Name == "Numerics"
            && containingType.ContainingNamespace.ContainingNamespace?.Name == "System"
            && containingType.ContainingNamespace.ContainingNamespace.ContainingNamespace?.IsGlobalNamespace == true;
    }

    private static bool IsNumeric(ITypeSymbol? type, WellKnownSymbols symbols)
    {
        type = UnwrapNullable(type);
        if (type is null || GetQuantityType(type, symbols) is not null)
        {
            return false;
        }

        if (type.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or
            SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or
            SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal or
            SpecialType.System_IntPtr or SpecialType.System_UIntPtr)
        {
            return true;
        }

        if (SymbolEqualityComparer.Default.Equals(type, symbols.Half)
            || SymbolEqualityComparer.Default.Equals(type, symbols.Int128)
            || SymbolEqualityComparer.Default.Equals(type, symbols.UInt128))
        {
            return true;
        }

        return IsNumberBaseType(type, symbols);
    }

    private static bool IsNumberBaseType(ITypeSymbol type, WellKnownSymbols symbols)
    {
        if (symbols.NumberBaseInterface is null)
        {
            return false;
        }

        if (type is INamedTypeSymbol named
            && named.IsGenericType
            && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, symbols.NumberBaseInterface))
        {
            return true;
        }

        foreach (var candidate in type.AllInterfaces)
        {
            if (candidate.IsGenericType
                && SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, symbols.NumberBaseInterface))
            {
                return true;
            }
        }

        if (type is not ITypeParameterSymbol typeParameter)
        {
            return false;
        }

        foreach (var constraint in typeParameter.ConstraintTypes)
        {
            if (IsNumberBaseType(constraint, symbols))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class BreakExitCollector
    {
        public Dictionary<ILocalSymbol, ITypeSymbol> Locals { get; } = new(SymbolEqualityComparer.Default);

        public bool HasBreak { get; private set; }

        public void Record(Dictionary<ILocalSymbol, ITypeSymbol> locals)
        {
            HasBreak = true;
            MergeInto(Locals, locals);
        }
    }

    private sealed class WellKnownSymbols(
        INamedTypeSymbol quantityInterface,
        INamedTypeSymbol? quantityValueInterface,
        INamedTypeSymbol? math,
        INamedTypeSymbol? mathF,
        INamedTypeSymbol? half,
        INamedTypeSymbol? int128,
        INamedTypeSymbol? uint128,
        INamedTypeSymbol? numberBaseInterface)
    {
        public INamedTypeSymbol QuantityInterface { get; } = quantityInterface;

        public INamedTypeSymbol? QuantityValueInterface { get; } = quantityValueInterface;

        public INamedTypeSymbol? Math { get; } = math;

        public INamedTypeSymbol? MathF { get; } = mathF;

        public INamedTypeSymbol? Half { get; } = half;

        public INamedTypeSymbol? Int128 { get; } = int128;

        public INamedTypeSymbol? UInt128 { get; } = uint128;

        public INamedTypeSymbol? NumberBaseInterface { get; } = numberBaseInterface;
    }
}