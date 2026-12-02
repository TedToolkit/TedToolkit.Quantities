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
                startContext.Compilation.GetTypeByMetadataName("System.MathF"));

            startContext.RegisterOperationBlockAction(blockContext => AnalyzeBlock(blockContext, symbols));
        });
    }

    private static void AnalyzeBlock(OperationBlockAnalysisContext context, WellKnownSymbols symbols)
    {
        var scalarLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var block in context.OperationBlocks)
        {
            WalkOperation(block, context, symbols, scalarLocals, insideReportedCalculation: false);
        }
    }

    private static void WalkOperation(
        IOperation operation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool insideReportedCalculation)
    {
        switch (operation)
        {
            case IVariableDeclaratorOperation declarator:
                if (declarator.Initializer is not null)
                {
                    WalkOperation(declarator.Initializer.Value, context, symbols, scalarLocals, insideReportedCalculation: false);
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
                WalkOperation(assignment.Value, context, symbols, scalarLocals, insideReportedCalculation: false);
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
                    WalkOperation(assignment.Target, context, symbols, scalarLocals, insideReportedCalculation: false);
                }

                return;

            case IConditionalOperation conditional:
                WalkOperation(conditional.Condition, context, symbols, scalarLocals, insideReportedCalculation: false);
                if (conditional.Type is null)
                {
                    var trueLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(scalarLocals, SymbolEqualityComparer.Default);
                    WalkOperation(conditional.WhenTrue, context, symbols, trueLocals, insideReportedCalculation: false);

                    var falseLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(scalarLocals, SymbolEqualityComparer.Default);
                    if (conditional.WhenFalse is not null)
                    {
                        WalkOperation(conditional.WhenFalse, context, symbols, falseLocals, insideReportedCalculation: false);
                    }

                    MergeBranchLocals(scalarLocals, trueLocals, falseLocals);
                }
                else
                {
                    WalkOperation(conditional.WhenTrue, context, symbols, scalarLocals, insideReportedCalculation);
                    if (conditional.WhenFalse is not null)
                    {
                        WalkOperation(conditional.WhenFalse, context, symbols, scalarLocals, insideReportedCalculation);
                    }
                }

                return;

            case IAnonymousFunctionOperation or ILocalFunctionOperation:
                var capturedLocals = new Dictionary<ILocalSymbol, ITypeSymbol>(scalarLocals, SymbolEqualityComparer.Default);
                foreach (var child in operation.ChildOperations)
                {
                    WalkOperation(child, context, symbols, capturedLocals, insideReportedCalculation: false);
                }

                return;

            case IArgumentOperation argument when argument.Parameter?.RefKind is RefKind.Ref or RefKind.Out:
                WalkOperation(argument.Value, context, symbols, scalarLocals, insideReportedCalculation: false);
                if (argument.Value is ILocalReferenceOperation refLocal)
                {
                    scalarLocals.Remove(refLocal.Local);
                }

                return;
        }

        if (TryGetCalculationName(operation, symbols, out var calculationName))
        {
            if (!insideReportedCalculation)
            {
                var source = FindCalculationOperandSource(operation, scalarLocals, symbols);
                if (source is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Rule, operation.Syntax.GetLocation(), source.Name, calculationName));
                    WalkCalculationChildren(operation, context, symbols, scalarLocals, insideReportedCalculation: true);
                    return;
                }
            }

            WalkCalculationChildren(operation, context, symbols, scalarLocals, insideReportedCalculation);
            return;
        }

        var nextInsideReported = insideReportedCalculation && IsTransparentValueNode(operation);
        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, context, symbols, scalarLocals, nextInsideReported);
        }
    }

    private static void WalkCalculationChildren(
        IOperation operation,
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        bool insideReportedCalculation)
    {
        if (operation is IInvocationOperation invocation)
        {
            if (invocation.Instance is not null)
            {
                WalkOperation(invocation.Instance, context, symbols, scalarLocals, insideReportedCalculation: false);
            }

            foreach (var argument in invocation.Arguments)
            {
                WalkOperation(argument.Value, context, symbols, scalarLocals, insideReportedCalculation);
            }

            return;
        }

        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, context, symbols, scalarLocals, insideReportedCalculation);
        }
    }

    private static void MergeBranchLocals(
        Dictionary<ILocalSymbol, ITypeSymbol> target,
        Dictionary<ILocalSymbol, ITypeSymbol> trueLocals,
        Dictionary<ILocalSymbol, ITypeSymbol> falseLocals)
    {
        target.Clear();
        foreach (var pair in trueLocals)
        {
            target[pair.Key] = pair.Value;
        }

        foreach (var pair in falseLocals)
        {
            if (!target.ContainsKey(pair.Key))
            {
                target[pair.Key] = pair.Value;
            }
        }
    }

    private static bool IsTransparentValueNode(IOperation operation)
    {
        return operation is IParenthesizedOperation
            or ICoalesceOperation
            or IConditionalAccessOperation
            or IArgumentOperation
            || (operation is IConversionOperation conversion && IsNumeric(conversion.Type));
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
                && IsNumeric(containingType)
                && NumericMathMethodNames.Contains(invocation.TargetMethod.Name))
            {
                name = containingType.Name + "." + invocation.TargetMethod.Name;
                return true;
            }
        }

        if (operation is IBinaryOperation binary
            && IsNumeric(binary.Type)
            && (binary.OperatorMethod is null || IsNumeric(binary.OperatorMethod.ContainingType))
            && binary.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply
                or BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder)
        {
            name = "an arithmetic operation";
            return true;
        }

        if (operation is ICompoundAssignmentOperation compound
            && IsNumeric(compound.Type)
            && (compound.OperatorMethod is null || IsNumeric(compound.OperatorMethod.ContainingType))
            && compound.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply
                or BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder)
        {
            name = "an arithmetic operation";
            return true;
        }

        if (operation is IUnaryOperation unary
            && IsNumeric(unary.Type)
            && (unary.OperatorMethod is null || IsNumeric(unary.OperatorMethod.ContainingType))
            && unary.OperatorKind is UnaryOperatorKind.Plus or UnaryOperatorKind.Minus)
        {
            name = "an arithmetic operation";
            return true;
        }

        if (operation is IIncrementOrDecrementOperation increment
            && IsNumeric(increment.Type)
            && (increment.OperatorMethod is null || IsNumeric(increment.OperatorMethod.ContainingType)))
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
            IConversionOperation conversion when IsNumeric(conversion.Type) =>
                FindOperandSource(conversion.Operand, scalarLocals, symbols),
            IParenthesizedOperation parenthesized =>
                FindOperandSource(parenthesized.Operand, scalarLocals, symbols),
            IConditionalOperation conditional =>
                FindOperandSource(conditional.WhenTrue, scalarLocals, symbols)
                ?? (conditional.WhenFalse is not null
                    ? FindOperandSource(conditional.WhenFalse, scalarLocals, symbols)
                    : null),
            ICoalesceOperation coalesce =>
                FindOperandSource(coalesce.Value, scalarLocals, symbols)
                ?? FindOperandSource(coalesce.WhenNull, scalarLocals, symbols),
            IConditionalAccessOperation conditionalAccess =>
                FindOperandSource(conditionalAccess.WhenNotNull, scalarLocals, symbols),
            _ => null,
        };
    }

    private static ITypeSymbol? FindValueSource(
        IOperation operation,
        Dictionary<ILocalSymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols)
    {
        return FindDirectSource(operation, symbols) ?? operation switch
        {
            ILocalReferenceOperation local when scalarLocals.TryGetValue(local.Local, out var source) => source,
            IConversionOperation conversion when IsNumeric(conversion.Type) =>
                FindValueSource(conversion.Operand, scalarLocals, symbols),
            IParenthesizedOperation parenthesized =>
                FindValueSource(parenthesized.Operand, scalarLocals, symbols),
            IConditionalOperation conditional =>
                FindValueSource(conditional.WhenTrue, scalarLocals, symbols)
                ?? (conditional.WhenFalse is not null
                    ? FindValueSource(conditional.WhenFalse, scalarLocals, symbols)
                    : null),
            ICoalesceOperation coalesce =>
                FindValueSource(coalesce.Value, scalarLocals, symbols)
                ?? FindValueSource(coalesce.WhenNull, scalarLocals, symbols),
            IConditionalAccessOperation conditionalAccess =>
                FindValueSource(conditionalAccess.WhenNotNull, scalarLocals, symbols),
            _ => null,
        };
    }

    private static ITypeSymbol? FindDirectSource(IOperation operation, WellKnownSymbols symbols)
    {
        switch (operation)
        {
            case IPropertyReferenceOperation property when IsNumeric(property.Type) && property.Property.Name != "Sign":
                var quantityType = GetQuantityType(property.Instance?.Type, symbols);
                if (quantityType is null)
                {
                    return null;
                }

                if (property.Property.Name == "Value")
                {
                    return quantityType;
                }

                var valueType = GetQuantityValueType(quantityType, symbols);
                if (valueType is null
                    || SymbolEqualityComparer.Default.Equals(UnwrapNullable(property.Type), UnwrapNullable(valueType)))
                {
                    return quantityType;
                }

                return null;

            case IInvocationOperation invocation when invocation.TargetMethod.Name == "As" && IsNumeric(invocation.Type):
                return GetQuantityType(invocation.Instance?.Type, symbols);

            case IConversionOperation conversion when IsNumeric(conversion.Type):
                return GetQuantityType(conversion.Operand.Type, symbols);

            default:
                return null;
        }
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

    private static bool IsNumeric(ITypeSymbol? type)
    {
        return UnwrapNullable(type)?.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or
            SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or
            SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;
    }

    private sealed class WellKnownSymbols(
        INamedTypeSymbol quantityInterface,
        INamedTypeSymbol? quantityValueInterface,
        INamedTypeSymbol? math,
        INamedTypeSymbol? mathF)
    {
        public INamedTypeSymbol QuantityInterface { get; } = quantityInterface;

        public INamedTypeSymbol? QuantityValueInterface { get; } = quantityValueInterface;

        public INamedTypeSymbol? Math { get; } = math;

        public INamedTypeSymbol? MathF { get; } = mathF;
    }
}