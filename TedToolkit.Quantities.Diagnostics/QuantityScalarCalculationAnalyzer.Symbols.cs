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

    private static bool IsNullableValueType(ITypeSymbol? type)
    {
        return type is INamedTypeSymbol
        {
            OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
            TypeArguments.Length: 1,
        };
    }

    private static ITypeSymbol? UnwrapNullable(ITypeSymbol? type)
    {
        return IsNullableValueType(type)
            ? ((INamedTypeSymbol)type!).TypeArguments[0]
            : type;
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

        if (IsNumericArithmetic(operation, symbols))
        {
            name = "an arithmetic operation";
            return true;
        }

        name = null;
        return false;
    }

    private static bool IsNumericArithmetic(IOperation operation, WellKnownSymbols symbols)
    {
        return operation switch
        {
            IBinaryOperation binary
                when binary.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract
                    or BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder =>
                IsNumeric(binary.Type, symbols) && IsNumericOperatorMethod(binary.OperatorMethod, symbols),

            ICompoundAssignmentOperation compound
                when compound.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract
                    or BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder =>
                IsNumeric(compound.Type, symbols) && IsNumericOperatorMethod(compound.OperatorMethod, symbols),

            IUnaryOperation { OperatorKind: UnaryOperatorKind.Plus or UnaryOperatorKind.Minus, } unary =>
                IsNumeric(unary.Type, symbols) && IsNumericOperatorMethod(unary.OperatorMethod, symbols),

            IIncrementOrDecrementOperation increment =>
                IsNumeric(increment.Type, symbols) && IsNumericOperatorMethod(increment.OperatorMethod, symbols),

            _ => false,
        };
    }

    private static bool HasQuantityAlternative(IOperation operation, in QuantitySource source, WellKnownSymbols symbols)
    {
        if (operation is not IInvocationOperation invocation)
        {
            return true;
        }

        if (RequiresBaseUnitForAlternative(invocation.TargetMethod.Name) && !source.IsBaseValue)
        {
            return false;
        }

        foreach (var candidate in EnumerateCandidateTypes(source.Type))
        {
            if (HasDirectQuantityMemberAlternative(candidate, invocation, symbols))
            {
                return true;
            }
        }

        return false;
    }

    private static bool RequiresBaseUnitForAlternative(string methodName)
    {
        return methodName is "Floor" or "Ceiling" or "Round" or "Truncate";
    }

    private static bool PreservesArgumentDimension(IInvocationOperation invocation, int argumentIndex)
    {
        return invocation.TargetMethod.Name switch
        {
            "CopySign" => argumentIndex == 0,
            "Lerp" => argumentIndex < 2,
            "Abs" or "Ceiling" or "Clamp" or "Floor"
                or "Max" or "MaxMagnitude" or "MaxMagnitudeNumber" or "MaxNumber"
                or "Min" or "MinMagnitude" or "MinMagnitudeNumber" or "MinNumber"
                or "Round" or "Truncate" => true,
            _ => false,
        };
    }

    private static bool PreservesBinaryQuantityDimension(
        BinaryOperatorKind operatorKind,
        bool leftTainted,
        bool rightTainted)
    {
        return operatorKind switch
        {
            BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Remainder => true,
            BinaryOperatorKind.Multiply => leftTainted != rightTainted,
            BinaryOperatorKind.Divide => leftTainted && !rightTainted,
            _ => false,
        };
    }

    private static bool HasDirectQuantityMemberAlternative(
        ITypeSymbol type,
        IInvocationOperation invocation,
        WellKnownSymbols symbols)
    {
        var methodName = invocation.TargetMethod.Name;
        var arguments = invocation.Arguments;

        foreach (var member in type.GetMembers(methodName))
        {
            if (member.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }

            if (methodName == "Sign"
                && arguments.Length == 1
                && member is IPropertySymbol { IsStatic: false, GetMethod.DeclaredAccessibility: Accessibility.Public, })
            {
                return true;
            }

            if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary, } method
                && MatchesMethodAlternative(method, arguments, symbols))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesMethodAlternative(
        IMethodSymbol method,
        in System.Collections.Immutable.ImmutableArray<IArgumentOperation> arguments,
        WellKnownSymbols symbols)
    {
        var argOffset = method.IsStatic ? 0 : 1;
        var expectedParameters = arguments.Length - argOffset;
        if (expectedParameters < 0 || expectedParameters > method.Parameters.Length)
        {
            return false;
        }

        var requiredParameters = 0;
        foreach (var parameter in method.Parameters)
        {
            if (!parameter.IsOptional && !parameter.IsParams)
            {
                requiredParameters++;
            }
        }

        if (expectedParameters < requiredParameters)
        {
            return false;
        }

        for (var index = 0; index < expectedParameters; index++)
        {
            var parameterType = UnwrapNullable(method.Parameters[index].Type);
            var argumentType = UnwrapNullable(arguments[index + argOffset].Value.Type);
            if (GetQuantityType(parameterType, symbols) is not null)
            {
                continue;
            }

            if (!SymbolEqualityComparer.Default.Equals(parameterType, argumentType))
            {
                return false;
            }
        }

        return true;
    }

    private static ITypeSymbol? GetQuantityType(ITypeSymbol? type, WellKnownSymbols symbols)
    {
        var unwrapped = UnwrapNullable(type);
        if (unwrapped is null)
        {
            return null;
        }

        foreach (var candidate in EnumerateCandidateTypes(unwrapped))
        {
            if (SymbolEqualityComparer.Default.Equals(candidate, symbols.QuantityInterface))
            {
                return unwrapped;
            }
        }

        return null;
    }

    private static ITypeSymbol? GetQuantityValueType(ITypeSymbol quantityType, WellKnownSymbols symbols)
    {
        return FindGenericInterface(quantityType, symbols.QuantityValueInterface)?.TypeArguments[0];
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

        return containingType is
        {
            TypeKind: TypeKind.Interface,
            ContainingNamespace:
            {
                Name: "Numerics",
                ContainingNamespace:
                {
                    Name: "System",
                    ContainingNamespace.IsGlobalNamespace: true,
                },
            },
        };
    }

    private static bool IsNumeric(ITypeSymbol? type, WellKnownSymbols symbols)
    {
        type = UnwrapNullable(type);
        if (type is null || GetQuantityType(type, symbols) is not null)
        {
            return false;
        }

        if (type.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16
            or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32
            or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single
            or SpecialType.System_Double or SpecialType.System_Decimal or SpecialType.System_IntPtr
            or SpecialType.System_UIntPtr)
        {
            return true;
        }

        if (SymbolEqualityComparer.Default.Equals(type, symbols.Half)
            || SymbolEqualityComparer.Default.Equals(type, symbols.Int128)
            || SymbolEqualityComparer.Default.Equals(type, symbols.UInt128))
        {
            return true;
        }

        return FindGenericInterface(type, symbols.NumberBaseInterface) is not null;
    }

    private static INamedTypeSymbol? FindGenericInterface(ITypeSymbol type, INamedTypeSymbol? genericInterface)
    {
        if (genericInterface is null)
        {
            return null;
        }

        foreach (var candidate in EnumerateCandidateTypes(type))
        {
            if (candidate is INamedTypeSymbol { IsGenericType: true, } named
                && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, genericInterface))
            {
                return named;
            }
        }

        return null;
    }

    private static IEnumerable<ITypeSymbol> EnumerateCandidateTypes(ITypeSymbol? type)
    {
        var unwrapped = UnwrapNullable(type);
        if (unwrapped is null)
        {
            yield break;
        }

        yield return unwrapped;
        foreach (var iface in unwrapped.AllInterfaces)
        {
            yield return iface;
        }

        if (unwrapped is not ITypeParameterSymbol typeParameter)
        {
            yield break;
        }

        foreach (var constraint in typeParameter.ConstraintTypes)
        {
            foreach (var nested in EnumerateCandidateTypes(constraint))
            {
                yield return nested;
            }
        }
    }

    private readonly struct QuantitySource(ITypeSymbol type, bool isBaseValue)
    {
        public ITypeSymbol Type { get; } = type;

        public bool IsBaseValue { get; } = isBaseValue;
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