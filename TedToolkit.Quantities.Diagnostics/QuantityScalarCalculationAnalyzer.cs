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

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        "Keep calculations in quantity types",
        "Do not use the raw numeric value of {0} in {1}; use TedToolkit.Quantities operations instead",
        "TedToolkit.Quantities",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Extracting a raw numeric value from a quantity and passing it to arithmetic or System.Math operations discards dimensional safety.",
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

            startContext.RegisterOperationBlockAction(blockContext => AnalyzeBlock(blockContext, quantityInterface));
        });
    }

    private static void AnalyzeBlock(OperationBlockAnalysisContext context, INamedTypeSymbol quantityInterface)
    {
        foreach (var block in context.OperationBlocks)
        {
            var operations = DescendantsAndSelf(block).ToArray();
            var scalarLocals = ResolveScalarLocals(operations, quantityInterface);

            foreach (var operation in operations)
            {
                if (!TryGetCalculationName(operation, out var calculationName))
                {
                    continue;
                }

                var source = FindSource(operation, scalarLocals, quantityInterface);
                if (source is null || HasEnclosingCalculation(operation, scalarLocals, quantityInterface))
                {
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(Rule, operation.Syntax.GetLocation(), source.Name, calculationName));
            }
        }
    }

    private static Dictionary<ILocalSymbol, INamedTypeSymbol> ResolveScalarLocals(
        IOperation[] operations,
        INamedTypeSymbol quantityInterface)
    {
        var unstableLocals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        foreach (var operation in operations)
        {
            var local = GetWrittenLocal(operation);
            if (local is not null)
            {
                unstableLocals.Add(local);
            }
        }

        var declarations = operations.OfType<IVariableDeclaratorOperation>()
            .Where(static declaration => declaration.Initializer is not null)
            .ToArray();
        var scalarLocals = new Dictionary<ILocalSymbol, INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var declaration in declarations)
            {
                if (unstableLocals.Contains(declaration.Symbol) || scalarLocals.ContainsKey(declaration.Symbol))
                {
                    continue;
                }

                var source = FindInitializerSource(declaration.Initializer!.Value, scalarLocals, quantityInterface);
                if (source is not null)
                {
                    scalarLocals.Add(declaration.Symbol, source);
                    changed = true;
                }
            }
        }

        return scalarLocals;
    }

    private static ILocalSymbol? GetWrittenLocal(IOperation operation)
    {
        return operation switch
        {
            ISimpleAssignmentOperation assignment when assignment.Target is ILocalReferenceOperation local => local.Local,
            ICompoundAssignmentOperation assignment when assignment.Target is ILocalReferenceOperation local => local.Local,
            IIncrementOrDecrementOperation increment when increment.Target is ILocalReferenceOperation local => local.Local,
            IArgumentOperation argument when argument.Parameter?.RefKind is RefKind.Ref or RefKind.Out
                && argument.Value is ILocalReferenceOperation local => local.Local,
            _ => null,
        };
    }

    private static bool HasEnclosingCalculation(
        IOperation operation,
        Dictionary<ILocalSymbol, INamedTypeSymbol> scalarLocals,
        INamedTypeSymbol quantityInterface)
    {
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
        {
            if (TryGetCalculationName(parent, out _) && FindSource(parent, scalarLocals, quantityInterface) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetCalculationName(IOperation operation, out string? name)
    {
        if (operation is IInvocationOperation invocation
            && invocation.TargetMethod.ContainingType.ToDisplayString() is "System.Math" or "System.MathF")
        {
            name = invocation.TargetMethod.ContainingType.ToDisplayString();
            return true;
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

        name = null;
        return false;
    }

    private static INamedTypeSymbol? FindSource(
        IOperation operation,
        Dictionary<ILocalSymbol, INamedTypeSymbol> scalarLocals,
        INamedTypeSymbol quantityInterface)
    {
        var source = FindDirectSource(operation, quantityInterface);
        if (source is not null)
        {
            return source;
        }

        if (operation is ILocalReferenceOperation local && scalarLocals.TryGetValue(local.Local, out source))
        {
            return source;
        }

        foreach (var child in operation.ChildOperations)
        {
            source = FindSource(child, scalarLocals, quantityInterface);
            if (source is not null)
            {
                return source;
            }
        }

        return null;
    }

    private static INamedTypeSymbol? FindInitializerSource(
        IOperation operation,
        Dictionary<ILocalSymbol, INamedTypeSymbol> scalarLocals,
        INamedTypeSymbol quantityInterface)
    {
        return operation switch
        {
            IConversionOperation conversion => FindDirectSource(conversion, quantityInterface)
                ?? FindInitializerSource(conversion.Operand, scalarLocals, quantityInterface),
            IParenthesizedOperation parenthesized => FindInitializerSource(parenthesized.Operand, scalarLocals, quantityInterface),
            ILocalReferenceOperation local when scalarLocals.TryGetValue(local.Local, out var source) => source,
            _ => FindDirectSource(operation, quantityInterface),
        };
    }

    private static INamedTypeSymbol? FindDirectSource(IOperation operation, INamedTypeSymbol quantityInterface)
    {
        return operation switch
        {
            IPropertyReferenceOperation property when IsNumeric(property.Type) =>
                GetQuantityType(property.Instance?.Type, quantityInterface),
            IInvocationOperation invocation when invocation.TargetMethod.Name == "As" && IsNumeric(invocation.Type) =>
                GetQuantityType(invocation.Instance?.Type, quantityInterface),
            IConversionOperation conversion when IsNumeric(conversion.Type) =>
                GetQuantityType(conversion.Operand.Type, quantityInterface),
            _ => null,
        };
    }

    private static INamedTypeSymbol? GetQuantityType(ITypeSymbol? type, INamedTypeSymbol quantityInterface)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            return null;
        }

        return SymbolEqualityComparer.Default.Equals(namedType, quantityInterface)
            || namedType.AllInterfaces.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate, quantityInterface))
                ? namedType
                : null;
    }

    private static bool IsNumeric(ITypeSymbol? type)
    {
        return type?.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or
            SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or
            SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;
    }

    private static IEnumerable<IOperation> DescendantsAndSelf(IOperation operation)
    {
        yield return operation;
        foreach (var child in operation.ChildOperations)
        {
            foreach (var descendant in DescendantsAndSelf(child))
            {
                yield return descendant;
            }
        }
    }
}