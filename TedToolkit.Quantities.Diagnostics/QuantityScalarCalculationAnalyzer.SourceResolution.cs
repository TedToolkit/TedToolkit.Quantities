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
    private static QuantitySource? FindPreservedCalculationOperandSource(
        IOperation operation,
        Dictionary<object, QuantitySource> state,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (operation)
        {
            case IInvocationOperation invocation:
                return FindBestPreservedArgumentSource(invocation, state, symbols, cancellationToken);

            case IBinaryOperation binary:
                var leftSource = FindSource(binary.LeftOperand, state, symbols, cancellationToken);
                var rightSource = FindSource(binary.RightOperand, state, symbols, cancellationToken);
                return PreservesBinaryQuantityDimension(binary.OperatorKind, leftSource is not null, rightSource is not null)
                    ? leftSource ?? rightSource
                    : null;

            case ICompoundAssignmentOperation compound:
                var targetSource = FindSource(compound.Target, state, symbols, cancellationToken);
                var valueSource = FindSource(compound.Value, state, symbols, cancellationToken);
                return PreservesBinaryQuantityDimension(compound.OperatorKind, targetSource is not null, valueSource is not null)
                    ? targetSource ?? valueSource
                    : null;

            case IUnaryOperation unary:
                return FindSource(unary.Operand, state, symbols, cancellationToken);

            case IIncrementOrDecrementOperation increment:
                return FindSource(increment.Target, state, symbols, cancellationToken);

            default:
                return null;
        }
    }

    private static QuantitySource? FindBestPreservedArgumentSource(
        IInvocationOperation invocation,
        Dictionary<object, QuantitySource> state,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        QuantitySource? fallback = null;
        for (var index = 0; index < invocation.Arguments.Length; index++)
        {
            var argument = invocation.Arguments[index];
            if (argument.Parameter?.RefKind == RefKind.Out
                || !PreservesArgumentDimension(invocation, index))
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
            var innerSource = FindPreservedCalculationOperandSource(operation, state, symbols, cancellationToken);
            if (innerSource is null)
            {
                return null;
            }

            if (HasQuantityAlternative(operation, innerSource.Value, symbols))
            {
                return innerSource;
            }

            return new QuantitySource(innerSource.Value.Type, isBaseValue: false);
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
            _ => null,
        };
    }

    private static void ApplyPatternBinding(
        IPatternOperation pattern,
        IOperation value,
        in WalkContext walk)
    {
        var cancellationToken = walk.Context.CancellationToken;
        var source = FindSource(value, walk.State, walk.Symbols, cancellationToken);
        var tupleSources = GetTupleElementSources(value, walk.State, walk.CaptureTupleSources, walk.Symbols, cancellationToken);
        ApplyPatternBindingFromSource(pattern, source, tupleSources, value.Type, in walk);
    }

    private static void ApplyPatternBindingFromSource(
        IPatternOperation pattern,
        QuantitySource? source,
        QuantitySource?[]? tupleSources,
        ITypeSymbol? inputType,
        in WalkContext walk)
    {
        walk.Context.CancellationToken.ThrowIfCancellationRequested();
        switch (pattern)
        {
            case IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declaredLocal, }:
                SetSymbolState(declaredLocal, source, in walk);
                break;

            case IBinaryPatternOperation binaryPattern:
                ApplyPatternBindingFromSource(
                    binaryPattern.LeftPattern,
                    source,
                    tupleSources,
                    inputType,
                    in walk);
                ApplyPatternBindingFromSource(
                    binaryPattern.RightPattern,
                    source,
                    tupleSources,
                    inputType,
                    in walk);
                break;

            case IRecursivePatternOperation recursivePattern:
                if (recursivePattern.DeclaredSymbol is ILocalSymbol recursiveLocal)
                {
                    SetSymbolState(recursiveLocal, source, in walk);
                }

                if (tupleSources is not null && recursivePattern.DeconstructionSubpatterns.Length > 0)
                {
                    var count = Math.Min(tupleSources.Length, recursivePattern.DeconstructionSubpatterns.Length);
                    for (var index = 0; index < count; index++)
                    {
                        var subpattern = recursivePattern.DeconstructionSubpatterns[index];
                        ApplyPatternBindingFromSource(
                            subpattern,
                            tupleSources[index],
                            tupleSources: null,
                            subpattern.InputType,
                            in walk);
                    }
                }

                var matchedType = recursivePattern.MatchedType ?? inputType;
                foreach (var subpattern in recursivePattern.PropertySubpatterns)
                {
                    var memberSource = subpattern.Member is IPropertyReferenceOperation propRef
                        ? FindQuantityPropertySource(propRef.Instance?.Type ?? matchedType, propRef.Property, propRef.Type, walk.Symbols)
                        : null;
                    ApplyPatternBindingFromSource(
                        subpattern.Pattern,
                        memberSource,
                        tupleSources: null,
                        subpattern.Member.Type,
                        in walk);
                }

                break;
        }
    }

    private static QuantitySource?[]? GetTupleElementSources(
        IOperation value,
        Dictionary<object, QuantitySource> state,
        Dictionary<CaptureId, QuantitySource?[]> captureTupleSources,
        WellKnownSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (UnwrapTuple(value) is { } tuple)
        {
            var sources = new QuantitySource?[tuple.Elements.Length];
            for (var index = 0; index < tuple.Elements.Length; index++)
            {
                sources[index] = FindSource(tuple.Elements[index], state, symbols, cancellationToken);
            }

            return sources;
        }

        while (value is IConversionOperation or IParenthesizedOperation)
        {
            value = value is IConversionOperation conversion
                ? conversion.Operand
                : ((IParenthesizedOperation)value).Operand;
        }

        return value is IFlowCaptureReferenceOperation capture
            && captureTupleSources.TryGetValue(capture.Id, out var capturedSources)
            ? capturedSources
            : null;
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

    private static void AddCaptureTargets(
        CaptureId captureId,
        IOperation value,
        Dictionary<CaptureId, HashSet<ISymbol>> captureTargets)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }

        switch (value)
        {
            case ILocalReferenceOperation local:
                GetOrCreateCaptureTargets(captureId, captureTargets).Add(local.Local);
                break;

            case IParameterReferenceOperation parameter:
                GetOrCreateCaptureTargets(captureId, captureTargets).Add(parameter.Parameter);
                break;

            case IFlowCaptureReferenceOperation other when captureTargets.TryGetValue(other.Id, out var existing):
                GetOrCreateCaptureTargets(captureId, captureTargets).UnionWith(existing);
                break;
        }
    }

    private static HashSet<ISymbol> GetOrCreateCaptureTargets(
        CaptureId captureId,
        Dictionary<CaptureId, HashSet<ISymbol>> captureTargets)
    {
        if (!captureTargets.TryGetValue(captureId, out var targets))
        {
            targets = new(SymbolEqualityComparer.Default);
            captureTargets[captureId] = targets;
        }

        return targets;
    }

    private static ISymbol? TryGetSingleTrackedSymbol(
        IOperation operation,
        Dictionary<CaptureId, HashSet<ISymbol>> captureTargets)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }

        return operation switch
        {
            ILocalReferenceOperation local => local.Local,
            IParameterReferenceOperation parameter => parameter.Parameter,
            IFlowCaptureReferenceOperation capture
                when captureTargets.TryGetValue(capture.Id, out var targets) && targets.Count == 1 =>
                GetSingleSymbol(targets),
            _ => null,
        };
    }

    private static ISymbol GetSingleSymbol(HashSet<ISymbol> targets)
    {
        foreach (var target in targets)
        {
            return target;
        }

        throw new InvalidOperationException("Capture target set must contain an element.");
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
        if (!IsNumeric(propertyType, symbols) || property.IsIndexer || property.Name == "Sign")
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