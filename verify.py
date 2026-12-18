"""Run the built app against a temporary SQLite database and test real HTTP."""
import concurrent.futures
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import time
import unittest
import urllib.error
import urllib.request
import uuid

ROOT = Path(__file__).resolve().parent


class ShiftTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(cls.temp.cleanup)
        cls.log = open(Path(cls.temp.name) / "server.log", "w", encoding="utf-8")
        cls.addClassCleanup(cls.log.close)
        cls.addClassCleanup(cls.stop_server)
        cls.start_server()

    @classmethod
    def start_server(cls):
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", 0))
            port = probe.getsockname()[1]
        cls.base = f"http://127.0.0.1:{port}"
        env = dict(os.environ, SHIFTLOG_DB=str(Path(cls.temp.name) / "test.db"))
        cls.process = subprocess.Popen(
            ["dotnet", str(ROOT / "bin/Release/net10.0/ShiftLog.dll"), "--urls", cls.base],
            cwd=ROOT, env=env, stdout=cls.log, stderr=subprocess.STDOUT,
        )
        deadline = time.monotonic() + 15
        while time.monotonic() < deadline:
            try:
                with urllib.request.urlopen(cls.base + "/health", timeout=1):
                    return
            except (OSError, urllib.error.URLError):
                if cls.process.poll() is not None:
                    break
                time.sleep(0.1)
        cls.stop_server()
        cls.log.flush()
        detail = (Path(cls.temp.name) / "server.log").read_text(encoding="utf-8")
        raise RuntimeError("Server did not start. Log:\n" + detail)

    @classmethod
    def stop_server(cls):
        if not hasattr(cls, "process") or cls.process.poll() is not None:
            return
        cls.process.terminate()
        try:
            cls.process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            cls.process.kill()
            cls.process.wait(timeout=5)

    def call(self, path, body=None):
        request = urllib.request.Request(
            self.base + path, data=None if body is None else json.dumps(body).encode(),
            headers={"Content-Type": "application/json"},
        )
        try:
            with urllib.request.urlopen(request, timeout=20) as response:
                return response.status, json.load(response)
        except urllib.error.HTTPError as error:
            return error.code, json.load(error)

    def worker(self):
        return "test-" + uuid.uuid4().hex

    def entry(self, worker, start="09:00", end="10:00", task="Demo"):
        return dict(worker=worker, task=task, start=f"2026-11-13T{start}:00Z", end=f"2026-11-13T{end}:00Z")

    def test_adjacency_and_summary(self):
        worker = self.worker()
        self.assertEqual(self.call("/api/entries", self.entry(worker))[0], 201)
        self.assertEqual(self.call("/api/entries", self.entry(worker, "10:00", "10:30"))[0], 201)
        self.assertEqual(self.call("/api/summary?worker=" + worker)[1], [{"task": "Demo", "minutes": 90}])
        self.assertEqual(len(self.call("/api/entries?worker=" + worker)[1]), 2)

    def test_overlap_and_retry_leave_one_row(self):
        worker = self.worker()
        body = self.entry(worker)
        self.assertEqual(self.call("/api/entries", body)[0], 201)
        for start, end in (("09:00", "10:00"), ("09:30", "10:30"), ("08:30", "10:30"), ("09:15", "09:45")):
            self.assertEqual(self.call("/api/entries", self.entry(worker, start, end))[0], 409)
        self.assertEqual(len(self.call("/api/entries?worker=" + worker)[1]), 1)

    def test_worker_isolation_and_normalization(self):
        worker = self.worker()
        self.assertEqual(self.call("/api/entries", self.entry(worker.upper()))[0], 201)
        self.assertEqual(self.call("/api/entries", self.entry(worker))[0], 409)
        self.assertEqual(self.call("/api/entries", self.entry(self.worker()))[0], 201)

    def test_parallel_overlaps(self):
        worker = self.worker()
        with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
            results = list(pool.map(lambda _: self.call("/api/entries", self.entry(worker))[0], range(8)))
        self.assertEqual(results.count(201), 1)
        self.assertEqual(results.count(409), 7)
        self.assertEqual(self.call("/api/summary?worker=" + worker)[1][0]["minutes"], 60)

    def test_invalid_inputs(self):
        worker = self.worker()
        for changes in (
            {"task": " "}, {"worker": "bad?id"}, {"end": "2026-11-13T08:00:00Z"},
            {"end": "2026-11-15T10:00:00Z"}, {"start": "2026-11-13T09:00:01Z"},
            {"start": "invalid"}, {"start": "0001-01-01T00:00:00Z"},
            {"start": "2026-11-13T09:00:00"},
        ):
            with self.subTest(changes=changes):
                self.assertEqual(self.call("/api/entries", self.entry(worker) | changes)[0], 400)
        self.assertEqual(self.call("/api/entries?worker=bad%3F")[0], 400)
        self.assertEqual(self.call("/api/entries?worker=" + worker)[1], [])

    def test_offsets_compare_absolute_time(self):
        worker = self.worker()
        body = self.entry(worker) | {"start": "2026-11-13T04:00:00-05:00", "end": "2026-11-13T05:00:00-05:00"}
        self.assertEqual(self.call("/api/entries", body)[0], 201)
        self.assertEqual(self.call("/api/entries", self.entry(worker))[0], 409)

    def test_parameterized_task_and_empty_summary(self):
        worker = self.worker()
        self.assertEqual(self.call("/api/summary?worker=" + worker)[1], [])
        task = "Demo 'task'; <script>"
        self.assertEqual(self.call("/api/entries", self.entry(worker, task=task))[0], 201)
        self.assertEqual(self.call("/api/summary?worker=" + worker)[1], [{"task": task, "minutes": 60}])

    def test_z_restart_persists(self):
        worker = self.worker()
        self.assertEqual(self.call("/api/entries", self.entry(worker))[0], 201)
        self.stop_server()
        self.start_server()
        self.assertEqual(self.call("/api/summary?worker=" + worker)[1], [{"task": "Demo", "minutes": 60}])


if __name__ == "__main__":
    unittest.main(verbosity=2)
