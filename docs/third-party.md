# Third-party software

OpenFieldHub uses these parts made by others. The versions are in the project files. The licence texts are in [packaging/licences](../packaging/licences), and in the folder `licences` of the app and the server image.

| Part | Used for | Licence |
| --- | --- | --- |
| [.NET and ASP.NET Core](https://github.com/dotnet) | Runtime of the server and the app | MIT |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia), with DataGrid and AvaloniaEdit | User interface of the app | MIT |
| [SkiaSharp and HarfBuzzSharp](https://github.com/mono/SkiaSharp) | Drawing in the app | MIT |
| [ANGLE](https://chromium.googlesource.com/angle/angle) | Drawing in the app for Windows | BSD 3-Clause |
| [MicroCom](https://github.com/kekekeks/MicroCom) and [Tmds.DBus](https://github.com/tmds/Tmds.DBus) | Used by Avalonia to talk to the system | MIT |
| [Inter](https://github.com/rsms/inter) | Typeface | SIL Open Font License 1.1 |
| [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) | Typeface for file names, numbers and file contents | SIL Open Font License 1.1 |
| [System.Security.Cryptography.Xml](https://github.com/dotnet/runtime) | Checking signatures of packages | MIT |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | Database access | MIT |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw), with SQLite | Database | Apache 2.0, SQLite is in the public domain |
| [DiffPlex](https://github.com/mmanela/diffplex) | Comparing files | Apache 2.0 |
| [Markdig](https://github.com/xoofx/markdig) | Reading Markdown | BSD 2-Clause |
| [PDFium](https://pdfium.googlesource.com/pdfium/), built by [bblanchon](https://github.com/bblanchon/pdfium-binaries) | PDF reader of the app, optional | BSD 3-Clause and Apache 2.0, with other licences for the libraries in it. See [LICENSE-pdfium.txt](../packaging/LICENSE-pdfium.txt) |
| [xUnit](https://github.com/xunit/xunit) | Tests only | Apache 2.0 |

Siemens' GSD tool and its templates are not part of this software. The names of vendors and products belong to their owners.
