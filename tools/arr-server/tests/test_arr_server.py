"""
Drives the server that build.py built, through the CLIs and over HTTP, each test with its own folders and ports. Agents
are played by swarm-arr's fake_claude.py. It doesn't build, or touch dist/.
"""

import json
import os
import subprocess
import sys
import tempfile
import time
import unittest
import urllib.error
import urllib.request
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(TOOLS))
import testing  # noqa: E402

SERVER = testing.built("arr-server")
MEMORY = testing.built("rememb-arr")
SWARM = testing.built("swarm-arr")
FAKE_CLAUDE = TOOLS / "swarm-arr/tests/fake_claude.py"


class ServerTest(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(folder.cleanup)
        self.root = root = Path(folder.name).resolve()
        (root / "work").mkdir()
        self.env = testing.isolated(root) | {
            "REMEMB_ARR_FORMAT": "json", "SWARM_ARR_FORMAT": "json", "REMEMB_ARR_ACTOR": "tester", "SWARM_ARR_ACTOR": "tester",
            "SWARM_ARR_CLAUDE": json.dumps([sys.executable, "-B", str(FAKE_CLAUDE)]), "FAKE_CLAUDE": str(root / "claude"),
        }
        self.url = testing.url(self.env)
        self.addCleanup(self.stop_everything)  # runs before the folder is removed

    def stop_everything(self):
        if self.ok(MEMORY, "status")["running"]:
            self.call(SWARM, "agents", "signal", "stop")
            self.call(MEMORY, "stop")

    def call(self, program, *args, env=None):
        return subprocess.run([str(program), *map(str, args)], env=env or self.env, cwd=self.root / "work", capture_output=True, encoding="utf-8")

    def ok(self, program, *args, env=None):
        done = self.call(program, *args, env=env)
        self.assertEqual(done.returncode, 0, done.stderr)
        return json.loads(done.stdout)

    def refused(self, program, *args, code=1, env=None):
        done = self.call(program, *args, env=env)
        self.assertEqual(done.returncode, code, done.stdout + done.stderr)
        return json.loads(done.stderr)["errors"]

    def post(self, path, body, kind="application/json", url=None):
        request = urllib.request.Request((url or self.url) + path, body if isinstance(body, bytes) else json.dumps(body).encode(), {"Content-Type": kind})
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.loads(response.read())

    def status_of(self, request):
        with self.assertRaises(urllib.error.HTTPError) as refused:
            urllib.request.urlopen(request, timeout=30)
        refused.exception.close()
        return refused.exception.code

    def ask(self, text, **variables):
        return self.post("graphql", {"query": text, "variables": variables})

    # --- one server for both ---

    def test_both_tools_share_one_server(self):
        self.ok(MEMORY, "brains", "create", "notes")
        self.ok(SWARM, "brains", "create", "--name", "poet", "--model", "haiku", "--dir", ".")
        status = self.ok(SWARM, "status")
        self.assertEqual(status["pid"], self.ok(MEMORY, "status")["pid"])
        self.assertEqual((status["running"], status["url"], status["dev"]), (True, self.url, False))
        self.assertEqual(status["homes"], {"arr-server": self.env["ARR_SERVER_HOME"], "rememb-arr": self.env["REMEMB_ARR_HOME"], "swarm-arr": self.env["SWARM_ARR_HOME"]})
        self.assertEqual(sorted(status["builds"]), ["rememb-arr", "swarm-arr"])
        self.assertEqual([b["slug"] for b in self.ok(MEMORY, "brains", "list")], ["notes", "poet"])  # the swarm made poet's memory
        self.assertEqual(self.ok(SWARM, "stop"), {"stopped": True})
        self.assertFalse(self.ok(MEMORY, "status")["running"])
        self.assertEqual(self.ok(MEMORY, "stop"), {"stopped": False})

    def test_one_server_per_folder(self):
        self.ok(MEMORY, "brains", "list")
        self.assertEqual(self.refused(SERVER)[0]["rule"], "server")

    def test_it_can_be_run_by_hand(self):
        server = subprocess.Popen([str(SERVER)], env=self.env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, encoding="utf-8")
        self.addCleanup(server.communicate)
        self.assertIn(self.url, server.stdout.readline())
        self.assertEqual(self.ok(MEMORY, "status")["pid"], server.pid)
        self.assertEqual(json.loads(self.call(SERVER, "stop").stdout), {"stopped": True})
        self.assertEqual(server.wait(30), 0)
        self.refused(SERVER, "--port", "nope", code=2)

    # --- where it is ---

    def test_the_server_option(self):
        elsewhere = testing.free_port()
        testing.configure(self.env, port=elsewhere)  # what it would use, if not told
        given = ("--server", self.url)
        self.addCleanup(self.call, MEMORY, "stop", *given)
        self.assertEqual(self.ok(MEMORY, "brains", "list", *given), [])  # starts it at the URL given
        self.assertEqual(self.ok(MEMORY, "status", *given)["url"], self.url)
        self.assertEqual(self.ok(MEMORY, "status")["running"], False)  # not where the settings say
        self.assertEqual(self.refused(MEMORY, "brains", "list")[0]["message"], f"the server for {self.env['ARR_SERVER_HOME']} is at {self.url}, not http://localhost:{elsewhere}/")
        self.assertEqual(self.ok(MEMORY, "brains", "list", env=self.env | {"ARR_SERVER": self.url}), [])
        self.assertEqual(self.refused(MEMORY, "brains", "list", "--server", "nonsense", code=2)[0]["rule"], "usage")
        unreachable = self.refused(MEMORY, "brains", "list", "--server", "http://nowhere.invalid:7744/")[0]
        self.assertEqual(unreachable["rule"], "server")
        self.assertIn("can't reach the server at http://nowhere.invalid:7744/", unreachable["message"])
        self.ok(MEMORY, "stop", *given)

    def test_dev_has_folders_and_ports_of_its_own(self):
        plain = {k: v for k, v in self.env.items() if not k.endswith("_HOME")}
        home = Path.home()
        real = self.ok(SERVER, "where", env=plain)
        dev = self.ok(SERVER, "where", "--dev", env=plain)
        self.assertEqual(real["homes"], {name: str(home / f".{name}") for name in ("arr-server", "rememb-arr", "swarm-arr")})
        self.assertEqual(dev["homes"], {name: str(home / f".{name}-dev") for name in ("arr-server", "rememb-arr", "swarm-arr")})
        self.assertEqual((real["dev"], dev["dev"]), (False, True))
        self.assertEqual(self.ok(SERVER, "where", env=plain | {"ARR_DEV": "1"})["homes"], dev["homes"])
        self.assertEqual(self.ok(MEMORY, "status", "--dev", env=plain)["url"], dev["url"])  # doesn't start one
        self.assertNotEqual(real["url"], dev["url"])

    def test_settings(self):
        path = Path(self.env["ARR_SERVER_HOME"]) / "settings.json"
        path.write_text("{nope", encoding="utf-8")
        self.assertIn("settings.json is wrong", self.refused(MEMORY, "brains", "list")[0]["message"])
        path.write_text('{"colour": "red"}', encoding="utf-8")
        self.assertIn("unknown setting 'colour'", self.refused(MEMORY, "brains", "list")[0]["message"])
        path.unlink()
        self.assertEqual(self.ok(MEMORY, "status")["url"], "http://localhost:7744/")  # the default

    def test_idle_time_is_a_setting(self):
        testing.configure(self.env, idleSeconds=0)  # never
        self.ok(MEMORY, "brains", "list")
        time.sleep(3)
        self.assertTrue(self.ok(MEMORY, "status")["running"])
        testing.configure(self.env, idleSeconds=1)  # applies at once
        deadline = time.monotonic() + 15
        while self.ok(MEMORY, "status")["running"]:
            self.assertLess(time.monotonic(), deadline, "still running")
            time.sleep(0.2)

    # --- over HTTP ---

    def test_api(self):
        self.ok(MEMORY, "brains", "list")  # starts it
        self.assertEqual(self.post("api/rememb-arr", {"args": ["brains", "list"], "actor": "tester"}), {"exit": 0, "body": [], "again": False, "stale": False})
        refused = self.post("api/rememb-arr", {"args": ["records", "get", "x"]})
        self.assertEqual((refused["exit"], refused["body"][0]["rule"]), (2, "usage"))
        stale = self.post("api/swarm-arr", {"args": ["brains", "list"], "build": "another"})
        self.assertEqual((stale["exit"], stale["stale"]), (1, True))
        for request, status in (
            (urllib.request.Request(self.url + "api/rememb-arr", b'{"args": []}', {"Content-Type": "text/plain"}), 415),
            (urllib.request.Request(self.url + "api/rememb-arr"), 415),
            (urllib.request.Request(self.url + "api/stop", b"{}", {"Content-Type": "text/plain"}), 415),
            (urllib.request.Request(self.url + "api/nothing", b"{}", {"Content-Type": "application/json"}), 404),
            (urllib.request.Request(self.url + "api/rememb-arr", b"not json", {"Content-Type": "application/json"}), 400),
            (urllib.request.Request(self.url + "elsewhere"), 404),
        ):
            self.assertEqual(self.status_of(request), status)
        # Not for a page that reached it by another name; the system may refuse it before the server sees it.
        self.assertIn(self.status_of(urllib.request.Request(self.url + "api/status", headers={"Host": "evil.example"})), (400, 403))

    def test_graphql_about_agents_and_memories(self):
        for args in (
            ("brains", "create", "post"),
            ("structures", "create", "post", "person", "--field", "Name:Text:required"),
            ("structures", "create", "post", "letter", "--field", "Subject:Text", "--field", "Pages:Int", "--field", "Sent:Bool",
             "--field", "From:Reference:person", "--field", "Copied-To:References:person"),
            ("structures", "create", "post", "secret", "--field", "Hush:Text"),
            ("records", "create", "post", "person", "--set", "name=Ann"),
            ("records", "create", "post", "person", "--set", "name=Bob"),
            ("records", "create", "post", "letter", "--set", "subject=Rain again", "--set", "pages=3", "--set", "sent=true", "--set", "from=@Ann", "--set", "copied-to=@Ann,@Bob"),
            ("records", "create", "post", "letter", "--set", "subject=Sunshine", "--set", "pages=1"),
        ):
            self.ok(MEMORY, *args)
        self.ok(SWARM, "brains", "create", "--name", "poet", "--model", "haiku", "--dir", ".", "--shared", "post/letter")
        agent = self.ok(SWARM, "agents", "start", "--brain", "poet", "--prompt", "hello\nreport Reading the post")["agent"]
        deadline = time.monotonic() + 30
        while (found := self.ok(SWARM, "agents", "get", agent))["state"] != "idle":
            self.assertLess(time.monotonic(), deadline, found)
            time.sleep(0.1)

        answer = self.ask("{ agents { agent brain state status shared memories { name field structures { slug field type fields { slug field type target } } } } }")
        self.assertNotIn("errors", answer)
        (seen,) = answer["data"]["agents"]
        self.assertEqual((seen["agent"], seen["brain"], seen["status"], seen["shared"]), (agent, "poet", "Reading the post", ["post/letter"]))
        mine, shared = seen["memories"]
        self.assertEqual(mine["name"], "poet")
        self.assertEqual([s["slug"] for s in shared["structures"]], ["letter"])  # only what it may use
        letter = shared["structures"][0]
        self.assertEqual(letter["type"], "Post_Letter")
        self.assertEqual([(f["field"], f["type"], f["target"]) for f in letter["fields"]],
                         [("subject", "Text", None), ("pages", "Int", None), ("sent", "Bool", None), ("from", "Reference", "person"), ("copiedTo", "References", "person")])

        found = self.ask("query($q: String) { post { letter(q: $q, sort: \"-pages\") { total records { id subject pages sent from { id name } copiedTo { name } updatedBy } } } }", q="rain")
        self.assertNotIn("errors", found)
        page = found["data"]["post"]["letter"]
        self.assertEqual(page["total"], 1)
        (rainy,) = page["records"]
        self.assertEqual((rainy["subject"], rainy["pages"], rainy["sent"], rainy["from"]["name"]), ("Rain again", 3, True, "Ann"))
        self.assertEqual([p["name"] for p in rainy["copiedTo"]], ["Ann", "Bob"])

        sorted_ = self.ask("{ post { letter(where: [\"pages[gte]=1\"], sort: \"pages\") { records { subject from { name } copiedTo { name } } } } }")["data"]["post"]["letter"]["records"]
        self.assertEqual([(r["subject"], r["from"], r["copiedTo"]) for r in sorted_], [("Sunshine", None, []), ("Rain again", {"name": "Ann"}, [{"name": "Ann"}, {"name": "Bob"}])])
        self.assertEqual(self.ask("{ memories { name } }")["data"]["memories"], [{"name": "poet"}, {"name": "post"}])
        self.assertIn("errors", self.ask("{ post { letter(where: [\"nonsense=1\"]) { total } } }"))
        self.assertIn("errors", self.ask("{ agents { password } }"))

    def test_graphql_refuses_what_it_should(self):
        self.ok(MEMORY, "brains", "list")
        self.assertEqual(self.ask("{ agents { agent } }")["data"]["agents"], [])
        for request, status in (
            (urllib.request.Request(self.url + "graphql", b'{"query": "{ agents { agent } }"}', {"Content-Type": "text/plain"}), 415),
            (urllib.request.Request(self.url + "graphql"), 415),
            (urllib.request.Request(self.url + "graphql", b"not json", {"Content-Type": "application/json"}), 400),
            (urllib.request.Request(self.url + "graphql", b"{}", {"Content-Type": "application/json"}), 400),
        ):
            self.assertEqual(self.status_of(request), status)


if __name__ == "__main__":
    unittest.main()
