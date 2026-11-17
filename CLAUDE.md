# CLAUDE.md: notes for AI agents working on sika

Read [README.md](README.md) for orientation, build and test steps.

## Working conventions
- The user writes in Indonesian; answer in Indonesian. Code, comments and docs are in English.
- Not every build is a release. Build and install (`scripts/install.sh`, keeps the previous `.app` in `~/Backups/sika/`) and note changes under `[Unreleased]` in CHANGELOG.md; cut a release (`scripts/bump-build.sh`, a `[version+build]` CHANGELOG section, `scripts/tag-release.sh` after the commit; README → Versioning) only when the user asks. Offer it first.
- Commit messages use conventional commits (`feat:`, `fix:`, `docs:`, `chore:`).

## Windows port (`windows/`)
- C# / .NET 10 / WPF, Windows 11 only, separate code from the Swift app. Read [windows/README.md](windows/README.md) and [docs/windows-port.md](docs/windows-port.md) (§8 = status and what's next).
- Windows work runs in a Claude Code session on the Windows PC, repo pulled from GitHub; `git pull` first, push when done. On the Mac, only the engine tests run (`dotnet test windows/tests/Sika.Core.Tests`; the SDK is in `~/.dotnet`).
- Keep the C# tests mirroring the Swift tests; the Shazam signature must stay byte-identical (shared golden hash).
- `bump-build.sh` / `tag-release.sh` are zsh: run them on the Mac. Both apps share `version.env` and CHANGELOG.md.
