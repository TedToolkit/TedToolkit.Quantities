// -----------------------------------------------------------------------
// <copyright file="QuantityImplicitFromValueTypeAttribute.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics;

namespace TedToolkit.Quantities;

/// <summary>
/// Implicit convert from the value type.
/// </summary>
[AttributeUsage(AttributeTargets.Struct)]
[Conditional("CODE_ANALYSIS")]
public sealed class QuantityImplicitFromValueTypeAttribute : Attribute;