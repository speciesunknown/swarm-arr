"""
Drives the arr-ui that build.py built, without a browser, each test with its own folders and ports. It doesn't build, or
touch dist/.
"""

import json
import subprocess
import sys
import tempfile
import unittest
import urllib.error
import urllib.request
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import testing  # noqa: E402

UI = testing.built("arr-ui")
MEMORY = testing.built("rememb-arr")


class UiTest(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(folder.cleanup)
        self.env = testing.isolated(folder.name) | {"REMEMB_ARR_FORMAT": "json"}
        self.addCleanup(subprocess.run, [str(MEMORY), "stop"], env=self.env, capture_output=True)  # runs before the folder is removed
        self.page = f"http://localhost:{json.loads((Path(self.env['ARR_SERVER_HOME']) / 'settings.json').read_text())['uiPort']}"

    def start(self, *args):
        ui = subprocess.Popen([str(UI), "--no-browser", *args], env=self.env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, encoding="utf-8")
        self.addCleanup(ui.communicate)
        self.addCleanup(ui.kill)
        return ui

    def get(self, path):
        with urllib.request.urlopen(self.page + path, timeout=30) as response:
            return response.read().decode()

    def ask(self, text):
        request = urllib.request.Request(self.page + "/graphql", json.dumps({"query": text}).encode(), {"Content-Type": "application/json"})
        with urllib.request.urlopen(request, timeout=60) as response:
            return json.loads(response.read())

    def test_serves_the_page_and_passes_questions_on(self):
        ui = self.start()
        self.assertEqual(ui.stdout.readline().strip(), f"arr-ui: {self.page}/ showing {testing.url(self.env)}, until Ctrl+C")
        self.assertIn('<div id="root">', self.get("/"))
        self.assertIn('<div id="root">', self.get("/a/route/of/its/own"))  # the page finds its own way
        self.assertEqual(json.loads(self.get("/ui.json")), {"server": testing.url(self.env), "dev": False})
        subprocess.run([str(MEMORY), "brains", "create", "notes"], env=self.env, capture_output=True)  # the server is started by now, or by this
        self.assertEqual(self.ask("{ memories { name } }"), {"data": {"memories": [{"name": "notes"}]}})
        self.assertTrue(json.loads(self.get("/api/status"))["running"])
        for request, status in (
            (urllib.request.Request(self.page + "/graphql", b'{"query": "{ agents { agent } }"}', {"Content-Type": "text/plain"}), 415),
            (urllib.request.Request(self.page + "/graphql"), 415),
            (urllib.request.Request(self.page + "/", b"", method="DELETE"), 405),
        ):
            with self.assertRaises(urllib.error.HTTPError) as refused:
                urllib.request.urlopen(request, timeout=30)
            refused.exception.close()
            self.assertEqual(refused.exception.code, status)

    def test_it_starts_the_server_when_asked(self):
        self.start().stdout.readline()
        subprocess.run([str(MEMORY), "stop"], env=self.env, capture_output=True)
        self.assertEqual(self.ask("{ memories { name } }"), {"data": {"memories": []}})

    def test_a_second_one_shows_the_first(self):
        self.start().stdout.readline()
        again = subprocess.run([str(UI), "--no-browser"], env=self.env, capture_output=True, encoding="utf-8", timeout=30)
        self.assertEqual((again.returncode, again.stdout.strip()), (0, f"arr-ui: already at {self.page}/"))

    def test_bad_arguments(self):
        for args in (["--port", "nope"], ["--port", "0"], ["--server", "nope"], ["--colour"]):
            done = subprocess.run([str(UI), *args], env=self.env, capture_output=True, encoding="utf-8", timeout=30)
            self.assertEqual(done.returncode, 2, args)
            self.assertEqual(json.loads(done.stderr)["errors"][0]["rule"], "usage")


if __name__ == "__main__":
    unittest.main()
