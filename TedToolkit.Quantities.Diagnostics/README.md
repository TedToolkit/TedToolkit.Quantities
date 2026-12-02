# TedToolkit.Quantities.Diagnostics

Lightweight Roslyn diagnostic analyzer package for [`TedToolkit.Quantities`](https://github.com/TedToolkit/TedToolkit.Quantities) and `TedToolkit.Quantities.SI.Double`.

## Installation

This package is referenced automatically by both `TedToolkit.Quantities` and `TedToolkit.Quantities.SI.Double`. You can also install it directly:

```bash
dotnet add package TedToolkit.Quantities.Diagnostics
```

## Diagnostics

| Rule ID | Default Severity | Description |
|---|---|---|
| `TTQ0001` | Warning | Reports raw arithmetic (`+`, `-`, `*`, `/`, `%`, compound assignment, unary `+`/`-`, `++`/`--`) or `System.Math` / `System.MathF` / numeric static math calls performed on raw numeric values extracted from an `IQuantity` when the quantity type provides a direct alternative (such as `Abs`, `Min`, `Max`, `Clamp`, `Floor`, `Ceiling`, `Round`, or `Sign`). |
| `TTQ0002` | Info | Reports `System.Math` / `System.MathF` / numeric static math calls performed on raw numeric values extracted from an `IQuantity` when the quantity type has no direct alternative (such as `Math.Sqrt`, `Math.Sin`, or `Math.Round(length.Millimetre, 2)`). |

To escalate `TTQ0001` (or `TTQ0002`) in `.editorconfig`:

```ini
[*.cs]
dotnet_diagnostic.TTQ0001.severity = error
dotnet_diagnostic.TTQ0002.severity = suggestion
```

At intentional dimensional boundaries, suppress `TTQ0001` locally with `#pragma warning disable TTQ0001`.

> Note: Because this analyzer stays lightweight without QUDT unit metadata, `Floor`/`Ceiling`/`Round`/`Truncate` only treat `.Value` and numeric casts (such as `(double)length`) as base-unit `TTQ0001` alternatives; unit properties like `length.Metre` report `TTQ0002` instead. Likewise, for affine-offset units (such as Celsius or Fahrenheit), suppress `TTQ0001` locally when intentionally operating on the offset scale rather than the base unit. Projects with `TreatWarningsAsErrors` enabled can configure `dotnet_diagnostic.TTQ0001.severity` in `.editorconfig` during migration.

## License

LGPL-3.0 — see [COPYING](https://github.com/TedToolkit/TedToolkit.Quantities/blob/development/COPYING) and [COPYING.LESSER](https://github.com/TedToolkit/TedToolkit.Quantities/blob/development/COPYING.LESSER).
