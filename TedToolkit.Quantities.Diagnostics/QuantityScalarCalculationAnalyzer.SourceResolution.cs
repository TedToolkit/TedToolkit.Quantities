// -----------------------------------------------------------------------
// <copyright file="QuantityScalarCalculationAnalyzer.SourceResolution.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace TedToolkit.Quantities.Diagnostics;

public sealed partial class QuantityScalarCalculationAnalyzer
{
    private static ITypeSymbol? FindCalculationOperandSource(
        IOperation operation,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return operation switch
        {
            IInvocationOperation invocation => FindAnyArgumentSource(
                invocation.Arguments,
                scalarLocals,
                symbols,
                cancellationToken),
            IBinaryOperation binary => FindSource(
                    binary.LeftOperand,
                    scalarLocals,
                    symbols,
                    includeCalculations: true,
                    cancellationToken)
                ?? FindSource(
                    binary.RightOperand,
                    scalarLocals,
                    symbols,
                    includeCalculations: true,
                    cancellationToken),
            ICompoundAssignmentOperation compound => FindSource(
                    compound.Target,
                    scalarLocals,
                    symbols,
                    includeCalculations: true,
                    cancellationToken)
                ?? FindSource(
                    compound.Value,
                    scalarLocals,
                    symbols,
                    includeCalculations: true,
                    cancellationToken),
            IUnaryOperation unary => FindSource(
                unary.Operand,
                scalarLocals,
                symbols,
                includeCalculations: true,
                cancellationToken),
            IIncrementOrDecrementOperation increment => FindSource(
                increment.Target,
                scalarLocals,
                symbols,
                includeCalculations: true,
                cancellationToken),
            _ => null,
        };
    }

    private static ITypeSymbol? FindValueSource(
        IOperation operation,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        return FindSource(operation, scalarLocals, symbols, includeCalculations: false, cancellationToken);
    }

    private static bool ApplyPatternBinding(
        IPatternOperation pattern,
        IOperation value,
        Dictionary<ISymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols,
        bool monotonic,
        CancellationToken cancellationToken)
    {
        var source = FindValueSource(value, locals, symbols, cancellationToken);
        return ApplyPatternBindingFromSource(pattern, source, value.Type, locals, symbols, monotonic, cancellationToken);
    }

