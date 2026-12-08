# App Mover

Move installed Windows programs to another drive without reinstalling them. App Mover copies the program, leaves a
junction at the old location so everything that points there keeps working, and updates what refers to the program:
registry and uninstall entries, COM registrations, environment variables, shortcuts, services, scheduled tasks and
firewall rules. Every move is recorded and can be undone.

![icon](icon.png)

## Install

**With [WTU](https://github.com/Sulpharus/WTU):** open **Addons** and add `Sulpharus/AppMover`. WTU installs the latest
release into `Addons\appmover\`, adds a Start menu entry and keeps it updated.

**By hand:** download `AppMover.exe` from the [releases](https://github.com/Sulpharus/AppMover/releases) and run it.
It's a single self-contained file; no .NET runtime needed.

App Mover asks for administrator rights when it starts: moving programs out of Program Files, creating junctions
and patching machine-wide registry entries all need them.

## Free

App Mover is free: no licence key, no move limit, no account and no online checks. The source is public so you
can see exactly what it changes on your PC.

## Good to know

- The move history is kept in `%APPDATA%\AppMover\history.json`.
- During a move the original folder is renamed to `<folder>_AppMover_backup_<date>` and removed once the move succeeds.
- Close the program before moving it, and keep a backup of anything important: a move touches many system settings.
- `--nosplash` skips the intro animation.

## Build

```powershell
dotnet publish AppMover.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish\release
```

## Licence

[PolyForm Noncommercial 1.0.0](LICENSE): free to use, share and modify for personal, educational and other noncommercial purposes. Commercial use is not covered; ask for permission first.
