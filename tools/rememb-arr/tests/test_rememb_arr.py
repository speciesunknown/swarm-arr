"""
Drives the CLI that build.py built as a subprocess, each test in its own empty folder of brains.
It doesn't build, or touch dist/.
"""

import json
import sqlite3
import subprocess
import sys
import tempfile
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import testing  # noqa: E402

CLI = testing.built("rememb-arr")


class CliTest(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(folder.cleanup)
        self.home = Path(folder.name)
        self.env = testing.isolated(self.home) | {"REMEMB_ARR_HOME": folder.name, "REMEMB_ARR_FORMAT": "json", "REMEMB_ARR_ACTOR": "tester"}
        self.addCleanup(self.run_cli, "stop")  # runs before the folder is removed

    def run_cli(self, *args, stdin=None):
        return subprocess.run([str(CLI), *map(str, args)], env=self.env, capture_output=True, encoding="utf-8", input=stdin)

    def ok(self, *args, stdin=None):
        done = self.run_cli(*args, stdin=stdin)
        self.assertEqual(done.returncode, 0, done.stderr)
        return json.loads(done.stdout)

    def refused(self, *args, code=1):
        done = self.run_cli(*args)
        self.assertEqual(done.returncode, code, done.stdout + done.stderr)
        self.assertEqual(done.stdout, "")
        return json.loads(done.stderr)["errors"]

    def project(self):
        # note refers to task, which comes after it: order doesn't matter.
        return self.ok("brains", "create", "proj",
                       "--structure", "note=Body:Text:required,About:Reference:task,Related:References:task",
                       "--structure", "task=Title:Text:required,Points:Int:min=1:max=5,Done:Bool,Due:DateTime")

    def task(self, title, *more):
        return self.ok("records", "create", "proj", "task", "--set", f"title={title}", *more)["id"]


class Brains(CliTest):
    def test_create_with_several_structures(self):
        brain = self.project()
        self.assertEqual([s["slug"] for s in brain["structures"]], ["note", "task"])
        self.assertEqual(brain["structures"][0]["fields"][1]["target"], "task")
        self.task("One")
        self.assertEqual(self.ok("brains", "list")[0]["structures"], {"note": 0, "task": 1})

    def test_create_from_json_on_stdin(self):
        spec = {"name": "Café", "structures": [{"slug": "a", "fields": [{"name": "X", "type": "text", "description": "why"}]}]}
        brain = self.ok("brains", "create", "b", "--json", "-", stdin=json.dumps(spec, ensure_ascii=False))
        self.assertEqual(brain["name"], "Café")
        self.assertEqual(brain["structures"][0]["fields"][0]["description"], "why")

    def test_failed_create_leaves_nothing(self):
        self.refused("brains", "create", "b", "--structure", "a=X:Nope")
        self.refused("brains", "create", "b", "--structure", "a=X:Reference:missing")
        self.assertEqual(self.ok("brains", "list"), [])

    def test_existing_brain_is_not_overwritten(self):
        self.project()
        self.assertEqual(self.refused("brains", "create", "proj")[0]["rule"], "conflict")
        self.assertEqual(len(self.ok("structures", "list", "proj")), 2)

    def test_bad_names(self):
        for name in ("../evil", "Upper", "con", "a--b"):
            self.refused("brains", "create", name)
        self.refused("brains", "get", "missing")

    def test_update_and_delete(self):
        self.project()
        self.assertEqual(self.ok("brains", "update", "proj", "--description", "d")["description"], "d")
        self.assertEqual(self.refused("brains", "delete", "proj")[0]["rule"], "confirm")
        moved = self.ok("brains", "delete", "proj", "--yes")["movedTo"]
        self.assertTrue(Path(moved).exists())
        self.assertEqual(self.ok("brains", "list"), [])

    def test_an_unreadable_file_does_not_hide_other_brains(self):
        self.project()
        (self.home / "bad.db").write_text("not a database, but long enough to be looked at as one" * 10)
        listed = {b["slug"]: b for b in self.ok("brains", "list")}
        self.assertIn("error", listed["bad"])
        self.assertIn("structures", listed["proj"])


class Server(CliTest):
    def test_restarts_when_needed(self):
        self.project()
        self.assertEqual(self.ok("stop"), {"stopped": True})
        self.assertEqual(self.ok("stop"), {"stopped": False})
        self.assertEqual(len(self.ok("structures", "list", "proj")), 2)

    def test_stops_when_idle_and_starts_again(self):
        testing.configure(self.env, idleSeconds=2)
        self.project()
        first = self.ok("status")
        self.assertTrue(first["running"])
        deadline = time.monotonic() + 15
        while self.ok("status")["running"]:  # asking for the status mustn't keep it alive
            self.assertLess(time.monotonic(), deadline, "still running")
            time.sleep(0.2)
        self.task("One")
        self.assertNotEqual(self.ok("status")["pid"], first["pid"])

    def test_status_does_not_start_a_server(self):
        self.assertEqual(self.ok("status"), {"running": False, "url": testing.url(self.env)})
        self.assertEqual(self.ok("status"), {"running": False, "url": testing.url(self.env)})

    def test_one_server_per_folder(self):
        self.project()
        done = subprocess.run([str(testing.built("arr-server"))], env=self.env, capture_output=True, encoding="utf-8")
        self.assertEqual(done.returncode, 1)
        self.assertEqual(json.loads(done.stderr)["errors"][0]["rule"], "server")

    def test_json_files_are_read_from_the_callers_folder(self):
        self.project()
        (self.home / "task.json").write_text('{"title": "From a file"}', encoding="utf-8")
        done = subprocess.run([str(CLI), "records", "create", "proj", "task", "--json", "@task.json"], env=self.env, cwd=self.home, capture_output=True, encoding="utf-8")
        self.assertEqual(json.loads(done.stdout)["label"], "From a file", done.stderr)
        self.refused("records", "create", "proj", "task", "--json", "@missing.json", code=2)


class Structures(CliTest):
    def test_removed_field_is_hidden_and_its_slug_starts_empty(self):
        self.project()
        id_ = self.task("One", "--set", "points=3")
        patched = self.ok("structures", "patch", "proj", "task", "--remove-field", "points", "--add-field", "Points:Text")
        self.assertEqual(patched["version"], 2)
        self.assertIsNone(self.ok("records", "get", "proj", "task", id_)["values"]["points"])

    def test_patch_fields(self):
        self.project()
        patched = self.ok("structures", "patch", "proj", "task", "--slug", "job", "--name", "Job",
                          "--update-field", '{"slug": "due", "required": true, "order": -1, "name": "Deadline"}')
        self.assertEqual((patched["slug"], patched["name"]), ("job", "Job"))
        self.assertEqual((patched["fields"][0]["name"], patched["fields"][0]["required"]), ("Deadline", True))
        self.assertEqual(self.ok("structures", "get", "proj", "note")["fields"][1]["target"], "job")

    def test_a_failed_patch_changes_nothing(self):
        self.project()
        self.refused("structures", "patch", "proj", "task", "--remove-field", "points", "--add-field", "Title:Text")
        self.assertEqual(self.ok("structures", "get", "proj", "task")["version"], 1)

    def test_bad_fields(self):
        self.project()
        for spec in ("Id:Text", "X:Text:min=1", "X:Int:min=5:max=1", "X:Text:regex=(", "X:Text:email=1"):
            self.refused("structures", "create", "proj", "x", "--field", spec)
        for spec in ("X", "X:Reference", "X:Text:bogus", "X:Int:min=a"):
            self.refused("structures", "create", "proj", "x", "--field", spec, code=2)
        self.refused("structures", "create", "proj", "x")
        self.refused("structures", "create", "proj", "x", "--field", '{"name": "X", "type": "Text", "requird": true}')

    def test_delete(self):
        self.project()
        self.task("One")
        self.assertEqual(self.refused("structures", "delete", "proj", "task", "--yes")[0]["rule"], "in-use")
        self.ok("structures", "delete", "proj", "note")
        self.assertEqual(self.refused("structures", "delete", "proj", "task")[0]["rule"], "confirm")
        self.ok("structures", "delete", "proj", "task", "--yes")
        self.assertEqual(self.ok("structures", "create", "proj", "task", "--field", "X:Text")["records"], 0)


class Records(CliTest):
    def setUp(self):
        super().setUp()
        self.project()

    def test_crud_and_history(self):
        id_ = self.task("Café ☕", "--set", "points=3", "--set", "done=false", "--set", "due=2026-01-31T10:00:00+01:00")
        record = self.ok("records", "get", "proj", "task", id_)
        self.assertEqual(record["values"], {"title": "Café ☕", "points": 3, "done": False, "due": "2026-01-31T09:00:00.000000Z"})
        self.assertEqual((record["label"], record["version"], record["createdBy"]), ("Café ☕", 1, "tester"))

        updated = self.ok("records", "update", "proj", "task", id_, "--set", "done=true", "--unset", "points", "--by", "someone")
        self.assertEqual((updated["version"], updated["updatedBy"], updated["values"]["points"]), (2, "someone", None))
        self.assertEqual(self.ok("records", "update", "proj", "task", id_, "--set", "done=true")["version"], 2)  # no-op

        self.ok("records", "delete", "proj", "task", id_)
        self.assertEqual(self.refused("records", "get", "proj", "task", id_)[0]["rule"], "not-found")
        history = self.ok("records", "history", "proj", "task", id_)
        self.assertEqual([h["kind"] for h in history], ["Created", "Updated", "Deleted"])
        self.assertEqual(history[1]["changes"], [{"field": "points", "from": 3, "to": None}, {"field": "done", "from": False, "to": True}])
        self.assertGreater(self.task("Two"), id_)  # IDs are never reused

    def test_every_problem_is_reported(self):
        errors = self.refused("records", "create", "proj", "task", "--set", "points=9", "--set", "due=soon", "--set", "nope=1")
        self.assertEqual({(e["field"], e["rule"]) for e in errors},
                         {("title", "required"), ("points", "max"), ("due", "type"), ("nope", "unknown")})

    def test_json_types_are_checked(self):
        for values in ({"title": 1}, {"title": "x", "points": True}, {"title": "x", "points": 1.5}, {"title": "x", "done": "true"}, "x"):
            self.refused("records", "create", "proj", "task", "--json", json.dumps(values))

    def test_several_at_once_all_or_none(self):
        errors = self.refused("records", "create", "proj", "task", "--json", '[{"title": "a"}, {"title": ""}]')
        self.assertEqual(errors[0]["path"], "[1].values.title")
        self.assertEqual(self.ok("records", "list", "proj", "task")["total"], 0)
        self.assertEqual(len(self.ok("records", "create", "proj", "task", "--json", '[{"title": "a"}, {"title": "b"}]')), 2)

    def test_expected_version(self):
        id_ = self.task("One")
        self.ok("records", "update", "proj", "task", id_, "--set", "title=Two", "--version", 1)
        self.assertEqual(self.refused("records", "update", "proj", "task", id_, "--set", "title=Three", "--version", 1)[0]["rule"], "conflict")
        self.refused("records", "delete", "proj", "task", id_, "--version", 1)

    def test_references(self):
        one, two = self.task("One"), self.task("Two")
        note = self.ok("records", "create", "proj", "note", "--set", "body=b", "--set", "about=@one", "--set", f"related={two},@One")
        self.assertEqual((note["values"]["about"], note["values"]["related"]), (one, [two, one]))
        self.assertEqual(note["labels"], {"about": {str(one): "One"}, "related": {str(two): "Two", str(one): "One"}})
        for value in (999, note["id"], "@nobody", "x"):
            self.assertEqual(self.refused("records", "create", "proj", "note", "--set", "body=b", "--set", f"about={value}")[0]["rule"], "reference")
        self.assertEqual(self.refused("records", "delete", "proj", "task", two)[0]["rule"], "in-use")
        self.assertEqual(self.ok("records", "list", "proj", "note", "--where", f"related={two}")["total"], 1)
        self.ok("records", "update", "proj", "note", note["id"], "--set", "related=")
        self.ok("records", "delete", "proj", "task", two)

    def test_search(self):
        self.task("Write docs", "--set", "points=2", "--set", "due=2026-01-01")
        self.task("write tests", "--set", "points=5", "--set", "done=true")
        self.task("Ship")

        def titles(*args):
            return [r["label"] for r in self.ok("records", "search", "proj", "task", *args)["records"]]
        self.assertEqual(titles("--q", "WRITE"), ["Write docs", "write tests"])
        self.assertEqual(titles("--q", "s*"), ["Ship"])
        self.assertEqual(titles("--where", "title=write", "--where", "points[gt]=2"), ["write tests"])
        self.assertEqual(titles("--where", "points[in]=2,5", "--sort=-points"), ["write tests", "Write docs"])
        self.assertEqual(titles("--where", "points[null]=true"), ["Ship"])
        self.assertEqual(titles("--where", "done[ne]=true"), ["Write docs", "Ship"])
        self.assertEqual(titles("--where", "due[lt]=2026-02-01"), ["Write docs"])
        self.assertEqual(titles("--sort", "points"), ["Write docs", "write tests", "Ship"])
        self.assertEqual(titles("--sort=-points"), ["write tests", "Write docs", "Ship"])
        self.assertEqual(titles("--skip", 1, "--take", 1), ["write tests"])
        for bad in ("nope=1", "points=x", "title[gt]=a", "points[zz]=1"):
            self.refused("records", "list", "proj", "task", "--where", bad)

    def test_removed_fields_values_survive_an_update(self):
        id_ = self.task("One", "--set", "points=3")
        self.ok("structures", "patch", "proj", "task", "--remove-field", "points")
        self.ok("records", "update", "proj", "task", id_, "--set", "title=Two")
        self.ok("stop")  # so the file is closed
        db = sqlite3.connect(self.home / "proj.db")
        self.addCleanup(db.close)
        self.assertIn(3, json.loads(db.execute("SELECT vals FROM records WHERE id = ?", (id_,)).fetchone()[0]).values())

    def test_yaml(self):
        created = self.ok("records", "create", "proj", "task", "--yaml", "-", stdin="- title: Café\n  points: 2\n- title: |-\n    one\n    two\n  done: true\n")
        self.assertEqual([r["values"]["title"] for r in created], ["Café", "one\ntwo"])
        self.ok("records", "update", "proj", "task", created[0]["id"], "--yaml", "points: 3")
        shown = self.run_cli("records", "get", "proj", "task", created[0]["id"], "--format", "yaml").stdout
        self.assertIn("values:\n  title: Café\n  points: 3\n  done: null\n", shown)
        self.ok("brains", "create", "other", "--yaml", "structures:\n- slug: a\n  fields:\n  - {name: X, type: Text}")
        self.refused("records", "create", "proj", "task", "--yaml", "title: [", code=2)
        self.refused("records", "create", "proj", "task", "--yaml", "title: a", "--json", '{"title": "b"}', code=2)

    def test_tsv(self):
        self.task("One")
        rows = self.ok("records", "create", "proj", "note", "--tsv", "-", stdin="body\trelated\nfirst\t@One\na\\tb\t\n")
        self.assertEqual([(r["values"]["body"], r["values"]["related"]) for r in rows], [("first", [1]), ("a\tb", None)])
        listed = self.run_cli("records", "list", "proj", "note", "--format=tsv", "--take", 1)
        self.assertEqual(listed.stdout, "id\tversion\tbody\tabout\trelated\n2\t1\tfirst\t\t1\n")
        self.assertIn("1 of 2 records", listed.stderr)
        errors = self.refused("records", "create", "proj", "task", "--tsv", "title\tpoints\nok\t1\nbad\tx\n")
        self.assertEqual(errors[0]["path"], "[1].values.points")
        self.assertEqual(self.ok("records", "list", "proj", "task")["total"], 1)

    def test_yaml_is_the_default_and_the_environment_changes_it(self):
        self.assertEqual(self.ok("brains", "list")[0]["slug"], "proj")  # these tests ask for JSON
        del self.env["REMEMB_ARR_FORMAT"]
        self.assertTrue(self.run_cli("brains", "list").stdout.startswith("- slug: proj\n"))
        self.assertEqual(self.refused("records", "get", "proj", "task", 99)[0]["rule"], "not-found")  # problems stay JSON
        self.refused("brains", "list", "--format", "xml", code=2)

    def test_help_names_the_formats(self):
        for command in ([], ["records"], ["brains", "list"]):
            shown = self.run_cli(*command, "--help").stdout
            for text in ("--format yaml|json|tsv", "yaml  the default", "json  for scripts", "tsv   the shortest", "--yaml and --json", "--tsv "):
                self.assertIn(text, shown)

    def test_simultaneous_writers_lose_nothing(self):
        with ThreadPoolExecutor(8) as pool:
            ids = list(pool.map(lambda i: self.task(f"t{i}"), range(16)))
        self.assertEqual(len(set(ids)), 16)
        self.assertEqual(self.ok("records", "list", "proj", "task")["total"], 16)


if __name__ == "__main__":
    unittest.main()
