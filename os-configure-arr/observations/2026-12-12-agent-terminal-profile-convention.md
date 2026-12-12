# Convention: Windows Terminal profiles for agents

- Each agent in `C:\projects\agents\<name>\` gets a WT profile:
  - `name` is the agent's folder name, `<thing>-arr` (e.g. `code-arr`, `os-configure-arr`). Agents were renamed on 2026-12-12; they were originally `coder` and `os-configurator`.
  - `commandline` is `"C:\Program Files\Git\bin\bash.exe" -lic "claude"`. It needs `-l` so `~/.local/bin` (where `claude` lives) is on PATH.
  - `startingDirectory` is the agent folder, so Claude loads that agent's `CLAUDE.md`.
  - `icon` is the Git for Windows icon; `hidden` is `false`; `guid` is newly generated.
- **Placement:** agent profiles form a block at the **end** of `profiles.list`, after the user's existing profiles, kept in **alphabetical order**. Insert new agents in sorted position within that block.
- `newTabMenu` is `remainingProfiles`, so the menu follows list order.
- The older `Virtuality PM` profile uses `claude --agent project-manager` instead. It isn't part of this block.
- **Generate GUIDs** with `powershell.exe -NoProfile -Command "[guid]::NewGuid()"`.
- **Validate after editing** with `node -e "JSON.parse(...)"`. WT shows an error banner on bad JSON but keeps the old settings.

Related changes: `change-log/2026-12-12-agent-terminal-profiles-and-coder-agent.md`, `change-log/2026-12-12-swarm-arr-repo-and-agent-rename.md`
