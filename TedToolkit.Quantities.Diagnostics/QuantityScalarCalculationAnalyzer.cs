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
    /// Diagnostic identifier for raw scalar calculations on values extracted from quantities.
    /// </summary>
    public const string DiagnosticId = "TTQ0001";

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
            var symbols = WellKnownSymbols.TryCreate(startContext.Compilation);
            if (symbols is null)
            {
                return;
            }

            startContext.RegisterOperationBlockAction(blockContext => AnalyzeBlock(blockContext, symbols));
        });
    }
}