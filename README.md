# WisprLocal

A local-first voice dictation app built with **.NET (C#)** — private speech-to-text on your own hardware with no required cloud hosting or VPN.

## Tech Stack
- **Desktop:** WPF (`win-x64`), `NAudio`, Win32 global hotkeys & `SendInput` auto-paste
- **Core / STT:** `Whisper.net` (`whisper.cpp` bindings), `Microsoft.Data.Sqlite`, pluggable `ITextPostProcessor`
- **Releases:** Automated via GitHub Actions (`.github/workflows/release.yml`) on `v*` tags

## Solution Layout
- `src/WisprLocal.Shared` — DTOs, settings, and contracts
- `src/WisprLocal.Core` — STT interfaces, post-processing pipeline (`RuleTextPostProcessor`), storage
- `src/WisprLocal.Desktop` — Windows desktop application (WPF)
- `tests/WisprLocal.Core.Tests` — xUnit unit tests

## Local Build & Test
```powershell
dotnet restore WisprLocal.slnx
dotnet build WisprLocal.slnx
dotnet test tests/WisprLocal.Core.Tests/WisprLocal.Core.Tests.csproj
```

## Automated Release (GitHub)
Push a version tag to build, test, publish a self-contained `win-x64` package, and attach it to GitHub Releases:
```powershell
git tag v0.1.0
git push origin v0.1.0
```
