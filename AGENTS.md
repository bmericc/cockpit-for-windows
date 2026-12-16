# Cockpit for Windows

- At the start of Windows port work, read [the current handoff](docs/handoff.md), the latest entry in [progress](docs/progress.md) and [the roadmap](docs/windows-roadmap.md). Check `git status -sb` and recent commits. Another checkout may have advanced since the last note. Preserve local changes.
- Keep the working login and upstream Cockpit Shell intact. Windows-specific code lives in `src/windows`. Edit the Windows page sources in `ws/wwwroot/cockpit/system` under that directory. Copying an upstream system bundle over them would remove the Windows integration.
- Use [Windows development checks](docs/windows-development.md). Distinguish builds, fixture tests, native queries and authenticated browser observations. Do not change real service state during routine verification.
- After substantive changes, append evidence to `docs/progress.md` and refresh `docs/handoff.md` with the next check, blockers and relevant revision. Keep roadmap and compatibility notes aligned when behavior changes. Exclude credentials, cookies and private logs.
- Git transfers committed files between machines. Local processes and conversation history stay on the originating machine.
