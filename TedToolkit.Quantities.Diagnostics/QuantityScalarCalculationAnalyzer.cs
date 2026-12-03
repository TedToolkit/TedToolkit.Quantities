// -----------------------------------------------------------------------
// <copyright file="QuantityScalarCalculationAnalyzer.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace TedToolkit.Quantities.Diagnostics;

/// <summary>
/// Reports raw numeric calculations performed on values extracted from <c>TedToolkit.Quantities.IQuantity</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed partial class QuantityScalarCalculationAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// Diagnostic identifier for raw scalar calculations on values extracted from quantities
    /// when the quantity type provides an alternative operation.
    /// </summary>
    public const string DiagnosticId = "TTQ0001";

    /// <summary>
    /// Diagnostic identifier for raw scalar calculations on values extracted from quantities
    /// when the quantity type does not provide a direct alternative operation.
    /// </summary>
    public const string UncoveredCalculationDiagnosticId = "TTQ0002";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        "Keep calculations in quantity types",
        "Do not use the raw numeric value of {0} in {1}; use TedToolkit.Quantities operations instead of raw scalar calculations",
        "TedToolkit.Quantities",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Extracting a raw numeric value from a quantity and passing it to raw arithmetic or math methods that have quantity-type alternatives discards dimensional safety. Prefer TedToolkit.Quantities operations, or suppress TTQ0001 at intentional dimensional boundaries.",
        helpLinkUri: "https://github.com/TedToolkit/TedToolkit.Quantities#diagnostics");

    private static readonly DiagnosticDescriptor UncoveredRule = new(
        UncoveredCalculationDiagnosticId,
        "Review raw scalar calculation without a quantity-type alternative",
        "Raw numeric value of {0} is used in {1}, which has no direct TedToolkit.Quantities alternative; verify dimensional safety at this boundary",
        "TedToolkit.Quantities",
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Extracting a raw numeric value from a quantity for a math operation that has no direct quantity-type alternative bypasses dimensional safety. Verify unit consistency at this boundary, or configure TTQ0002 severity in .editorconfig.",
        helpLinkUri: "https://github.com/TedToolkit/TedToolkit.Quantities#diagnostics");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
    {
        get
        {
            return ImmutableArray.Create(Rule, UncoveredRule);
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
            var symbols = WellKnownSymbols.TryCreate(startContext.Compilation);
            if (symbols is null)
            {
                return;
            }

            startContext.RegisterOperationBlockAction(blockContext => AnalyzeBlock(blockContext, symbols));
        });
    }
}