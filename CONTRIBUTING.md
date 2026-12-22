# Contributing to Monocle

Thank you for your interest in contributing to **Monocle**! We welcome bug reports, documentation improvements, test coverage additions, and pull requests.

## Prerequisites

- **.NET 10 SDK** (for building and testing `KLab.Monocle.Core`, `KLab.Monocle.Testing`, `KLab.Monocle.App`, and `KLab.Monocle.Tests`)
- **Zig** (`zig c++`) and optionally **LLVM** (`llvm-objdump`) if modifying the native C++17 OpenVR driver (`driver/Monocle.Driver/`)
- **Windows 10/11 x64 + SteamVR 2.x** for live desktop/headset-free end-to-end verification

## Development Workflow

1. Fork the repository and create a topic branch from `main`.
2. Make focused, minimal changes following the project's existing architecture and conventions.
3. Verify your changes locally before opening a pull request:

```bash
# If you modified driver/Monocle.Driver/:
./driver/Monocle.Driver/build.sh

# Build the full solution (TreatWarningsAsErrors is enabled across all projects):
dotnet build Monocle.sln -c Release

# Run the full xUnit test suite:
dotnet test Monocle.sln -c Release
```

## Coding & Architecture Guidelines

- **Zero compiler warnings**: All projects enforce `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` and `<Nullable>enable</Nullable>`.
- **Keep core logic platform-independent**: Put state machines, projection math, frame-pacing policies, input filters, and IPC protocols in `KLab.Monocle.Core` (`net10.0`) with deterministic unit tests in `KLab.Monocle.Tests`. Keep Win32 / SDL3 / Direct3D11 / Direct2D platform bindings isolated in `KLab.Monocle.App`.
- **Preserve ABI & host safety**:
  - Any change to `driver/Monocle.Driver/src/monocle_shm.h` must match `MonocleSharedMemory.cs` bit-for-bit and pass `MonocleSharedMemoryTests` and `DriverBinaryArtifactTests`.
  - Never mutate host global `steamvr.vrsettings` in `--sandbox` mode, and keep driver activation gated on `Local\MonocleHostRunning`.
- **Keep `FEATURE_MAP.md` and tests in sync**: Add regression tests for bug fixes and new behaviors, and update `FEATURE_MAP.md` when adding or changing public components.

## Pull Requests

- Write clear, concise commit messages and PR descriptions explaining *what* changed and *why*.
- Include test results (`dotnet test Monocle.sln -c Release`) and, for UI changes, note any `--verify-ui` verification performed.

## License

By contributing to Monocle, you agree that your contributions will be licensed under the [GNU General Public License v3.0 (GPL-3.0)](LICENSE).
