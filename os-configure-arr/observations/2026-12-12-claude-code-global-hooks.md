# Claude Code global hooks on this machine

Hooks live in `C:\Users\speciesUnknown\.claude\settings.json` under `hooks`. They're inline bash one-liners (`"shell": "bash"`) with no script files, because the user forbids creating executable files.

- **Stop:** blocks the first stop of every turn (it lets the stop through when the input contains `"stop_hook_active":true`). Its purpose is to stop agents ending a turn early and then narrating next steps. The expected reply after it fires is exactly `Turn is complete` or `Turn incomplete, need you`, with no recap. See `change-log/2026-12-12-stop-hook-terse-end-of-turn.md`.
- **PreToolUse `Agent|Task`:** denies any subagent whose model is Sonnet. The owner's rule is opus only.

## Editing and testing
- Keep the message text free of single quotes, because the JSON is inside a shell single-quoted `printf`.
- **Test without a live session:** extract the command with `node -e "...JSON.parse(...).hooks.Stop[0].hooks[0].command"` into a temp file, then `echo '<input json>' | bash -c "$(cat file)"`.
