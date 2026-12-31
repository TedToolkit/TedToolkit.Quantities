// -----------------------------------------------------------------------
// <copyright file="FactorUnit.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

namespace TedToolkit.Quantities.Data;

/// <summary>
/// Factor Unit.
/// </summary>
/// <param name="Exponent">exponent.</param>
/// <param name="Dimension">dimension.</param>
public readonly record struct FactorUnit(double Exponent, string Dimension);