# Windows installer development

## Setup destination chooser (next build)

The Windows hosted release workflow embeds the original pinned Velopack Setup in a small native Win32 installer, built with the Windows SDK/MSVC x64 by `scripts/build-setup-wrapper.ps1`. It remains a per-user, asInvoker install (no administrator elevation requested); the original package still owns installation, shortcuts and the registered uninstaller. No new installer framework or .NET dependency is required by the chooser.

- Run Setup; the suggested path is `%LocalAppData%\LinoBrowser.Windows`. Browse selects a parent directory and appends `LinoBrowser.Windows`; the editable box accepts the full intended path. Install explicitly confirms; Cancel leaves the filesystem and browser data unchanged.
- Choose a fresh empty or nonexistent folder on a local fixed filesystem. Setup refuses protected paths, browser data paths, aliases to those locations, reparse paths and unrelated nonempty folders. Do not install into an existing unrelated directory.
- Existing verified installations retain their registered folder, regardless of the chooser's default. Upgrades and repairs use that folder; a different destination and downgrades are refused. To move the installed application, uninstall it and then reinstall to the new folder. If necessary, re-register Lino as a default-browser candidate in Lino settings after moving; Setup does not change Windows UserChoice.
- Advanced unattended installation remains available with `Setup.exe --silent --installto "D:\My Apps\LinoBrowser.Windows"`; omit the path to retain an existing install or use the suggested fresh-install location. Optional `--log <new file>` records the original installer's log. Portable is unchanged and shares the browser data directory.
- The unsigned preview still may trigger Windows SmartScreen. Automatic updates remain disabled.

The dedicated `Windows Setup destination picker proof` workflow exercises the actual native chooser, custom Unicode/spaced path, registered installation, same-root upgrade and uninstall on a disposable hosted Windows runner. It uses two real package manifest versions wrapping the same application payload, so it is an installer lifecycle test rather than an app binary migration or rollback certification. Never run the destructive lifecycle fixture on a personal computer.

## Cross-package development
The ordinary portable folder built by `scripts/build-windows.ps1` still works without an installer. To generate local Setup/portable/release artifacts from the same published folder on a Bash host, install the matching, pinned tool and use a new empty output directory:

```sh
dotnet tool install vpk --version 1.2.161 --tool-path ./.tools
VPK="$PWD/.tools/vpk" ./scripts/pack-windows-local.sh /path/to/published-win-x64 ./artifacts/local-win-x64 0.1.15 win-x64
```

Keep that version equal to the application version from the matching source. Linux can create the original one-click Velopack artifacts (not the MSVC chooser wrapper) with [Velopack's cross-compiler](https://docs.velopack.io/packaging/cross-compiling). No release is uploaded, no registry settings are changed by packaging, and the generated test artifacts are unsigned. They are not an official Lino distribution.

Installer callbacks run before WPF startup or profile access. The separate Setup application ID (`LinoBrowser.Windows`) is not the browser data folder (`%LocalAppData%\LinoBrowser`); installing a new build should not replace browser history. Verify that with a disposable profile on Windows rather than inferring it from ZIP contents. Before enabling an update feed, verify two-version install/update/rollback and profile retention on Windows, provision trusted publisher signing and a verified Windows-only feed, and add user confirmation before applying a verified update. This build does not check remote feeds or silently apply updates at startup.
