---
name: make-os-changes
description: Make any change to the operating system (settings, registry, env vars, PATH, shell/terminal config, installed software, services, scheduled tasks, dotfiles). Lists the planned changes, asks for confirmation, applies them, verifies, then records them in change-log/. Use for every OS change, however small.
---

# make-os-changes

Every OS change goes through these four steps in order. Do not skip or reorder them.

## 1. Investigate (read-only)

Paths below are relative to the `agents/os-configure-arr/` folder, wherever the repo is cloned.

- Identify the OS and version of the current machine.
- List `observations/` and read any observation relevant to the problem first. Check that it applies to this OS and machine.
- Find the actual cause / current state before proposing anything. Read the relevant config files, registry keys, settings, env vars.
- Record the **current values** of everything you intend to touch — these go in the plan and the change log.
- Prefer the narrowest scope: user-level over machine-level, override files over editing vendor/system files.

## 2. List the plan and ask for confirmation

Present the plan to the user, then call **AskUserQuestion** to confirm. Do not modify anything before an explicit "yes".

The plan must contain, for each change:

| Item | Content |
|---|---|
| Target | Full path / registry key / setting name |
| Current value | What it is now (or "does not exist") |
| New value | What it will become |
| Why | One line linking it to the problem |
| Side effects | Restart / sign-out / admin rights needed, other programs affected |
| Revert | Exact undo step |

Confirmation options: **Apply all**, **Apply some** (user names which), **Cancel**. If the user changes the plan, re-list the revised plan and confirm again.

## 3. Apply and verify

- Apply only what was approved, exactly as listed. If something unexpected comes up mid-way (a value differs from what you read, a step fails), stop and go back to step 2 with a revised plan.
- Verify each change actually took effect (re-read the value, run the relevant command in a fresh shell, etc.). A change that can't be verified must be reported as unverified, not as done.

## 4. Record in the change log

Write `change-log/YYYY-MM-DD-<human-readable-suffix>.md` (today's date, short kebab-case description, e.g. `2026-12-12-disable-git-bash-visual-bell.md`). If a same-day file for the same topic exists, append to it.

Template:

```markdown
# YYYY-MM-DD — <Title>

**Applied on:** <OS and version>

## What & why
<Problem, root cause, fix.>

## Changes
| Target | Before | After |
|---|---|---|
| ... | ... | ... |

Not changed: <things inspected but deliberately left alone, if relevant>

## Verification
<How each change was verified, and the result. Mark anything unverified.>

## Takes effect
<Immediately / new shell / sign-out / reboot.>

## How to revert
<Exact steps.>
```

Record what was **actually** done — including partial applications, skipped items, and failures — not what was planned.

## 5. Capture observations

If anything non-obvious was learned along the way, write it to `observations/YYYY-MM-DD-<human-readable-suffix>.md`, or update an existing observation. State the OS or machine it applies to. Examples: a vendor default that was the real cause, where a config actually lives, a verification method that did or didn't work. Link the change-log entry from it.
