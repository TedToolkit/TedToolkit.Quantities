// -----------------------------------------------------------------------
// <copyright file="QuantityScalarCalculationAnalyzerTests.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Collections.Immutable;
using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace TedToolkit.Quantities.Diagnostics.Tests;

internal sealed class QuantityScalarCalculationAnalyzerTests
{
    [Test]
    [Arguments("double M(Length length) => Math.Abs(length.Millimetre);")]
    [Arguments("double M(Length a, Length b) => Math.Min(a.Metre, b.Metre);")]
    [Arguments("double M(Length a, Length b) => Math.Max(a.Metre, b.Metre);")]
    [Arguments("double M(Length length) => Math.Clamp(length.Metre, 0, 10);")]
    [Arguments("double M(Length length) => Math.Floor(length.Value);")]
    [Arguments("double M(Length length) => Math.Ceiling(length.Value);")]
    [Arguments("double M(Length length) => Math.Round(length.Value);")]
    [Arguments("double M(Length length) => Math.Round((double)length);")]
    [Arguments("int M(Length length) => Math.Sign(length.Metre);")]
    [Arguments("double M(Length length) => length.Metre + 1;")]
    [Arguments("double M(Length length) => -length.Metre;")]
    [Arguments("double M(Length length) => length.As(LengthUnit.Millimetre) * 2;")]
    [Arguments("double M(Length length) { var raw = length.Metre; return Math.Abs(raw); }")]
    [Arguments("double M(Length length) { var raw = length.Metre; var alias = raw; return Math.Abs(alias); }")]
    [Arguments("double M(Length length) { var raw = length.Metre; return raw + 1; }")]
    [Arguments("float M(Length length) => MathF.Abs((float)length.Metre);")]
    [Arguments("double M(Length length) => Math.Abs(length.Value);")]
    [Arguments("double M(Length length) => Math.Abs(length.Metre + 1);")]
    [Arguments("double M(Length length) { Func<double> calculate = () => Math.Abs(length.Metre); return calculate(); }")]
    [Arguments("double M(Length length) => Math.Abs((double)length);")]
    [Arguments("double M(Length length) => (double)length + 1;")]
    [Arguments("double M(Length length) { var raw = (double)length; return raw + 1; }")]
    [Arguments("double M(Length length) { double total = 0; total += length.Metre; return total; }")]
    [Arguments("double M(Length length) { var raw = length.Metre; raw += 1; return raw; }")]
    [Arguments("double M(Length length) { var raw = length.Metre; raw++; return raw; }")]
    [Arguments("double M(Length length) { double raw; raw = length.Metre; return raw + 1; }")]
    [Arguments("double M(Length length) => double.Abs(length.Metre);")]
    [Arguments("double M(Length? length) => (length?.Metre + 1) ?? 0;")]
    [Arguments("TValue M<T, TValue>(T quantity) where T : struct, IQuantityValue<TValue> where TValue : struct, INumber<TValue>, IConvertible => quantity.Value + TValue.One;")]
    [Arguments("Half M(Length length) => (Half)length.Metre + Half.One;")]
    [Arguments("Int128 M(Length length) => (Int128)length.Metre + Int128.One;")]
    [Arguments("nint M(Length length) => (nint)length.Metre + 1;")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; if (flag) { raw = length.Metre; } return raw + 1; }")]
    [Arguments("double M(Length length, int mode) { var raw = length.Metre; switch (mode) { case 0: raw = 5; return raw; case 1: return raw + 1; default: return 0; } }")]
    [Arguments("double M(Length length) { var raw = length.Metre; try { raw = 5; throw new InvalidOperationException(); } catch { return raw + 1; } }")]
    [Arguments("double M(Length length) { double raw = 0; try { raw = length.Metre; Throw(); raw = 5; } catch { return raw + 1; } return 0; static void Throw() => throw new InvalidOperationException(); }")]
    [Arguments("double M(Length length) { double raw = 0; double total = 0; for (var i = 0; i < 2; i++) { total += raw; raw = length.Metre; } return total; }")]
    [Arguments("double M(Length length) { double a = 0, b = 0, total = 0; for (var i = 0; i < 3; i++) { total += a; a = b; b = length.Metre; } return total; }")]
    [Arguments("double M(Length length) => Math.Abs(CountItems(() => length.Metre + 1)); static double CountItems(Func<double> f) => f();")]
    [Arguments("double M(Length length, int mode) => (mode switch { 0 => length.Metre, _ => 0.0 }) + 1;")]
    [Arguments("double M(Length length, int mode) { var raw = mode switch { 0 => length.Metre, _ => 0.0 }; return raw + 1; }")]
    [Arguments("double M(Length length) { double raw = 0; return (raw = length.Metre) + 1; }")]
    [Arguments("double M(Length length) { var (raw, _) = (length.Metre, 1.0); return raw + 1; }")]
    [Arguments("double M(Length length) => length.Metre is var raw ? raw + 1 : 0;")]
    [Arguments("double M(Length length) => length.Metre is > 0 and var raw ? raw + 1 : 0;")]
    [Arguments("double M(Length length) => length is { Metre: var raw } ? raw + 1 : 0;")]
    [Arguments("double M(Length length) => length.Metre switch { var raw => raw + 1 };")]
    [Arguments("double M(Length length) => length switch { { Metre: var raw } => raw + 1 };")]
    [Arguments("double M(Length length) { switch (length.Metre) { case var raw: return raw + 1; } }")]
    [Arguments("double M(Length length) { switch (length) { case { Metre: var raw }: return raw + 1; } }")]
    [Arguments("double M(Length length, int mode) { double raw = 0; switch (mode) { case 0: raw = length.Metre; goto case 1; case 1: return raw + 1; default: return 0; } }")]
    [Arguments("double M(Length length, int mode, bool flag) { double raw = 0; switch (mode) { case 0: raw = length.Metre; if (flag) break; return 0; } return raw + 1; }")]
    [Arguments("double M(Length length, int mode, bool flag) { double raw = 0; switch (mode) { case 0: raw = length.Metre; if (flag) break; raw = 5; return 0; } return raw + 1; }")]
    [Arguments("double M(Length length) { double total = 0; for (double raw = 5; raw < 10; raw = length.Metre) { total += raw; } return total; }")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; for (var i = 0; i < 2; i++) { raw = length.Metre; if (flag) break; raw = 5; } return raw + 1; }")]
    [Arguments("double M(Length length) => (length switch { { Metre: var raw } => raw }) + 1;")]
    [Arguments("double M(Length length) => (length.Metre switch { var raw => raw }) + 1;")]
    [Arguments("double M(Length length) => (length is { Metre: var raw } ? raw : 0.0) + 1;")]
    [Arguments("double M(Length length, bool flag) => (flag && length is { Metre: var raw } ? raw : 0.0) + 1;")]
    [Arguments("double M(Length length, string? text) { var raw = length.Metre; switch (text) { case string _: raw = 5; break; } return raw + 1; }")]
    [Arguments("double M(Length length, int? mode) { var raw = length.Metre; switch (mode) { case int _: raw = 5; break; } return raw + 1; }")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; double total = 0; for (var i = 0; i < 2; i++) { total += raw; raw = length.Metre; if (flag) continue; raw = 5; } return total; }")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; double total = 0; for (var i = 0; i < 2; i++) { total += raw; if (flag) { raw = length.Metre; continue; } } return total; }")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; double total = 0; var i = 0; while (i++ < 2) { total += raw; raw = length.Metre; if (flag) continue; raw = 5; } return total; }")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; double total = 0; var i = 0; do { total += raw; raw = length.Metre; if (flag) continue; raw = 5; } while (++i < 2); return total; }")]
    [Arguments("double M(Length? length) { double? mm = length?.Millimetre; return mm.Value + 1; }")]
    [Arguments("double M(Length? length) { double? mm = length?.Millimetre; return mm.GetValueOrDefault() + 1; }")]
    [Arguments("double M(Length length, bool flag) { var raw = length.Metre; if (flag && (raw = 5) > 0) { } return raw + 1; }")]
    [Arguments("double M(Length length, bool flag) { var raw = length.Metre; if (flag || (raw = 5) > 0) { } return raw + 1; }")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; if (flag) { raw = length.Metre; goto After; } return 0; After: return raw + 1; }")]
    [Arguments("double M(Length length) { double raw = 0; double total = 0; var i = 0; Start: total += raw; raw = length.Metre; if (++i < 2) goto Start; return total; }")]
    [Arguments("double M(Length? length) { double? raw = null; raw ??= length?.Millimetre; return raw.Value + 1; }")]
    [Arguments("double M(Length? length) { double? raw = null; return (raw ??= length?.Millimetre).Value + 1; }")]
    [Arguments("double M(Length? length) { double? raw = length?.Millimetre; raw ??= 5.0; return raw.Value + 1; }")]
    [Arguments("double M(Length length, double raw) { raw = length.Metre; return raw + 1; }")]
    [Arguments("double M(Length length, double raw) { (raw, _) = (length.Metre, 1.0); return raw + 1; }")]
    [Arguments("double M(Length length) { double raw = 0; double Calc() => raw + 1; raw = length.Metre; return Calc(); }")]
    [Arguments("double M(Length length) { double raw = 0; Func<double> f = () => raw + 1; raw = length.Metre; return f(); }")]
    [Arguments("double M(Length length, bool flag) { var raw = length.Metre; while (true) { try { if (flag) break; } finally { if (flag) { } } } return raw + 1; }")]
    [Arguments("double M<T>(T quantity, Length length) where T : struct, IQuantityValue<double> => Math.Max(quantity.Value, length.Metre);")]
    [Arguments("double M(Length length) { double raw = 0; double Calc() => raw + 1; Func<double> f = Calc; raw = length.Metre; return f(); }")]
    [Arguments("double M(Length length) { var raw = length.Metre; double Calc() => raw + 1; Func<double> f = () => Calc(); return f(); }")]
    [Arguments("double M(Length length) { double raw = 0; Func<double>? f = null; try { f = () => raw + 1; throw new InvalidOperationException(); } catch { raw = length.Metre; } return f(); }")]
    [Arguments("double M(Length length) { double raw = 0; Func<double>? f = null; try { } finally { f = () => raw + 1; } raw = length.Metre; return f(); }")]
    [Arguments("double M(Length length) { double raw = 0; try { } finally { raw = length.Metre; } return raw + 1; }")]
    [Arguments("double M<T>(T quantity, Length length, bool flag) where T : struct, IQuantityValue<double> { double raw = flag ? quantity.Value : length.Metre; return Math.Abs(raw); }")]
    [Arguments("double M(Length length) { double raw = 0; try { raw = length.Metre; Throw(); raw = 5; } finally { _ = raw + 1; } return 0; static void Throw() => throw new InvalidOperationException(); }")]
    [Arguments("double M(Length length) { double raw = 0; double Inner() => raw + 1; double Outer() { raw = length.Metre; return Inner(); } return Outer(); }")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; Func<double> f = () => raw + 1; if (flag) { raw = length.Metre; var y = f(); raw = 5; return y; } return 0; }")]
    [Arguments("double M(Length length) => Math.Round(length.Millimetre, 2) + 1;")]
    [Arguments("double M(Length length, bool flag) { double raw = 0, other = 0; (flag ? ref raw : ref other) = length.Metre; return raw + 1; }")]
    [Arguments("double M(Length length, bool flag) { double raw = 0, other = 0; (flag ? ref raw : ref other) = length.Metre; return other + 1; }")]
    [Arguments("double M(Length length, bool flag) { var raw = length.Metre; double other = 0; (flag ? ref raw : ref other) = 5; return raw + 1; }")]
    [Arguments("double M(Length length) => (length.Metre, 1.0) is (var raw, _) ? raw + 1 : 0;")]
    [Arguments("double M(Length length) => (length.Metre, 1.0) switch { (var raw, _) => raw + 1 };")]
    [Arguments("int M(Length length) { var s = Math.Sign(length.Metre); return s + 1; }")]
    [Arguments("int M(Length length) { var s = double.Sign(length.Metre); return s + 1; }")]
    [Arguments("double M(Length length) { double raw = 0; return Touch(raw = length.Metre) + raw; static double Touch(double _) => 0; }")]
    [Arguments("double M(Length length) { var raw = length.Metre; Inspect(ref raw); return raw + 1; static void Inspect(ref double value) { } }")]
    [Arguments("double M(Length? length) { double? mm = length?.Millimetre; return mm is { } raw ? raw + 1 : 0; }")]
    [Arguments("double M(Length length) { double raw = 5; Func<double> f = () => raw + 1; raw = length.Metre; return Run(f); static double Run(Func<double> cb) => cb(); }")]
    [Arguments("double M(Length length, bool flag) { var (a, _) = flag ? (length.Metre, 1.0) : (2.0, 3.0); return a + 1; }")]
    [Arguments("double M(Length length) { var a = length.Metre; var b = 0.0; (a, b) = (b, a); return b + 1; }")]
    [Arguments("double M(Length length) { double raw = 0; Func<double> f = () => raw + 1; double Outer() { raw = length.Metre; return f(); } return Outer(); }")]
    [Arguments("double M(Length length) { double raw = 5; Func<double>? f = () => raw + 1; raw = length.Metre; return f?.Invoke() ?? 0; }")]
    public async Task Should_report_warning_when_quantity_scalar_is_calculated(string member)
    {
        var source = "using System; using System.Numerics; using TedToolkit.Quantities; class Sample { " + member + " }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId
                && d.Severity == DiagnosticSeverity.Warning)).IsEqualTo(1);
    }

    [Test]
    [Arguments("double M(Area area) => Math.Sqrt(area.SquareMetre);")]
    [Arguments("double M(PlaneAngle angle) => Math.Sin(angle.Radian);")]
    [Arguments("double M(PlaneAngle angle) => Math.Cos(angle.Radian);")]
    [Arguments("double M(Length length) => Math.Floor(length.Millimetre);")]
    [Arguments("double M(Length length) => Math.Ceiling(length.Millimetre);")]
    [Arguments("double M(Length length) => Math.Round(length.Millimetre);")]
    [Arguments("double M(Length length) => Math.Round(length.Metre);")]
    [Arguments("double M(Length length) => Math.Round(length.Millimetre, 2);")]
    [Arguments("float M(Length length) => float.Sqrt((float)length.Metre);")]
    [Arguments("double M<T>(T quantity) where T : struct, IQuantityValue<double> => Math.Abs(quantity.Value);")]
    [Arguments("TValue M<T, TValue>(T quantity) where T : struct, IQuantityValue<TValue> where TValue : struct, INumber<TValue>, IConvertible => TValue.Abs(quantity.Value);")]
    [Arguments("double M(PlaneAngle angle) => Math.Abs(Math.Sin(angle.Radian));")]
    [Arguments("double M(PlaneAngle angle) => 2 * Math.Sin(angle.Radian);")]
    [Arguments("double M(PlaneAngle angle) => 1.0 - Math.Cos(angle.Radian);")]
    [Arguments("double M(Area area) => Math.Abs(Math.Sqrt(area.SquareMetre));")]
    [Arguments("TValue M<T, TValue>(T quantity) where T : struct, IQuantityValue<TValue> where TValue : struct, IFloatingPointIeee754<TValue>, IConvertible => TValue.Sqrt(quantity.Value);")]
    [Arguments("TValue M<T, TValue>(T quantity) where T : struct, IQuantityValue<TValue> where TValue : struct, IFloatingPointIeee754<TValue>, IConvertible => TValue.Sin(quantity.Value);")]
    [Arguments("TValue M<T, TValue>(T quantity) where T : struct, IQuantityValue<TValue> where TValue : struct, IFloatingPointIeee754<TValue>, IConvertible => TValue.Pow(quantity.Value, TValue.One);")]
    [Arguments("double M(Length length) => Math.CopySign(1.0, length.Metre) * 2;")]
    [Arguments("double M(Length length) => double.CopySign(1.0, length.Metre) + 1;")]
    [Arguments("double M(Length length) { var s = Math.CopySign(1.0, length.Metre); return s + 1; }")]
    [Arguments("double M(Length length) => double.Lerp(0.0, 1.0, length.Metre) + 1;")]
    public async Task Should_report_info_when_quantity_has_no_direct_alternative(string member)
    {
        var source = "using System; using System.Numerics; using TedToolkit.Quantities; class Sample { " + member + " }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.UncoveredCalculationDiagnosticId
                && d.Severity == DiagnosticSeverity.Info)).IsEqualTo(1);
        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId)).IsEqualTo(0);
    }

    [Test]
    public async Task Should_still_report_inner_warning_inside_outer_info_calculation()
    {
        const string source = "using System; using TedToolkit.Quantities; class Sample { double M(Length length) => Math.Sqrt(length.Metre + 1); }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.UncoveredCalculationDiagnosticId
                && d.Severity == DiagnosticSeverity.Info)).IsEqualTo(1);
        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId
                && d.Severity == DiagnosticSeverity.Warning)).IsEqualTo(1);
    }

    [Test]
    [Arguments("double M(Length length) { double total = 0; total += length.Metre; return Math.Sqrt(total); }")]
    [Arguments("double M(Length length) { double total = 0; total = total + length.Metre; return Math.Sqrt(total); }")]
    [Arguments("double M(Length length) { var mm = Math.Round(length.Millimetre, 2); return mm + 1; }")]
    [Arguments("double M(Length length) { var mm = Math.Floor(length.Millimetre); return mm + 1; }")]
    [Arguments("double M(Area area, Length length) => Math.Sqrt(area.SquareMetre) + length.Metre;")]
    [Arguments("double M(PlaneAngle angle, Length length) => Math.Abs(length.Metre) + Math.Sin(angle.Radian);")]
    [Arguments("double M(Length a) { var x = a.Metre; x *= 2; return Math.Sqrt(x); }")]
    [Arguments("double M(Area area, Length length) => Math.Abs(Math.Sqrt(area.SquareMetre) + length.Metre);")]
    [Arguments("double M(Area area, Length length) => (Math.Sqrt(area.SquareMetre) + length.Metre) + 1;")]
    [Arguments("double M(Length length) { var x = Math.CopySign(length.Metre, -1.0); return x + 1; }")]
    [Arguments("double M(Length length) { var x = double.Lerp(length.Metre, 0.0, 0.5); return x + 1; }")]
    public async Task Should_propagate_taint_through_arithmetic_assignment(string member)
    {
        var source = "using System; using TedToolkit.Quantities; class Sample { " + member + " }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId
                && d.Severity == DiagnosticSeverity.Warning)).IsEqualTo(1);
        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.UncoveredCalculationDiagnosticId
                && d.Severity == DiagnosticSeverity.Info)).IsEqualTo(1);
    }

    [Test]
    public async Task Should_check_parameter_types_when_matching_quantity_alternative()
    {
        const string source = """
            using System;
            using TedToolkit.Quantities;

            readonly struct CustomLength : IQuantityValue<double>
            {
                public double Value => 1;
                public double Metre => 1;
                public CustomLength Round(MidpointRounding mode = MidpointRounding.ToEven) => this;
                public string ToString(string? format, IFormatProvider? formatProvider) => string.Empty;
                public int CompareTo(object? obj) => 0;
            }

            class Sample
            {
                double Digits(CustomLength length) => Math.Round(length.Value, 2);
                double Mode(CustomLength length) => Math.Round(length.Value, MidpointRounding.AwayFromZero);
            }
            """;

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.UncoveredCalculationDiagnosticId
                && d.Severity == DiagnosticSeverity.Info)).IsEqualTo(1);
        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId
                && d.Severity == DiagnosticSeverity.Warning)).IsEqualTo(1);
    }

    [Test]
    [Arguments("double M(Length length) => Math.Abs(length.Millimetre);", "Math.Abs(length.Millimetre)")]
    [Arguments("double M(Length length) => length.Metre + 1;", "length.Metre + 1")]
    [Arguments("double M(Length length) { var raw = length.Metre; return raw + 1; }", "raw + 1")]
    [Arguments("double M(Length? length) { double? mm = length?.Millimetre; return mm.Value + 1; }", "mm.Value + 1")]
    [Arguments("int M(Length length) => Math.Sign(length.Metre) * 2;", "Math.Sign(length.Metre)")]
    [Arguments("double M(Length a, Length b) => Math.Abs(a.Metre / b.Metre);", "a.Metre / b.Metre")]
    [Arguments("double M(Length a, Length b) => Math.Round(a.Value / b.Value);", "a.Value / b.Value")]
    [Arguments("double M(Length a) => Math.Abs(a.Metre * 2);", "Math.Abs(a.Metre * 2)")]
    [Arguments("double M(Length a) => Math.Abs(a.Metre / 2);", "Math.Abs(a.Metre / 2)")]
    public async Task Should_report_diagnostic_on_calculation_span(string member, string expectedSpanText)
    {
        var source = "using System; using System.Numerics; using TedToolkit.Quantities; class Sample { " + member + " }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        var diagnostic = diagnostics.Single(d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId);
        var reportedText = source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
        await Assert.That(reportedText).IsEqualTo(expectedSpanText);
    }

    [Test]
    [Arguments("double M(Length a, Length b) { var ratio = a.Metre / b.Metre; return Math.Sin(ratio); }")]
    [Arguments("double M(Length a, Length b) { var prod = a.Metre * b.Metre; return Math.Sin(prod); }")]
    [Arguments("double M(Length a) { var inv = 1.0 / a.Metre; return Math.Sin(inv); }")]
    [Arguments("double M(Length a, Length b) { var x = a.Metre; x /= b.Metre; return Math.Sin(x); }")]
    public async Task Should_not_propagate_dimension_through_dimension_changing_arithmetic(string member)
    {
        var source = "using System; using TedToolkit.Quantities; class Sample { " + member + " }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId
                && d.Severity == DiagnosticSeverity.Warning)).IsEqualTo(1);
        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.UncoveredCalculationDiagnosticId)).IsEqualTo(0);
    }

    [Test]
    public async Task Should_require_base_unit_for_truncate_alternative()
    {
        const string source = """
            using System;
            using TedToolkit.Quantities;

            readonly struct CustomLength : IQuantityValue<double>
            {
                public double Value => 1;
                public double Millimetre => 1000;
                public CustomLength Truncate() => this;
                public string ToString(string? format, IFormatProvider? formatProvider) => string.Empty;
                public int CompareTo(object? obj) => 0;
            }

            class Sample
            {
                double Base(CustomLength length) => Math.Truncate(length.Value);
                double NonBase(CustomLength length) => Math.Truncate(length.Millimetre);
            }
            """;

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId
                && d.Severity == DiagnosticSeverity.Warning)).IsEqualTo(1);
        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.UncoveredCalculationDiagnosticId
                && d.Severity == DiagnosticSeverity.Info)).IsEqualTo(1);
    }

    [Test]
    public async Task Should_recommend_quantity_operations_in_diagnostic_message()
    {
        const string source = "using System; using TedToolkit.Quantities; class Sample { double M(Length length) => Math.Abs(length.Metre); }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        var diagnostic = diagnostics.Single(d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains("Length");
        await Assert.That(message).Contains("System.Math");
        await Assert.That(message).Contains("TedToolkit.Quantities");
    }

    [Test]
    [Arguments("double M(Area area) => Math.Sqrt(area.SquareMetre);", "Math.Sqrt(area.SquareMetre)")]
    [Arguments("double M(Length length) => Math.Round(length.Millimetre, 2);", "Math.Round(length.Millimetre, 2)")]
    [Arguments("double M(Length length) => Math.CopySign(1.0, length.Metre) * 2;", "Math.CopySign(1.0, length.Metre)")]
    public async Task Should_report_uncovered_diagnostic_on_calculation_span(string member, string expectedSpanText)
    {
        var source = "using System; using TedToolkit.Quantities; class Sample { " + member + " }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        var diagnostic = diagnostics.Single(d => d.Id == QuantityScalarCalculationAnalyzer.UncoveredCalculationDiagnosticId);
        var reportedText = source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
        await Assert.That(reportedText).IsEqualTo(expectedSpanText);
    }

    [Test]
    public async Task Should_explain_uncovered_calculation_in_diagnostic_message()
    {
        const string source = "using System; using TedToolkit.Quantities; class Sample { double M(Area area) => Math.Sqrt(area.SquareMetre); }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        var diagnostic = diagnostics.Single(d => d.Id == QuantityScalarCalculationAnalyzer.UncoveredCalculationDiagnosticId);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains("Area");
        await Assert.That(message).Contains("System.Math");
        await Assert.That(message).Contains("TedToolkit.Quantities");
    }

    [Test]
    public async Task Should_preserve_independent_inner_calculation_diagnostic_inside_outer_calculation()
    {
        const string source = "using System; using TedToolkit.Quantities; class Sample { double M(Length a, Length b) { double x = 0; return Math.Abs(Touch(x = a.Metre + 1) + b.Metre); static double Touch(double v) => v; } }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics.Count(
            d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId
                && d.Severity == DiagnosticSeverity.Warning)).IsEqualTo(2);
    }

    [Test]
    public async Task Should_report_inner_lambda_calculation_rather_than_unrelated_outer_math_call()
    {
        const string source = "using System; using TedToolkit.Quantities; class Sample { double M(Length length) => Math.Abs(CountItems(() => length.Metre + 1)); static double CountItems(Func<double> f) => f(); }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        var diagnostic = diagnostics.Single(d => d.Id == QuantityScalarCalculationAnalyzer.DiagnosticId);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains("an arithmetic operation");
        await Assert.That(message).DoesNotContain("System.Math");
    }

    [Test]
    [Arguments("double M(int count) => Math.Abs(count);")]
    [Arguments("double M(Length length) => length.Millimetre;")]
    [Arguments("double M(Length length) => (double)length;")]
    [Arguments("double M(Length length) => length.As(LengthUnit.Millimetre);")]
    [Arguments("double M(Length length) => Math.PI;")]
    [Arguments("Length M() => Length.FromMetre(Math.PI);")]
    [Arguments("Length M(Length a, Length b) => a + b;")]
    [Arguments("Length M(Length a) => a * 2;")]
    [Arguments("double M(Length a, Length b) => a / b;")]
    [Arguments("string M(Length length) => length.Metre + \"m\";")]
    [Arguments("void M(Length length, Dto dto) => dto.Millimetre = length.Millimetre; class Dto { public double Millimetre { get; set; } }")]
    [Arguments("double M(Length length) { var raw = length.Metre; raw = 5; return Math.Abs(raw); }")]
    [Arguments("int M(Length length) => -length.Sign;")]
    [Arguments("int M(Length length) => length.Sign * 2;")]
    [Arguments("int M(Length length) => Math.Abs(length.Sign);")]
    [Arguments("int M(Length length) => GetBucketIndex(length.Millimetre) + 1; static int GetBucketIndex(double mm) => (int)mm;")]
    [Arguments("double M(Length length) => (length.Metre > 0 ? 1.0 : 2.0) + 3.0;")]
    [Arguments("int M(Length length) => length.Metre.ToString().Length + 1;")]
    [Arguments("double M(Length length, Length other) => (Length.FromMetre(length.Metre) / other) + 1;")]
    [Arguments("bool M(Length length) => double.IsNaN(length.Metre);")]
    [Arguments("double M(Length length, bool flag) { double raw = 0; if (flag) { raw = length.Metre; return raw; } return raw + 1; }")]
    [Arguments("double M(Length length, int mode) { var raw = length.Metre; switch (mode) { case 0: raw = 5; break; default: raw = 6; break; } return raw + 1; }")]
    [Arguments("double M(Length length, int mode) { var raw = length.Metre; switch (mode) { case 0: raw = 5; break; case var _: raw = 6; break; } return raw + 1; }")]
    [Arguments("double M(Length length, int mode) { var raw = length.Metre; switch (mode) { case 0: raw = 5; break; case int _: raw = 6; break; } return raw + 1; }")]
    [Arguments("double M(Length length) { var (_, other) = (length.Metre, 2.0); return other + 1; }")]
    [Arguments("int M(Length length) { var raw = (int)length.Metre; _ = Math.DivRem(10, 3, out raw); return raw + 1; }")]
    [Arguments("double M(Length length) { double raw = 0; double total = 0; for (var i = 0; i < 2; i++) { total += raw; raw = length.Metre; raw = 5; } return total; }")]
    [Arguments("int M(Length length) => length is { Sign: var sign } ? -sign : 0;")]
    [Arguments("double M(Length length, int mode, bool flag) { double raw = 0; switch (mode) { case 0: raw = length.Metre; if (flag) { raw = 5; break; } return 0; } return raw + 1; }")]
    [Arguments("double M(Length length, int mode, bool flag) { double raw = 0; if (flag) { raw = length.Metre; switch (mode) { case 0: return 1; default: return 2; } } return raw + 1; }")]
    [Arguments("double M(Length length, bool flag) { var raw = length.Metre; if (flag && (raw = 5) > 0) { return raw + 1; } return 0; }")]
    [Arguments("double M(Length length, bool flag) { var raw = length.Metre; if (!flag || (raw = 5) > 0) { } else { return raw + 1; } return 0; }")]
    [Arguments("double M(Length length) { var raw = length.Metre; raw = 5; Func<double> f = () => raw + 1; return f(); }")]
    [Arguments("double M(Length length, bool flag) { var raw = length.Metre; if (flag) { raw = 5; goto After; } return 0; After: return raw + 1; }")]
    [Arguments("double M(Length length) { double raw = 0; double total = 0; for (var i = 0; i < 2; i++) { total += raw; raw = length.Metre; break; } return total; }")]
    [Arguments("double M(Length length) { double raw = 0; double Calc() => raw + 1; var result = Calc(); raw = length.Metre; return result; }")]
    [Arguments("double M(Length length, bool flag) { double raw = 5; if (flag) { Func<double> f = () => raw + 1; return f(); } else { raw = length.Metre; return raw; } }")]
    [Arguments("double M(Length length) { double raw = 0; try { raw = length.Metre; raw = 5; } finally { } return raw + 1; }")]
    [Arguments("double M(Length length) => (length.Metre, 2.0) is (_, var other) ? other + 1 : 0;")]
    [Arguments("double M(Length length) { var raw = length.Metre; return Touch(raw = 5) + raw; static double Touch(double _) => 0; }")]
    [Arguments("double M(Length length) { double raw = 5; Func<double> f = () => raw + 1; var y = f(); raw = length.Metre; return y; }")]
    [Arguments("double M(Length length) { var a = length.Metre; var b = 0.0; (a, b) = (b, a); return a + 1; }")]
    [Arguments("double M(Length length) { double raw = 0; Func<double> f = () => raw + 1; var a = f(); f = () => 42; raw = length.Metre; var b = f(); return a + b; }")]
    [Arguments("double M(Length length) { double raw = 5; Func<double>? f = () => raw + 1; var y = f?.Invoke() ?? 0; raw = length.Metre; return y; }")]
    [Arguments("double M(Length length) { var a = length.Metre; (a, _) = GetPair(); return a + 1; static (double, double) GetPair() => (1.0, 2.0); }")]
    [Arguments("double M(Length length, bool flag) { var a = length.Metre; var b = length.Metre; ((a, b), _) = flag ? ((1.0, 2.0), 3.0) : ((4.0, 5.0), 6.0); return a + b; }")]
    [Arguments("double M(Length length) { var a = length.Metre; (a, _) = new Pair(); return a + 1; } readonly struct Pair { public void Deconstruct(out double x, out double y) { x = 1; y = 2; } }")]
    public async Task Should_ignore_non_quantity_calculation_or_boundary_output(string member)
    {
        var source = "using System; using System.Numerics; using TedToolkit.Quantities; class Sample { " + member + " }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Should_ignore_unrelated_type_with_same_property_name()
    {
        const string source = "using System; class Length { public double Metre => 1; } class Sample { double M(Length length) => Math.Abs(length.Metre); }";

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Should_ignore_indexer_on_quantity_type()
    {
        const string source = """
            using System;
            using TedToolkit.Quantities;

            readonly struct IndexedLength : IQuantityValue<double>
            {
                public double Value => 1;
                public double this[int index] => index;
                public string ToString(string? format, IFormatProvider? formatProvider) => string.Empty;
                public int CompareTo(object? obj) => 0;
            }

            class Sample
            {
                double M(IndexedLength length) => length[0] + 1;
            }
            """;

        var diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Should_skip_when_quantities_assembly_is_not_referenced()
    {
        const string source = "using System; class Length { public double Metre => 1; } class Sample { double M(Length length) => Math.Abs(length.Metre); }";

        var diagnostics = await AnalyzeAsync(source, includeQuantities: false).ConfigureAwait(false);

        await Assert.That(diagnostics).IsEmpty();
    }

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source, bool includeQuantities = true)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static path => MetadataReference.CreateFromFile(path));

        if (includeQuantities)
        {
            references = references.Concat([
                MetadataReference.CreateFromFile(typeof(Length).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(IQuantity).Assembly.Location),
            ]);
        }

        var compilation = CSharpCompilation.Create(
            "AnalyzerTest",
            ImmutableArray.Create(CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (errors.Length > 0)
        {
            throw new InvalidOperationException(
                "Test source must compile cleanly: " + string.Join("; ", errors.Select(static error => error.ToString())));
        }

        return compilation.WithAnalyzers(
                ImmutableArray.Create<DiagnosticAnalyzer>(new QuantityScalarCalculationAnalyzer()))
            .GetAnalyzerDiagnosticsAsync();
    }
}
