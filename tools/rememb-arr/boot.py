"""
Boots a brain: starts a model whose only tool is rememb-arr, on that one brain, and gives it a task.

    python tools/rememb-arr/boot.py poet "Write a haiku about rain" --model haiku

The brain must exist (rememb-arr brains create poet). The model is told what its brain holds and how the CLI works. It
runs in an empty folder, without hooks, CLAUDE.md files or MCP servers. Every command it runs is printed, then its answer.
"""

import argparse
import json
import os
import shlex
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

DIST = Path(__file__).resolve().parent / "dist"
CLI = DIST / ("rememb-arr.exe" if os.name == "nt" else "rememb-arr")

# Claude's Bash sets its own PATH, so the model has to use the full path. Quoted only if it must be.
COMMAND = shlex.quote(CLI.as_posix())

# What a booted model may do to its own brain. Not here: deleting a brain, or touching another one.
COMMANDS = [
    "brains get", "brains update",
    *(f"structures {verb}" for verb in ("list", "get", "create", "patch", "delete")),
    *(f"records {verb}" for verb in ("list", "search", "get", "create", "update", "delete", "history")),
]

SYSTEM = """\
You are the mind of a brain called "{brain}". The brain is your permanent memory: it is all that remains of you after this
conversation, so anything worth keeping must be saved in it.

You reach it with the rememb-arr command, through the Bash tool. It isn't on the PATH, so always write it in full:

    {command} <command> {brain} ...

That is all you can run: one such command at a time, always on the brain "{brain}", with no pipes, variables, heredocs or other programs.
In single quotes, write an apostrophe as '\\''. A quoted value may contain line breaks; in JSON write them as \\n.
In --json, a References value is a list: [3, 4] or ["@label", "@label"]. Create the records it points at first.
Every command prints YAML. If one is refused, read the errors, fix the cause and try again.
Answer in the language the task is written in.

What your brain holds now:

{contents}

How rememb-arr works:

{help}
"""


def cli(*args):
    done = subprocess.run([str(CLI), *args], capture_output=True, encoding="utf-8")
    if done.returncode:
        sys.exit(done.stderr)
    return done.stdout


def contents(brain):
    """The basic lowdown: each structure, its fields and how many records it has."""
    lines = [f"{brain['name']}: {brain['description']}" if brain["description"] else brain["name"]]
    for structure in brain["structures"]:
        about = f" - {structure['description']}" if structure["description"] else ""
        lines.append(f"- {structure['slug']} ({structure['records']} records){about}")
        for field in structure["fields"]:
            target = f" to {field['target']}" if "target" in field else ""
            required = ", required" if field["required"] else ""
            note = f" - {field['description']}" if "description" in field else ""
            lines.append(f"    {field['slug']}: {field['type']}{target}{required}{note}")
    if not brain["structures"]:
        lines.append("It has no structures yet: create what you need before saving records.")
    return "\n".join(lines)


def main():
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description="Boot a brain with a model and give it a task.")
    parser.add_argument("brain")
    parser.add_argument("task")
    parser.add_argument("--model", default="haiku")
    args = parser.parse_args()

    if not CLI.exists():
        sys.exit(f"{CLI} isn't published yet: a human needs to run publish.py")
    claude = shutil.which("claude") or sys.exit("claude isn't on the PATH")
    brain = json.loads(cli("brains", "get", args.brain, "--format", "json"))

    allowed = [f"Bash({COMMAND} {command} {args.brain}{rest})" for command in COMMANDS for rest in ("", " *")]
    env = {**os.environ, "REMEMB_ARR_FORMAT": "yaml", "REMEMB_ARR_ACTOR": f"{args.brain} ({args.model})"}
    with tempfile.TemporaryDirectory(prefix="rememb-arr-") as empty:
        process = subprocess.Popen(
            [claude, "--print", "--model", args.model, "--safe-mode", "--strict-mcp-config", "--no-session-persistence",
             "--tools", "Bash", "--allowedTools", ",".join(allowed), "--permission-mode", "manual", "--permission-prompts", "none",
             "--output-format", "stream-json", "--verbose",
             "--system-prompt", SYSTEM.format(command=COMMAND, brain=args.brain, contents=contents(brain), help=cli("--help"))],
            cwd=empty, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf-8")
        process.stdin.write(args.task)
        process.stdin.close()
        failed = not show(process.stdout)
        return process.wait() or int(failed)


def show(lines):
    """Prints the session as it happens; true if it ended well."""
    ended_well = False
    for line in lines:
        event = json.loads(line)
        if event["type"] == "system" and event.get("subtype") == "init":
            print(f"[booted with {event['model']}]\n", flush=True)
        elif event["type"] == "assistant":
            for block in event["message"]["content"]:
                if block["type"] == "tool_use":
                    print(f"$ {block['input'].get('command', block['input'])}", flush=True)
        elif event["type"] == "user" and isinstance(event["message"]["content"], list):
            for block in event["message"]["content"]:
                if block.get("type") == "tool_result":
                    print(f"  -> {'refused: ' + str(block['content']) if block.get('is_error') else 'ok'}", flush=True)
        elif event["type"] == "result":
            ended_well = not event["is_error"]
            print(f"\n{event.get('result', event['subtype'])}", flush=True)
    return ended_well


if __name__ == "__main__":
    sys.exit(main())
