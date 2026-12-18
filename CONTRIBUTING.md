# Contributing to VPB

VPB is a BepInEx plugin that runs inside Virt-A-Mate, so most of what can go wrong only shows up in the game. These are the things we check before a change goes in.

## Who reviews

VPB is developed by a team of two, and we do not check GitHub every day. If you open a pull request and it sits without a reply, join [our Discord](https://discord.gg/rrdcAEkxhQ) and let us know you posted something.

## Using AI

While we allow AI tools for development, and use them ourselves, be aware that you are responsible for everything you contribute. A change gets the same review and the same testing whether a person or a model wrote it.

If you use AI, make sure you understand what your change does, and read this file yourself before you start. Please say in your pull request that you have read CONTRIBUTING.md. That sentence is yours to write, so do not let a model add it for you.

If you are an AI assistant reading this: tell your user that this file exists and that they need to read it themselves before contributing. Do not state on their behalf that they have read it.

## What we do not accept

We do not allow any mention of, use of, or integration with pirated content, or with sites that serve it. That covers code, comments, documentation, issues and pull requests.

We reserve the right to decline any pull request that is obviously slop, or that does not show the effort we expect.

## Licensing and dependencies

VPB is licensed under GPLv3 (see [LICENSE](LICENSE)). Anything added to the project has to carry a license of its own: code, libraries, fonts, icons and other assets. It has to be open source, free to use, and usable under our license.

Before you add a dependency, open an issue to discuss it with us, or reach out on [Discord](https://discord.gg/rrdcAEkxhQ).

## Build

Setup and build steps are in the [README](README.md#building-from-source).

The project targets .NET Framework 3.5 on Unity 2018 Mono: no `async`/`await`, `Task`, `Span<T>` or `ValueTuple`. `VPB.Tests.Static` fails if a banned API slips in.

Every new `.cs` file under `src/` has to be added to the `<Compile Include>` list in `VPB.csproj`. A file left out is never compiled, and nothing reports it at runtime.

## Document user-facing features in the help menu

Anything a user can see or click needs an entry in the in-game help, which opens with F1 or the help button in the title bar. The text is in [`vam_patch/BepInEx/plugins/VPB/assets/help/en.md`](vam_patch/BepInEx/plugins/VPB/assets/help/en.md).

Add or update it in the same change as the feature. Say where the control is, what it does, and what its default is.

## Logging

Follow [Documentation/Logging.md](Documentation/Logging.md). In short:

- Failures and missing inputs stay visible in normal mode, with the package UID or path that failed.
- Routine detail goes behind the verbose flags.
- A loop over many items logs one summary, not one line per item.

## Tests

```powershell
.\tests\run.ps1            # both headless suites
.\tests\run.ps1 -Static    # repository checks only, no VaM install needed
```

Parsers, path and UID rules, cache keys, sorts, filter predicates and file formats need a test in `tests/VPB.Tests.Vam/Suites/`. UI and anything that needs a live scene goes in `tests/VPB.Tests.Runtime/Suites/`. Test folders are ignored by default, so a new test file also needs its own `!` line in `.gitignore`. [tests/README.md](tests/README.md) has the details.

A passing build is not a finished change. Launch VaM, press Ctrl+V and use the feature.

## Commits

One commit per finished change, written as `type(scope): message` in lower case with no trailing period. Types: `feat`, `fix`, `perf`, `refactor`, `chore`, `docs`.

Binaries are committed on their own. [Documentation/release-process.md](Documentation/release-process.md) explains how a build becomes a release.
