# Windows-port dependencies

The port source and adapted Lino assets are provided under GPL-3.0; see the root `LICENSE` and `UPSTREAM-NOTICES.md`. Licenses for separately shipped libraries and runtimes remain their own.

- Microsoft .NET and WPF runtime 10.0.16: MIT and third-party terms included in this directory. Copyright .NET Foundation and contributors.
- Microsoft Edge WebView2 SDK 1.0.4402.50: SDK license and notice included here. The separately installed Microsoft Edge WebView2 Evergreen Runtime is not bundled.
- Velopack 1.2.161: [project and source](https://github.com/velopack/velopack/tree/92d6a1c91716729d449034df5c50307dcce39493), MIT license included here. The Velopack application bootstrap handles local installer lifecycle; it has no configured update feed.
- Microsoft.Data.Sqlite 10.0.16: Microsoft Corporation, MIT. See [NuGet license](https://licenses.nuget.org/MIT) and [project](https://github.com/dotnet/efcore).
- SQLitePCLRaw 2.1.14 family: Copyright 2014–2024 SourceGear, LLC, [Apache-2.0](https://licenses.nuget.org/Apache-2.0); the bundled SQLite public-domain core is carried by the native package. See [upstream](https://github.com/ericsink/SQLitePCL.raw).
- Domain-list sources are pinned and attributed in [the filter notes](../docs/PRIVACY-NETWORK.md) and [upstream notices](../UPSTREAM-NOTICES.md).

- Shell vector icons: [Microsoft Fluent System Icons](https://github.com/microsoft/fluentui-system-icons/tree/acc9fdaa5aa29883ff9acf9b5c944c18d2eb7331), 20 DIP Regular SVG path geometry. MIT license included in [FluentSystemIcons-MIT.txt](FluentSystemIcons-MIT.txt).

- Controlled extension compatibility: selected concepts and adapted code from [Sol Browser](https://github.com/stvekoulo/sol-browser), Copyright (c) 2026 Steven KOULO, MIT; see [SOL-BROWSER-MIT.txt](SOL-BROWSER-MIT.txt). The third-party Immersive Translate extension is not bundled or redistributed by Lino.
