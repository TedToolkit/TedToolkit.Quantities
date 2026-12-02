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
| `TTQ0001` | Info | Reports raw arithmetic (`+`, `-`, `*`, `/`, `%`, compound assignment, unary `+`/`-`, `++`/`--`) or `System.Math` / `System.MathF` / numeric static math calls performed on raw numeric values extracted from an `IQuantity` (via unit properties, `.Value`, `.As(...)`, numeric casts, or local variable aliases). |

To escalate `TTQ0001` to a warning or build error, configure it in `.editorconfig`:

```ini
[*.cs]
dotnet_diagnostic.TTQ0001.severity = warning
# or: dotnet_diagnostic.TTQ0001.severity = error
```

At intentional dimensional or display-rounding boundaries (for example, `Math.Round(length.Millimetre, 2)`), suppress `TTQ0001` locally with `#pragma warning disable TTQ0001`.

## License

LGPL-3.0 — see [COPYING](https://github.com/TedToolkit/TedToolkit.Quantities/blob/development/COPYING) and [COPYING.LESSER](https://github.com/TedToolkit/TedToolkit.Quantities/blob/development/COPYING.LESSER).
