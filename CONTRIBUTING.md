# Contributing to 2-Controller-in-1 (TwdHotseat)

Contributions, bug reports, and new game preset profiles are very welcome!

## Prerequisites
- Windows 10 / 11
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- Optional for hardware testing: [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases) and [HidHide](https://github.com/nefarius/HidHide/releases)

## Build & Run Tests
```powershell
dotnet build TwdHotseat.sln -c Release
dotnet test TwdHotseat.sln -c Release --no-build
```

## Contributing New Game Presets
1. Configure your game profile in the app (`MappingEditorForm` + `MainForm`) and click **保存 / 另存为**.
2. Locate the generated `.json` under `%LocalAppData%\TwdHotseat\profiles\`.
3. Add it to `ProfileStore.CreateBuiltInPresets()` in `src/TwdHotseat.Core/Models/ProfileStore.cs` or share it in an Issue/PR!

## Code Guidelines
- Keep pure state-machine and input-combining logic inside `TwdHotseat.Core` (free of WinForms UI dependencies) so it stays 100% unit-testable.
- Add xUnit tests in `tests/TwdHotseat.Tests` for any new engine or mapping behavior.
