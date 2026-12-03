from contextlib import redirect_stderr, redirect_stdout
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from io import StringIO
import json
from pathlib import Path
import tempfile
from threading import Thread
import unittest
from unittest.mock import patch
from urllib.request import ProxyHandler, build_opener

import stream_translate as probe


class ProbeTests(unittest.TestCase):
    def test_advanced_prompt_and_direction(self):
        endpoint, direction, payload = probe.build_request(
            {"baseurl": "https://example.invalid/v1/", "model": "fixture"},
            "  系统分区\n", True,
        )
        self.assertEqual(endpoint, "https://example.invalid/v1/chat/completions")
        self.assertEqual(direction, "中 → 英")
        self.assertEqual(payload["model"], "fixture")
        self.assertEqual(payload["messages"][1], {"role": "user", "content": "系统分区"})
        self.assertTrue(payload["messages"][0]["content"].startswith("Translate to English."))
        self.assertIn('"terms"', payload["messages"][0]["content"])
        self.assertIn("middle-school learner", payload["messages"][0]["content"])
        self.assertEqual(payload["temperature"], 0)
        self.assertEqual(payload["response_format"], {"type": "json_object"})
        self.assertTrue(payload["stream"])
        self.assertEqual(payload["stream_options"], {"include_usage": True})
        _, direction, without_usage = probe.build_request({}, "System partition", False)
        self.assertEqual(direction, "英 → 中")
        self.assertIn("含义不确定", without_usage["messages"][0]["content"])
        self.assertNotIn("stream_options", without_usage)

    def test_saved_vocabulary_level_selects_the_desktop_prompt(self):
        for level, rule in [(0, "including everyday words"), (4, "technical abbreviations")]:
            with self.subTest(level=level):
                _, _, payload = probe.build_request({"termhighlightlevel": level}, "System partition", True)
                self.assertIn(rule, payload["messages"][0]["content"])

    def test_sse_events_and_usage_without_choices(self):
        lines = [
            b": keep-alive\r\n", b"\r\n",
            b'data: {"choices":[\r\n',
            b'data: {"delta":{"reasoning_content":"Analyze."}}]}\r\n', b"\r\n",
            b'data: {"choices":[{"delta":{"content":"{}"},"finish_reason":"stop"}]}\n', b"\n",
            b'data: {"choices":[],"usage":{"completion_tokens":12,"completion_tokens_details":{"reasoning_tokens":10}}}\n',
            b"\n", b"data: [DONE]\n", b"\n",
        ]
        output = StringIO()
        with redirect_stdout(output), patch.object(probe, "perf_counter", side_effect=[2.0, 4.0, 5.0, 6.0]):
            result = probe.read_stream(lines, started=1.0, key="")
            probe.show_statistics(result, started=1.0, finished=6.0)
        self.assertTrue(result.done)
        self.assertEqual(result.finish_reason, "stop")
        self.assertEqual(result.reasoning.first, 2.0)
        self.assertEqual(result.answer.first, 4.0)
        self.assertIn("端到端 TPS 2.40 token/s", output.getvalue())
        self.assertIn("输出流 TPS（首片到末片）6.00 token/s", output.getvalue())

    def test_missing_usage_does_not_report_a_rate(self):
        result = probe.StreamResult(answer=probe.ChunkTiming(first=2, last=4), done=True)
        output = StringIO()
        with redirect_stdout(output):
            probe.show_statistics(result, started=1, finished=5)
        self.assertIn("无法计算基于 token 的 TPS", output.getvalue())
        self.assertNotIn("token/s", output.getvalue())

    def test_one_authenticated_stream_request(self):
        received = []
        fake_key = "probe-fixture-only"
        frames = [
            {"choices": [{"delta": {"reasoning_content": "Working."}}]},
            {"choices": [{"delta": {"content": '{"text":"System partition",'}}]},
            {"choices": [{"delta": {"content": '"terms":[]}'}, "finish_reason": "stop"}]},
            {"choices": [], "usage": {"prompt_tokens": 35, "completion_tokens": 12}},
        ]

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_POST(self):
                payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                received.append((self.path, self.headers["Authorization"], payload))
                wire = "".join(f"data: {json.dumps(event)}\n\n" for event in frames)
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.end_headers()
                self.wfile.write((wire + "data: [DONE]\n\n").encode("utf-8"))

        output, errors = StringIO(), StringIO()
        with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server, tempfile.TemporaryDirectory() as temp:
            config = Path(temp) / "config.json"
            config.write_text(json.dumps({
                "baseUrl": f"http://127.0.0.1:{server.server_port}/v1", "apiKey": fake_key,
            }), encoding="utf-8")
            thread = Thread(target=server.serve_forever, kwargs={"poll_interval": 0.01}, daemon=True)
            thread.start()
            try:
                argv = ["stream_translate.py", "--config", str(config), "--timeout", "5", "系统分区"]
                with (
                    patch.object(probe.sys, "argv", argv),
                    patch.object(probe, "build_opener", return_value=build_opener(ProxyHandler({}), probe.NoRedirect())),
                    redirect_stdout(output),
                    redirect_stderr(errors),
                ):
                    self.assertEqual(probe.main(), 0, errors.getvalue())
            finally:
                server.shutdown()
                thread.join()

        self.assertEqual(len(received), 1)
        path, auth, body = received[0]
        self.assertEqual(path, "/v1/chat/completions")
        self.assertEqual(auth, f"Bearer {fake_key}")
        self.assertNotIn(fake_key, json.dumps(body))
        self.assertNotIn(fake_key, output.getvalue() + errors.getvalue())
        self.assertIn("Working.", output.getvalue())
        self.assertIn('"text":"System partition"', output.getvalue())
        self.assertIn("输出 12 token", output.getvalue())


if __name__ == "__main__":
    unittest.main()
