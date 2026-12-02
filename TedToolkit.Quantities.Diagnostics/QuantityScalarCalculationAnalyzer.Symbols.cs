// -----------------------------------------------------------------------
// <copyright file="QuantityScalarCalculationAnalyzer.Symbols.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace TedToolkit.Quantities.Diagnostics;

public sealed partial class QuantityScalarCalculationAnalyzer
{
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

    private static bool IsNullableValueType(ITypeSymbol? type)
    {
        return type is INamedTypeSymbol nullable
            && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && nullable.TypeArguments.Length == 1;
    }

    private static bool IsNonNullableValueType(ITypeSymbol? type)
    {
        return type?.IsValueType == true
            && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;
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

    private static bool HasQuantityAlternative(IOperation operation, ITypeSymbol quantityType)
    {
        if (operation is not IInvocationOperation invocation)
        {
            return true;
        }

        return HasQuantityMemberAlternative(
            quantityType,
            invocation.TargetMethod.Name,
            invocation.Arguments.Length);
    }

    private static bool HasQuantityMemberAlternative(
        ITypeSymbol quantityType,
        string methodName,
        int argumentCount)
    {
        var unwrapped = UnwrapNullable(quantityType);
        if (unwrapped is null)
        {
            return false;
        }

        if (HasDirectQuantityMemberAlternative(unwrapped, methodName, argumentCount))
        {
            return true;
        }

        foreach (var iface in unwrapped.AllInterfaces)
        {
            if (HasDirectQuantityMemberAlternative(iface, methodName, argumentCount))
            {
                return true;
            }
        }

        if (unwrapped is not ITypeParameterSymbol typeParameter)
        {
            return false;
        }

        foreach (var constraint in typeParameter.ConstraintTypes)
        {
            if (HasQuantityMemberAlternative(constraint, methodName, argumentCount))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasDirectQuantityMemberAlternative(
        ITypeSymbol type,
        string methodName,
        int argumentCount)
    {
        foreach (var member in type.GetMembers(methodName))
        {
            if (member.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }

            if (methodName == "Sign"
                && argumentCount == 1
                && member is IPropertySymbol { IsStatic: false, GetMethod.DeclaredAccessibility: Accessibility.Public, })
            {
                return true;
            }

            if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary, } method)
            {
                continue;
            }

            var expectedParameters = method.IsStatic ? argumentCount : argumentCount - 1;
            if (expectedParameters < 0 || expectedParameters > method.Parameters.Length)
            {
                continue;
            }

            var requiredParameters = 0;
            foreach (var parameter in method.Parameters)
            {
                if (!parameter.IsOptional && !parameter.IsParams)
                {
                    requiredParameters++;
                }
            }

            if (expectedParameters >= requiredParameters)
            {
                return true;
            }
        }

        return false;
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

        public static WellKnownSymbols? TryCreate(Compilation compilation)
        {
            var quantityInterface = compilation.GetTypeByMetadataName("TedToolkit.Quantities.IQuantity");
            if (quantityInterface is null)
            {
                return null;
            }

            return new(
                quantityInterface,
                compilation.GetTypeByMetadataName("TedToolkit.Quantities.IQuantityValue`1"),
                compilation.GetTypeByMetadataName("System.Math"),
                compilation.GetTypeByMetadataName("System.MathF"),
                compilation.GetTypeByMetadataName("System.Half"),
                compilation.GetTypeByMetadataName("System.Int128"),
                compilation.GetTypeByMetadataName("System.UInt128"),
                compilation.GetTypeByMetadataName("System.Numerics.INumberBase`1"));
        }
    }
}