    private static void ApplyConditionPatternBindings(
        IOperation condition,
        Dictionary<ISymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (condition)
        {
            case IIsPatternOperation isPattern:
                ApplyPatternBinding(isPattern.Pattern, isPattern.Value, locals, symbols, monotonic: false, cancellationToken);
                break;

            case IParenthesizedOperation parenthesized:
                ApplyConditionPatternBindings(parenthesized.Operand, locals, symbols, cancellationToken);
                break;

            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd, } binary:
                ApplyConditionPatternBindings(binary.LeftOperand, locals, symbols, cancellationToken);
                ApplyConditionPatternBindings(binary.RightOperand, locals, symbols, cancellationToken);
                break;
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

    private static bool TryGetTrackedSymbol(IOperation operation, out ISymbol symbol)
    {
        switch (operation)
        {
            case ILocalReferenceOperation local:
                symbol = local.Local;
                return true;

            case IParameterReferenceOperation parameter:
                symbol = parameter.Parameter;
                return true;

            default:
                symbol = null!;
                return false;
        }
    }

    private static ISymbol? UnwrapTrackedSymbol(IOperation operation)
    {
        return operation switch
        {
            ILocalReferenceOperation local => local.Local,
            IParameterReferenceOperation parameter => parameter.Parameter,
            IConversionOperation conversion => UnwrapTrackedSymbol(conversion.Operand),
            _ => null,
        };
    }

    private static ITypeSymbol? FindAnyArgumentSource(
        in ImmutableArray<IArgumentOperation> arguments,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        foreach (var argument in arguments)
        {
            if (argument.Parameter?.RefKind == RefKind.Out)
            {
                continue;
            }

            var source = FindSource(argument.Value, scalarLocals, symbols, includeCalculations: true, cancellationToken);
            if (source is not null)
            {
                return source;
            }
        }

        return null;
    }

    private static ITypeSymbol? FindSource(
        IOperation operation,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols,
        bool includeCalculations,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var direct = FindDirectSource(operation, symbols);
        if (direct is not null)
        {
            return direct;
        }

        if (includeCalculations && TryGetCalculationName(operation, symbols, out _))
        {
            return FindCalculationOperandSource(operation, scalarLocals, symbols, cancellationToken);
        }

        switch (operation)
        {
            case ILocalReferenceOperation local when scalarLocals.TryGetValue(local.Local, out var source):
                return source;

            case IParameterReferenceOperation parameter when scalarLocals.TryGetValue(parameter.Parameter, out var source):
                return source;

            case IPropertyReferenceOperation property
                when property.Property.Name == "Value"
                    && property.Instance is not null
                    && IsNullableValueType(property.Instance.Type):
                return FindSource(property.Instance, scalarLocals, symbols, includeCalculations, cancellationToken);

            case IInvocationOperation invocation
                when invocation.TargetMethod.Name == "GetValueOrDefault"
                    && invocation.Instance is not null
                    && IsNullableValueType(invocation.Instance.Type):
                return FindSource(invocation.Instance, scalarLocals, symbols, includeCalculations, cancellationToken)
                    ?? (invocation.Arguments.Length == 1
                        ? FindSource(invocation.Arguments[0].Value, scalarLocals, symbols, includeCalculations, cancellationToken)
                        : null);

            case IConversionOperation conversion when IsNumeric(conversion.Type, symbols):
                return FindSource(conversion.Operand, scalarLocals, symbols, includeCalculations, cancellationToken);

            case IParenthesizedOperation parenthesized:
                return FindSource(parenthesized.Operand, scalarLocals, symbols, includeCalculations, cancellationToken);

            case ISimpleAssignmentOperation assignment:
                return FindSource(assignment.Value, scalarLocals, symbols, includeCalculations, cancellationToken);

            case ICoalesceAssignmentOperation coalesceAssignment:
                return FindSource(coalesceAssignment.Target, scalarLocals, symbols, includeCalculations, cancellationToken)
                    ?? FindSource(coalesceAssignment.Value, scalarLocals, symbols, includeCalculations, cancellationToken);

            case IConditionalOperation conditional:
                return FindConditionalSource(conditional, scalarLocals, symbols, includeCalculations, cancellationToken);

            case ISwitchExpressionOperation switchExpression:
                return FindSwitchExpressionSource(switchExpression, scalarLocals, symbols, includeCalculations, cancellationToken);

            case ICoalesceOperation coalesce:
                return FindSource(coalesce.Value, scalarLocals, symbols, includeCalculations, cancellationToken)
                    ?? FindSource(coalesce.WhenNull, scalarLocals, symbols, includeCalculations, cancellationToken);

            case IConditionalAccessOperation conditionalAccess:
                return FindSource(conditionalAccess.WhenNotNull, scalarLocals, symbols, includeCalculations, cancellationToken);

            default:
                return null;
        }
    }

    private static ITypeSymbol? FindConditionalSource(
        IConditionalOperation conditional,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols,
        bool includeCalculations,
        CancellationToken cancellationToken)
    {
        var trueLocals = CloneLocals(scalarLocals);
        ApplyConditionPatternBindings(conditional.Condition, trueLocals, symbols, cancellationToken);
        return FindSource(conditional.WhenTrue, trueLocals, symbols, includeCalculations, cancellationToken)
            ?? (conditional.WhenFalse is not null
                ? FindSource(conditional.WhenFalse, scalarLocals, symbols, includeCalculations, cancellationToken)
                : null);
    }

    private static ITypeSymbol? FindSwitchExpressionSource(
        ISwitchExpressionOperation switchExpression,
        Dictionary<ISymbol, ITypeSymbol> scalarLocals,
        WellKnownSymbols symbols,
        bool includeCalculations,
        CancellationToken cancellationToken)
    {
        foreach (var arm in switchExpression.Arms)
        {
            var armLocals = CloneLocals(scalarLocals);
            ApplyPatternBinding(arm.Pattern, switchExpression.Value, armLocals, symbols, monotonic: false, cancellationToken);
            var source = FindSource(arm.Value, armLocals, symbols, includeCalculations, cancellationToken);
            if (source is not null)
            {
                return source;
            }
        }

        return null;
    }

    private static bool ApplyPatternBindingFromSource(
        IPatternOperation pattern,
        ITypeSymbol? source,
        ITypeSymbol? inputType,
        Dictionary<ISymbol, ITypeSymbol> locals,
        WellKnownSymbols symbols,
        bool monotonic,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (pattern)
        {
            case IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declaredLocal, }:
                return UpdateLocal(locals, declaredLocal, source, monotonic);

            case IBinaryPatternOperation binaryPattern:
                var leftChanged = ApplyPatternBindingFromSource(
                    binaryPattern.LeftPattern,
                    source,
                    inputType,
                    locals,
                    symbols,
                    monotonic,
                    cancellationToken);
                var rightChanged = ApplyPatternBindingFromSource(
                    binaryPattern.RightPattern,
                    source,
                    inputType,
                    locals,
                    symbols,
                    monotonic,
                    cancellationToken);
                return leftChanged || rightChanged;

            case IRecursivePatternOperation recursivePattern:
                var changed = false;
                if (recursivePattern.DeclaredSymbol is ILocalSymbol recursiveLocal)
                {
                    changed |= UpdateLocal(locals, recursiveLocal, source, monotonic);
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

                    changed |= ApplyPatternBindingFromSource(
                        subpattern.Pattern,
                        memberSource,
                        subpattern.Member.Type,
                        locals,
                        symbols,
                        monotonic,
                        cancellationToken);
                }

                return changed;

            default:
                return false;
        }
    }

    private static bool UpdateLocal(
        Dictionary<ISymbol, ITypeSymbol> locals,
        ISymbol local,
        ITypeSymbol? source,
        bool monotonic)
    {
        if (monotonic)
        {
            if (source is null || locals.ContainsKey(local))
            {
                return false;
            }

            locals[local] = source;
            return true;
        }

        if (source is not null)
        {
            locals[local] = source;
        }
        else
        {
            locals.Remove(local);
        }

        return false;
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
}