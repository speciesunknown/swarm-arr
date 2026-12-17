"""
Drives the CLI that build.py built as a subprocess, each test in its own empty folder. It doesn't build, or touch dist/.
Agents are played by fake_claude.py, so this costs nothing and needs no network.
"""

import json
import os
import subprocess
import sys
import tempfile
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

TESTS = Path(__file__).resolve().parent
sys.path.insert(0, str(TESTS.parents[1]))
import testing  # noqa: E402

CLI = testing.built("swarm-arr")
MEMORY = testing.built("rememb-arr")


class SwarmTest(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(folder.cleanup)
        self.root = root = Path(folder.name).resolve()
        self.work = root / "work"
        self.work.mkdir()
        self.env = testing.isolated(root) | {
            "SWARM_ARR_FORMAT": "json", "SWARM_ARR_ACTOR": "tester",
            "SWARM_ARR_CLAUDE": json.dumps([sys.executable, "-B", str(TESTS / "fake_claude.py")]), "FAKE_CLAUDE": str(root / "claude"),
        }
        self.addCleanup(self.stop_everything)  # runs before the folder is removed

    def stop_everything(self):
        self.run_cli("agents", "signal", "stop")
        self.run_cli("stop")

    def run_cli(self, *args, stdin=None):
        return subprocess.run([str(CLI), *map(str, args)], env=self.env, cwd=self.work, capture_output=True, encoding="utf-8", input=stdin)

    def ok(self, *args, stdin=None):
        done = self.run_cli(*args, stdin=stdin)
        self.assertEqual(done.returncode, 0, done.stderr)
        return json.loads(done.stdout)

    def refused(self, *args, code=1):
        done = self.run_cli(*args)
        self.assertEqual(done.returncode, code, done.stdout + done.stderr)
        return json.loads(done.stderr)["errors"]

    def memory(self, *args):
        done = subprocess.run([str(MEMORY), *args], env={**self.env, "REMEMB_ARR_FORMAT": "json"}, capture_output=True, encoding="utf-8")
        self.assertEqual(done.returncode, 0, done.stderr)
        return json.loads(done.stdout)

    def poet(self, *more, name="poet"):
        return self.ok("brains", "create", "--name", name, "--model", "haiku", "--dir", ".", *more)

    def start(self, *steps, brain="poet"):
        return self.ok("agents", "start", "--brain", brain, "--prompt", "\n".join(map(str, steps)))["agent"]

    def until(self, agent, **wanted):
        """Waits for the agent to look like this."""
        deadline = time.monotonic() + 30
        while True:
            found = self.ok("agents", "get", agent)
            if all(found[k] == v for k, v in wanted.items()):
                return found
            self.assertLess(time.monotonic(), deadline, f"wanted {wanted}, still {found}")
            time.sleep(0.1)

    def log(self, agent):
        path = Path(self.env["FAKE_CLAUDE"]) / (self.ok("agents", "get", agent)["session"] + ".log")
        return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]

    def told(self, agent):
        return [(m["by"], m["text"]) for m in self.log(agent) if m["type"] == "told"]

    # --- brains ---

    def test_create_makes_the_memory(self):
        made = self.poet("--context", "You write haikus.", "--description", "Haikus")
        self.assertEqual((made["brain"], made["connector"], made["model"], made["context"]), ("poet", "claude", "haiku", "You write haikus."))
        self.assertEqual((made["version"], made["updatedBy"], made["memory"]), (1, "tester", "created"))
        self.assertEqual(self.memory("brains", "get", "poet")["description"], "Haikus")
        self.assertEqual(self.refused("brains", "create", "--name", "poet", "--model", "haiku", "--dir", ".")[0]["rule"], "conflict")

    def test_create_keeps_a_memory_that_exists(self):
        self.memory("brains", "create", "poet", "--description", "Already here")
        self.assertEqual(self.poet("--description", "New")["memory"], "already there")
        self.assertEqual(self.memory("brains", "get", "poet")["description"], "Already here")

    def test_nothing_is_configured_if_the_memory_cannot_be_made(self):
        (self.root / "memory" / "poet.db").mkdir(parents=True)  # where its file would go
        self.assertNotEqual(self.run_cli("brains", "create", "--name", "poet", "--model", "haiku", "--dir", ".").returncode, 0)
        self.assertEqual(self.ok("brains", "list"), [])

    def test_configure_changes_some_of_it(self):
        made = self.poet("--context", "You write haikus.")
        changed = self.ok("brains", "configure", "--name", "poet", "--model", "claude-opus-5-5[1m]", "--by", "someone")
        self.assertEqual((changed["model"], changed["dir"], changed["context"]), ("claude-opus-5-5[1m]", made["dir"], "You write haikus."))
        self.assertEqual((changed["version"], changed["updatedBy"]), (2, "someone"))
        self.assertEqual(self.ok("brains", "get", "--name", "poet"), changed)
        self.assertIsNone(self.ok("brains", "configure", "--name", "poet", "--context=")["context"])
        self.assertEqual(self.refused("brains", "configure", "--name", "poet", "--model", "x", "--version", 1)[0]["rule"], "conflict")
        self.assertEqual(self.refused("brains", "configure", "--name", "critic", "--model", "x")[0]["rule"], "not-found")

    def test_the_folder_is_relative_to_the_caller_and_must_exist(self):
        (self.work / "sub").mkdir()
        self.assertTrue(os.path.samefile(self.poet()["dir"], self.work))
        self.assertTrue(os.path.samefile(self.ok("brains", "configure", "--name", "poet", "--dir=sub")["dir"], self.work / "sub"))
        self.assertEqual(self.refused("brains", "configure", "--name", "poet", "--dir", "missing")[0]["rule"], "not-found")

    def test_context_from_a_file_or_standard_input(self):
        (self.work / "context.md").write_text("From a file: é\nsecond line", encoding="utf-8", newline="\n")
        self.assertEqual(self.poet("--context-file", "context.md")["context"], "From a file: é\nsecond line")
        self.assertEqual(self.ok("brains", "configure", "--name", "poet", "--context-file=-", stdin="piped")["context"], "piped")
        for literal in ("@context.md", "-", "context.md"):
            self.assertEqual(self.ok("brains", "configure", "--name", "poet", "--context", literal)["context"], literal)
        self.ok("brains", "configure", "--name", "poet", "--description-file", "context.md")
        self.assertEqual(self.memory("brains", "get", "poet")["description"], "From a file: é\nsecond line")
        for wrong in (["--context-file", "missing.md"], ["--context-file"], ["--context-file", "--model", "x"], ["--context-file="],
                      ["--context", "x", "--context-file", "context.md"], ["--model-file", "context.md"]):
            self.refused("brains", "configure", "--name", "poet", *wrong, code=2)

    def test_what_a_brain_needs(self):
        errors = self.refused("brains", "create", "--name", "poet", "--context", "x")
        self.assertEqual({(e["field"], e["rule"]) for e in errors}, {("model", "required"), ("dir", "required")})
        self.assertEqual(self.refused("brains", "create", "--name", "poet", "--dir", ".", "--model=--dangerous")[0]["rule"], "regex")
        self.assertEqual(self.refused("brains", "create", "--name", "poet", "--dir", ".", "--model", "x", "--connector", "nope")[0]["rule"], "unknown")
        self.refused("brains", "create", "--name", "Not A Slug", "--dir", ".", "--model", "haiku")
        self.refused("brains", "create", "--name", "poet", "--nope", "x", code=2)
        self.assertEqual(self.ok("brains", "list"), [])

    def test_list_forget_and_history(self):
        self.poet()
        self.poet(name="critic")
        self.assertEqual([b["brain"] for b in self.ok("brains", "list")], ["critic", "poet"])
        self.ok("brains", "configure", "--name", "poet", "--model", "sonnet")
        self.assertEqual(self.ok("brains", "history", "--name", "poet")[1]["changes"], [{"field": "model", "from": "haiku", "to": "sonnet"}])
        self.assertEqual(self.ok("brains", "forget", "--name", "poet"), {"forgotten": "poet"})
        self.assertEqual(self.refused("brains", "get", "--name", "poet")[0]["rule"], "not-found")
        self.assertEqual(self.poet()["memory"], "already there")

    def write(self, name, text):
        path = self.work / name
        path.parent.mkdir(exist_ok=True)
        path.write_text(text, encoding="utf-8", newline="\n")

    def test_a_brain_from_a_file(self):
        (self.work / "poems").mkdir()
        self.write("files/brief.md", "# Brief\n\nOnly haikus: é\n")
        self.write("files/poet.yaml", "name: poet\nmodel: haiku\ndir: ../poems\ndescription: Haikus\ncontext-file: brief.md\n")
        made = self.ok("brains", "create", "--file", "files/poet.yaml")
        self.assertEqual((made["brain"], made["model"], made["context"]), ("poet", "haiku", "# Brief\n\nOnly haikus: é\n"))
        self.assertTrue(os.path.samefile(made["dir"], self.work / "poems"))
        self.assertEqual(self.memory("brains", "get", "poet")["description"], "Haikus")

        self.assertEqual(self.ok("brains", "configure", "--file", "files/poet.yaml")["version"], 1)  # nothing changed
        self.write("files/brief.md", "@Shorter")  # text, not another file
        self.write("files/poet.yaml", "name: poet\ndescription: Poems\ncontext-file: brief.md\n")
        changed = self.ok("brains", "configure", "--file=files/poet.yaml")
        self.assertEqual((changed["version"], changed["model"], changed["dir"], changed["context"]), (2, "haiku", made["dir"], "@Shorter"))
        self.assertEqual(self.memory("brains", "get", "poet")["description"], "Poems")

        self.write("files/poet.yaml", "name: poet\nmodel: opus\ncontext:\n")
        changed = self.ok("brains", "configure", "--file", "files/poet.yaml", "--model", "sonnet")
        self.assertEqual((changed["model"], changed["context"]), ("sonnet", None))
        self.assertEqual(self.ok("brains", "create", "--name", "critic", "--file", "files/poet.yaml", "--dir", ".")["brain"], "critic")

    def test_the_output_folder(self):
        default = Path(self.env["SWARM_ARR_HOME"]) / "output/poet"
        self.assertEqual(Path(self.poet()["output"]), default)
        self.assertFalse(default.exists())
        agent = self.start("hello")
        self.until(agent, state="idle")
        self.assertTrue(default.is_dir())
        started = self.log(agent)[0]
        self.assertIn(str(default), started["instructions"])
        rule = "/" + default.as_posix() if os.name != "nt" else f"//{default.drive[0].lower()}{default.as_posix()[2:]}"
        self.assertIn(f"Edit({rule}/**)", started["args"])

        self.write("files/poet.yaml", "name: poet\noutput: ../books\n")
        self.assertEqual(Path(self.ok("brains", "configure", "--file", "files/poet.yaml")["output"]), self.work / "books")
        self.until(self.start("hello"), state="idle")
        self.assertTrue((self.work / "books").is_dir())
        self.assertEqual(Path(self.ok("brains", "configure", "--name", "poet", "--output", "here")["output"]), self.work / "here")
        self.assertEqual(Path(self.ok("brains", "configure", "--name", "poet", "--output=")["output"]), default)

    def test_shared_memory(self):
        self.assertEqual(self.poet()["shared"], [])
        self.write("critic.yaml", "name: critic\nmodel: haiku\ndir: .\nshared: [poems, letters]\n")
        self.assertEqual(self.ok("brains", "create", "--file", "critic.yaml")["shared"], ["poems", "letters"])
        self.memory("structures", "create", "poems", "verse", "--field", "Title:Text")
        self.assertEqual(self.ok("brains", "configure", "--name", "poet", "--shared", "poems, poems")["shared"], ["poems"])
        agent = self.start("hello")
        self.until(agent, state="idle")
        started = self.log(agent)[0]
        self.assertIn("poems, when you started: Poems", started["instructions"])
        self.assertIn("- verse (0 records)", started["instructions"])
        allowed = " ".join(started["args"])
        self.assertIn("records create poems *)", allowed)
        self.assertNotIn("letters", allowed)
        self.assertEqual(self.ok("brains", "configure", "--name", "poet", "--shared=")["shared"], [])
        self.refused("brains", "configure", "--name", "poet", "--shared", "poet")
        for wrong in ("Not-Valid", "poems/", "a/b/c", "poet/verse"):
            self.refused("brains", "configure", "--name", "poet", "--shared", wrong)

    def test_sharing_one_structure(self):
        self.memory("brains", "create", "post")
        self.memory("structures", "create", "post", "letter", "--field", "Body:Text")
        self.memory("structures", "create", "post", "secret", "--field", "Hush:Text")
        self.assertEqual(self.poet("--shared", "post/letter")["shared"], ["post/letter"])
        agent = self.start("hello")
        self.until(agent, state="idle")
        started = self.log(agent)[0]
        self.assertIn("post letter, when you started: \n- letter (0 records)\n    body: Text", started["instructions"])
        self.assertNotIn("hush", started["instructions"])
        allowed = [a for a in started["args"] if " post" in a and a.endswith(" *)")]
        self.assertEqual(len(allowed), 8)
        self.assertTrue(all(a.endswith(" post letter *)") for a in allowed), allowed)
        self.assertEqual(self.ok("brains", "configure", "--name", "poet", "--shared", "post/letter post")["shared"], ["post"])
        self.ok("brains", "configure", "--name", "poet", "--shared", "post/missing")
        self.assertIn("missing", self.refused("agents", "start", "--brain", "poet", "--prompt", "hello")[0]["message"])

    def test_mail(self):
        self.poet()
        self.poet(name="critic")
        self.poet(name="editor")
        sent = self.ok("mail", "send", "critic", "--to", "poet", "--summary", "Rain is overdone", "--detail", "Three of five are about rain.")
        thread = sent["thread"]
        self.assertEqual(sent["between"], ["critic", "poet"])
        self.assertEqual(self.ok("mail", "inbox", "critic"), [])
        [entry] = self.ok("mail", "inbox", "poet")
        self.assertEqual((entry["thread"], entry["with"], entry["unread"], entry["last"]["summary"]), (thread, "critic", 1, "Rain is overdone"))
        self.assertNotIn("Three of five", json.dumps(entry))
        peeked = self.ok("mail", "read", "poet", thread, "--peek")
        self.assertEqual([(m["detail"], m["new"]) for m in peeked["messages"]], [("Three of five are about rain.", True)])
        self.assertEqual(len(self.ok("mail", "inbox", "poet")), 1)
        self.ok("mail", "read", "poet", thread)
        self.assertEqual(self.ok("mail", "inbox", "poet"), [])
        self.assertEqual(len(self.ok("mail", "inbox", "poet", "--all")), 1)
        replied = self.ok("mail", "reply", "poet", thread, "--summary", "Fair: I'll swap two")
        self.assertEqual([m["from"] for m in replied["messages"]], ["critic", "poet"])
        [entry] = self.ok("mail", "inbox", "critic")
        self.assertEqual((entry["messages"], entry["unread"], entry["last"]["from"]), (2, 1, "poet"))
        self.refused("mail", "reply", "editor", thread, "--summary", "Me too")
        self.refused("mail", "read", "editor", thread)
        self.refused("mail", "send", "poet", "--to", "nobody", "--summary", "hi")
        self.refused("mail", "send", "poet", "--to", "poet", "--summary", "hi")
        self.refused("mail", "send", "poet", "--to", "critic", "--summary", "two\nlines")
        self.refused("mail", "send", "poet", "--to", "critic", code=2)
        self.refused("mail", "read", "poet", 99)

    def test_mail_wait(self):
        self.poet()
        self.poet(name="critic")
        began = time.monotonic()
        self.assertEqual(self.ok("mail", "wait", "poet", "--timeout", "1"), [])
        self.assertGreater(time.monotonic() - began, 0.9)
        with ThreadPoolExecutor() as pool:
            waiting = pool.submit(self.ok, "mail", "wait", "poet", "--timeout=60")
            time.sleep(1.5)
            self.assertFalse(waiting.done())
            self.ok("mail", "send", "critic", "--to", "poet", "--summary", "Wake up")
            self.assertEqual([e["summary"] for e in waiting.result(timeout=10)], ["Wake up"])
        self.refused("mail", "wait", "nobody", "--timeout", "1")
        self.refused("mail", "wait", "poet", "--timeout", "soon", code=2)

    def test_mail_reaches_running_agents(self):
        self.poet()
        self.poet(name="critic")
        first = self.ok("mail", "send", "critic", "--to", "poet", "--summary", "Before you started")["thread"]
        go = self.work / "go"
        agent = self.start("hello", f"wait {go}", "report after")
        self.until(agent, state="working")
        started = self.log(agent)[0]
        self.assertIn("mail send poet --to OTHER", started["instructions"])
        self.assertIn("The other brains are: critic.", started["instructions"])
        self.assertIn("mail reply poet *)", " ".join(started["args"]))
        second = self.ok("mail", "send", "critic", "--to", "poet", "--summary", "While you worked")["thread"]
        self.ok("agents", "signal", "note", "--message", "hello")
        go.touch()
        self.until(agent, state="idle", status="after")
        told = self.told(agent)
        self.assertEqual([by for by, _ in told], ["UserPromptSubmit", "PreToolUse"])
        self.assertIn(f"- thread {first} from critic: Before you started", told[0][1])
        self.assertTrue(told[1][1].startswith(f"Message from tester: hello\n\nNew mail for poet:\n- thread {second} from critic: While you worked"), told[1][1])
        self.assertNotIn("Before", told[1][1])

    def test_files_that_are_wrong(self):
        for text in ("modle: x", "context: x\ncontext-file: y.md", "context-file: missing.md", "context-file:", "model: [a]", "just text", "", "a: b: c"):
            self.write("bad.yaml", text)
            self.refused("brains", "create", "--name", "poet", "--file", "bad.yaml", code=2)
        self.refused("brains", "create", "--file", "missing.yaml", code=2)
        self.assertEqual(self.ok("brains", "list"), [])

    def test_without_a_name_it_shows_the_help(self):
        self.write("nameless.yaml", "model: haiku\ndir: .\n")
        for args in (["create"], ["create", "--file", "nameless.yaml"], ["configure", "--model", "x"], ["get"], ["get", "--name="], ["forget"], ["history"]):
            done = self.run_cli("brains", *args)
            self.assertEqual(done.returncode, 2, args)
            self.assertIn(f"brains {args[0]} --name <brain>", done.stdout)
            self.assertIn("needs --name", json.loads(done.stderr)["errors"][0]["message"])
        self.assertIn("agents start --brain <brain>", self.run_cli("agents", "start", "--prompt", "x").stdout)

    # --- agents ---

    def test_an_agent_from_start_to_finish(self):
        self.poet("--context", "Only haikus: é")
        go = self.work / "go"
        agent = self.start(f"wait {go}1", "hello", f"wait {go}2", "report writing “three”", f"wait {go}3")
        self.assertEqual(self.ok("agents", "get", agent)["state"], "starting")
        Path(f"{go}1").touch()
        self.until(agent, state="working", status=None)
        Path(f"{go}2").touch()
        self.assertIsNotNone(self.until(agent, state="working", status="writing “three”")["lastActive"])
        Path(f"{go}3").touch()
        self.until(agent, state="idle", status="writing “three”")
        self.assertEqual([(a["agent"], a["state"]) for a in self.ok("agents", "list")], [(agent, "idle")])
        self.ok("agents", "signal", "stop", "--agent", agent)
        self.assertEqual(self.ok("agents", "get", agent)["state"], "stopped")
        self.assertEqual(self.ok("agents", "list"), [])
        self.assertEqual(len(self.ok("agents", "list", "--all")), 1)
        self.assertEqual([h["state"] for h in self.ok("agents", "history", agent) if "state" in h], ["starting", "greeted", "stopped"])

        started = self.log(agent)[0]
        self.assertTrue(os.path.samefile(started["cwd"], self.work))
        self.assertEqual(started["args"][started["args"].index("--model") + 1], "haiku")
        self.assertEqual(started["actor"], f"poet (agent {agent})")
        self.assertIn(f"poet (agent {agent})", [h["by"] for h in self.ok("agents", "history", agent)])
        self.assertIn('The brain "poet" is your permanent memory', started["instructions"])
        self.assertIn("Only haikus: é", started["instructions"])
        self.assertIn("records create", started["instructions"])

    def test_the_instructions_say_what_the_memory_holds(self):
        self.poet()
        self.memory("structures", "create", "poet", "haiku", "--field", json.dumps({"name": "First line", "type": "Text", "required": True}))
        agent = self.start("hello")
        self.until(agent, state="idle")
        self.assertIn("- haiku (0 records)\n    first-line: Text, required", self.log(agent)[0]["instructions"])

    def test_the_passphrase_is_secret_and_checked(self):
        self.poet()
        agent = self.start("report too early", "badhello", "hello", "badhello")
        self.until(agent, state="idle")
        self.assertEqual([m["exit"] for m in self.log(agent) if m["type"] == "ran"], [1, 1, 0, 1])
        shown = json.dumps([self.ok("agents", "get", agent), self.ok("agents", "list", "--all"), self.ok("agents", "history", agent)])
        self.assertNotIn("passphrase", shown.lower())

    def test_other_ways_it_can_go(self):
        self.poet()
        self.until(self.start("report x"), state="silent")
        self.until(self.start("hello", "exit"), state="ended")
        answer = self.work / "answer"
        asking = self.start("hello", f"ask {answer}")
        self.until(asking, state="waiting", waitingFor="permission prompt")
        answer.touch()
        self.until(asking, state="idle", waitingFor=None)

    def test_an_agent_that_cannot_be_started_has_failed(self):
        self.poet()
        (self.work / "untrusted").touch()
        error = self.refused("agents", "start", "--brain", "poet", "--prompt", "hello")[0]
        self.assertIn("Workspace not trusted", error["message"])
        (failed,) = self.ok("agents", "list", "--all")
        self.assertEqual(failed["state"], "failed")
        self.assertIn("Workspace not trusted", self.ok("agents", "get", failed["agent"])["problem"])
        self.refused("agents", "attach", "--agent", failed["agent"])

    def test_an_agent_not_listed_yet_is_starting(self):
        self.poet()
        (self.work / "unlisted").touch()
        started = self.ok("agents", "start", "--brain", "poet", "--prompt", "hello")
        self.assertEqual(started["state"], "starting")
        self.assertEqual([a["agent"] for a in self.ok("agents", "list")], [started["agent"]])

    def test_an_agent_listed_without_a_process_yet_is_starting(self):
        self.poet()
        (self.work / "pidless").touch()
        started = self.ok("agents", "start", "--brain", "poet", "--prompt", "hello")
        self.assertEqual(started["state"], "starting")
        self.assertEqual([(a["agent"], a["state"]) for a in self.ok("agents", "list")], [(started["agent"], "starting")])

    def attach(self, *args, typed=""):
        return self.run_cli("agents", "attach", *args, stdin=typed)

    def test_attach_opens_the_session(self):
        self.poet()
        first = self.start("hello")
        self.until(first, state="idle")
        done = self.attach("--brain", "poet", typed="report from the terminal")
        self.assertEqual((done.returncode, done.stdout.strip()), (0, "attached to " + self.ok("agents", "get", first)["session"]))
        self.until(first, state="idle", status="from the terminal")

        second = self.start("hello")
        error = json.loads(self.attach("--brain", "poet").stderr)["errors"][0]
        self.assertEqual(error["rule"], "ambiguous")
        self.assertIn(f"{first}, {second}", error["message"])
        self.assertIn("attached to", self.attach("--agent", second).stdout)
        self.ok("agents", "signal", "stop")
        self.refused("agents", "attach", "--brain", "poet")
        self.refused("agents", "attach", "--agent", first)
        self.refused("agents", "attach", "--brain", "nobody")
        self.assertIn("agents attach", self.run_cli("agents", "attach", "--help").stdout)
        self.refused("agents", "attach", code=2)

    def test_pause_and_resume_everyone(self):
        self.poet()
        self.poet(name="critic")
        go = self.work / "go"
        agents = [self.start("hello", f"wait {go}", "report after", brain=b) for b in ("poet", "critic")]
        for agent in agents:
            self.until(agent, state="working")
        self.assertEqual(self.ok("agents", "signal", "pause", "--message", "Hold on")["agents"], agents)
        for agent in agents:
            self.until(agent, state="pausing")
        go.touch()
        for agent in agents:
            self.until(agent, state="paused")
        time.sleep(1.5)
        for agent in agents:
            self.assertIsNone(self.ok("agents", "get", agent)["status"])
        self.ok("agents", "signal", "resume")
        for agent in agents:
            self.until(agent, state="idle", status="after")
            self.assertEqual(self.told(agent), [("PreToolUse", "Message from tester: Hold on")])

    def test_messages_reach_an_agent_that_makes_no_more_calls(self):
        self.poet()
        go = self.work / "go"
        agent = self.start("hello", f"wait {go}")
        self.until(agent, state="working")
        self.ok("agents", "signal", "note", "--message", "at the end")
        go.touch()
        self.until(agent, state="idle")
        self.ok("agents", "signal", "note", "--message", "while idle")
        self.assertEqual(self.ok("agents", "get", agent)["untold"], "Message from tester: while idle")
        self.attach("--agent", agent, typed="report woken")
        self.until(agent, state="idle", status="woken", untold=None)
        self.assertEqual(self.told(agent), [("Stop", "Message from tester: at the end"), ("UserPromptSubmit", "Message from tester: while idle")])

    def test_signals_to_some(self):
        self.poet()
        self.poet(name="critic")
        go = self.work / "go"
        first, second = [self.start("hello", f"wait {go}", "report after", brain=b) for b in ("poet", "critic")]
        for agent in (first, second):
            self.until(agent, state="working")
        self.assertEqual(self.ok("agents", "signal", "stop", "--agent", first)["agents"], [first])
        self.ok("agents", "signal", "note", "--brain", "critic", "--message", "one")
        self.ok("agents", "signal", "note", "--brain", "critic", "--message", "two")
        go.touch()
        self.until(second, state="idle", status="after")
        self.assertEqual(self.told(second), [("PreToolUse", "Message from tester: one\nMessage from tester: two")])
        self.assertEqual(self.refused("agents", "signal", "pause", "--agent", first)[0]["rule"], "not-found")
        self.refused("agents", "signal", "dance", code=2)
        self.refused("agents", "signal", "note", code=2)
        self.refused("agents", "signal", "stop", "--message", "bye", code=2)
        self.assertEqual(self.ok("agents", "signal", "stop")["agents"], [second])
        self.assertEqual(self.ok("agents", "signal", "pause")["agents"], [])

    def test_a_paused_agent_can_be_stopped(self):
        self.poet()
        go = self.work / "go"
        agent = self.start("hello", f"wait {go}", "report never")
        self.until(agent, state="working")
        self.ok("agents", "signal", "pause")
        go.touch()
        self.until(agent, state="paused")
        self.ok("agents", "signal", "stop")
        self.assertIsNone(self.until(agent, state="stopped")["status"])

    def test_agents_outlive_the_server(self):
        self.poet()
        go = self.work / "go"
        agent = self.start("hello", f"wait {go}", "report after")
        self.until(agent, state="working")
        self.ok("stop")
        go.touch()
        self.until(agent, state="idle", status="after")

    def test_prompt_and_message_from_files(self):
        self.poet()
        go = self.work / "go"
        (self.work / "task.md").write_text(f"hello\nwait {go}\nreport after", encoding="utf-8")
        (self.work / "message.md").write_text("Hold on", encoding="utf-8")
        agent = self.ok("agents", "start", "--brain", "poet", "--prompt-file", "task.md")["agent"]
        self.until(agent, state="working")
        self.ok("agents", "signal", "note", "--message-file", "message.md")
        go.touch()
        self.until(agent, state="idle", status="after")
        self.assertEqual(self.told(agent), [("PreToolUse", "Message from tester: Hold on")])

    def test_watch(self):
        self.poet()
        go = self.work / "go"
        agent = self.start("hello", "report busy", f"wait {go}")
        self.until(agent, status="busy")
        watch = subprocess.Popen([str(CLI), "watch"], env=self.env, stdout=subprocess.PIPE, encoding="utf-8")
        try:
            self.assertEqual(watch.stdout.readline().split(), ["agent", "brain", "model", "state", "status"])
            self.assertEqual(watch.stdout.readline().split(), [str(agent), "poet", "haiku", "working", "busy"])
            self.ok("agents", "signal", "stop")
            self.assertEqual(watch.stdout.readline().strip(), "no agents are running")
        finally:
            watch.kill()
            watch.communicate()

    # --- the server ---

    def test_the_server_starts_and_stops_by_itself(self):
        testing.configure(self.env, idleSeconds=2)
        self.assertFalse(self.ok("status")["running"])
        self.poet()
        self.assertTrue(self.ok("status")["running"])
        deadline = time.monotonic() + 15
        while self.ok("status")["running"]:
            self.assertLess(time.monotonic(), deadline, "still running")
            time.sleep(0.2)
        self.assertEqual(self.ok("brains", "get", "--name", "poet")["model"], "haiku")

    def test_many_at_once_from_nothing(self):
        with ThreadPoolExecutor(8) as pool:
            list(pool.map(lambda i: self.poet(name=f"b{i}"), range(8)))
        self.assertEqual([(b["brain"], b["version"]) for b in self.ok("brains", "list")], [(f"b{i}", 1) for i in range(8)])

    def test_yaml_is_the_default_and_help_hides_internals(self):
        self.poet("--context", "one\ntwo")
        del self.env["SWARM_ARR_FORMAT"]
        shown = self.run_cli("brains", "get", "--name", "poet").stdout
        self.assertIn("brain: poet\nconnector: claude\nmodel: haiku\n", shown)
        self.assertIn("context: |-\n  one\n  two\n", shown)
        help_text = self.run_cli("--help").stdout
        self.assertIn("agents signal <signal>", help_text)
        self.assertNotIn("claim", help_text)


if __name__ == "__main__":
    unittest.main()
