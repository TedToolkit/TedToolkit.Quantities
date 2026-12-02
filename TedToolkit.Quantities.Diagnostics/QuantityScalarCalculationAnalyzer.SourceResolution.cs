// -----------------------------------------------------------------------
// <copyright file="QuantityScalarCalculationAnalyzer.SourceResolution.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace TedToolkit.Quantities.Diagnostics;

public sealed partial class QuantityScalarCalculationAnalyzer
{
    private static QuantitySource? FindCalculationOperandSource(
        IOperation operation,
        Dictionary<object, QuantitySource> state,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return operation switch
        {
            IInvocationOperation invocation => FindBestArgumentSource(invocation, state, symbols, cancellationToken),
            IBinaryOperation binary =>
                FindSource(binary.LeftOperand, state, symbols, cancellationToken)
                ?? FindSource(binary.RightOperand, state, symbols, cancellationToken),
            ICompoundAssignmentOperation compound =>
                FindSource(compound.Target, state, symbols, cancellationToken)
                ?? FindSource(compound.Value, state, symbols, cancellationToken),
            IUnaryOperation unary =>
                FindSource(unary.Operand, state, symbols, cancellationToken),
            IIncrementOrDecrementOperation increment =>
                FindSource(increment.Target, state, symbols, cancellationToken),
            _ => null,
        };
    }

    private static QuantitySource? FindBestArgumentSource(
        IInvocationOperation invocation,
        Dictionary<object, QuantitySource> state,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        QuantitySource? fallback = null;
        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter?.RefKind == RefKind.Out)
            {
                continue;
            }

            var source = FindSource(argument.Value, state, symbols, cancellationToken);
            if (source is null)
            {
                continue;
            }

            if (HasQuantityAlternative(invocation, source.Value, symbols))
            {
                return source;
            }

