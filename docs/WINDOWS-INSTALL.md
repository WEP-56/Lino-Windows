# Windows installer development

The ordinary portable folder built by `scripts/build-windows.ps1` still works without an installer. To generate local Setup/portable/release artifacts from the same published folder on a Bash host, install the matching, pinned tool and use a new empty output directory:

```sh
dotnet tool install vpk --version 1.2.161 --tool-path ./.tools
VPK="$PWD/.tools/vpk" ./scripts/pack-windows-local.sh /path/to/published-win-x64 ./artifacts/local-win-x64 0.1.13 win-x64
```

Keep that version equal to the application version from the matching source. Linux can create the Windows artifacts with [Velopack's cross-compiler](https://docs.velopack.io/packaging/cross-compiling). No release is uploaded, no registry settings are changed by packaging, and the generated test artifacts are unsigned. They are not an official Lino distribution.

Installer callbacks run before WPF startup or profile access. The separate Setup application ID (`LinoBrowser.Windows`) is not the browser data folder (`%LocalAppData%\LinoBrowser`); installing a new build should not replace browser history. Verify that with a disposable profile on Windows rather than inferring it from ZIP contents. Before enabling an update feed, verify two-version install/update/rollback and profile retention on Windows, provision trusted publisher signing and a verified Windows-only feed, and add user confirmation before applying a verified update. This build does not check remote feeds or silently apply updates at startup.