            fallback ??= source;
        }

        return fallback;
    }

    private static QuantitySource? FindSource(
        IOperation operation,
        Dictionary<object, QuantitySource> state,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var direct = FindDirectSource(operation, symbols);
        if (direct is not null)
        {
            return direct;
        }

        if (TryGetCalculationName(operation, symbols, out _))
        {
            var innerSource = FindCalculationOperandSource(operation, state, symbols, cancellationToken);
            return innerSource is not null && HasQuantityAlternative(operation, innerSource.Value, symbols)
                ? innerSource
                : null;
        }

        return operation switch
        {
            ILocalReferenceOperation local when state.TryGetValue(local.Local, out var source) => source,
            IParameterReferenceOperation parameter when state.TryGetValue(parameter.Parameter, out var source) => source,
            IFlowCaptureReferenceOperation capture when state.TryGetValue(capture.Id, out var source) => source,
            IPropertyReferenceOperation property
                when property.Property.Name == "Value"
                    && property.Instance is not null
                    && IsNullableValueType(property.Instance.Type) =>
                FindSource(property.Instance, state, symbols, cancellationToken),
            IInvocationOperation invocation
                when invocation.TargetMethod.Name == "GetValueOrDefault"
                    && invocation.Instance is not null
                    && IsNullableValueType(invocation.Instance.Type) =>
                FindSource(invocation.Instance, state, symbols, cancellationToken)
                ?? (invocation.Arguments.Length == 1
                    ? FindSource(invocation.Arguments[0].Value, state, symbols, cancellationToken)
                    : null),
            IConversionOperation conversion when IsNumeric(conversion.Type, symbols) =>
                FindSource(conversion.Operand, state, symbols, cancellationToken),
            IParenthesizedOperation parenthesized =>
                FindSource(parenthesized.Operand, state, symbols, cancellationToken),
            ISimpleAssignmentOperation assignment =>
                FindSource(assignment.Value, state, symbols, cancellationToken),
            ICoalesceAssignmentOperation coalesceAssignment =>
                FindSource(coalesceAssignment.Target, state, symbols, cancellationToken)
                ?? FindSource(coalesceAssignment.Value, state, symbols, cancellationToken),
            ICoalesceOperation coalesce =>
                FindSource(coalesce.Value, state, symbols, cancellationToken)
                ?? FindSource(coalesce.WhenNull, state, symbols, cancellationToken),
            IConditionalAccessOperation conditionalAccess =>
                FindSource(conditionalAccess.WhenNotNull, state, symbols, cancellationToken),
            IConditionalOperation conditional =>
                FindSource(conditional.WhenTrue, state, symbols, cancellationToken)
                ?? (conditional.WhenFalse is not null
                    ? FindSource(conditional.WhenFalse, state, symbols, cancellationToken)
                    : null),
            _ => null,
        };
    }

    private static void ApplyPatternBinding(
        IPatternOperation pattern,
        IOperation value,
        Dictionary<object, QuantitySource> state,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        var source = FindSource(value, state, symbols, cancellationToken);
        ApplyPatternBindingFromSource(pattern, source, value.Type, state, symbols, cancellationToken);
    }

    private static void ApplyPatternBindingFromSource(
        IPatternOperation pattern,
        QuantitySource? source,
        ITypeSymbol? inputType,
        Dictionary<object, QuantitySource> state,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (pattern)
        {
            case IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declaredLocal, }:
                SetState(state, declaredLocal, source);
                break;

            case IBinaryPatternOperation binaryPattern:
                ApplyPatternBindingFromSource(binaryPattern.LeftPattern, source, inputType, state, symbols, cancellationToken);
                ApplyPatternBindingFromSource(binaryPattern.RightPattern, source, inputType, state, symbols, cancellationToken);
                break;

            case IRecursivePatternOperation recursivePattern:
                if (recursivePattern.DeclaredSymbol is ILocalSymbol recursiveLocal)
                {
                    SetState(state, recursiveLocal, source);
                }

                var matchedType = recursivePattern.MatchedType ?? inputType;
                foreach (var subpattern in recursivePattern.PropertySubpatterns)
                {
                    var memberSource = subpattern.Member is IPropertyReferenceOperation propRef
                        ? FindQuantityPropertySource(propRef.Instance?.Type ?? matchedType, propRef.Property, propRef.Type, symbols)
                        : null;
                    ApplyPatternBindingFromSource(
                        subpattern.Pattern,
                        memberSource,
                        subpattern.Member.Type,
                        state,
                        symbols,
                        cancellationToken);
                }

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

    private static bool TryGetTrackedKey(
        IOperation operation,
        Dictionary<CaptureId, ISymbol> captureTargets,
        out object key,
        out ISymbol? underlyingSymbol)
    {
        switch (operation)
        {
            case ILocalReferenceOperation local:
                key = local.Local;
                underlyingSymbol = local.Local;
                return true;

            case IParameterReferenceOperation parameter:
                key = parameter.Parameter;
                underlyingSymbol = parameter.Parameter;
                return true;

            case IFlowCaptureReferenceOperation capture:
                key = capture.Id;
                captureTargets.TryGetValue(capture.Id, out underlyingSymbol);
                return true;

            default:
                key = null!;
                underlyingSymbol = null;
                return false;
        }
    }

    private static ISymbol? UnwrapTrackedSymbol(IOperation operation, Dictionary<CaptureId, ISymbol> captureTargets)
    {
        return operation switch
        {
            ILocalReferenceOperation local => local.Local,
            IParameterReferenceOperation parameter => parameter.Parameter,
            IFlowCaptureReferenceOperation capture when captureTargets.TryGetValue(capture.Id, out var target) => target,
            IConversionOperation conversion => UnwrapTrackedSymbol(conversion.Operand, captureTargets),
            _ => null,
        };
    }

    private static QuantitySource? FindDirectSource(IOperation operation, WellKnownSymbols symbols)
    {
        return operation switch
        {
            IPropertyReferenceOperation property =>
                FindQuantityPropertySource(property.Instance?.Type, property.Property, property.Type, symbols),
            IInvocationOperation { TargetMethod.Name: "As", } invocation when IsNumeric(invocation.Type, symbols) =>
                GetQuantityType(invocation.Instance?.Type, symbols) is { } asType
                    ? new QuantitySource(asType, isBaseValue: false)
                    : null,
            IConversionOperation conversion when IsNumeric(conversion.Type, symbols) =>
                GetQuantityType(conversion.Operand.Type, symbols) is { } convType
                    ? new QuantitySource(convType, isBaseValue: true)
                    : null,
            _ => null,
        };
    }

    private static QuantitySource? FindQuantityPropertySource(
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
            return new QuantitySource(quantityType, isBaseValue: true);
        }

        var valueType = GetQuantityValueType(quantityType, symbols);
        return valueType is null
            || SymbolEqualityComparer.Default.Equals(UnwrapNullable(propertyType), UnwrapNullable(valueType))
            ? new QuantitySource(quantityType, isBaseValue: false)
            : null;
    }
}