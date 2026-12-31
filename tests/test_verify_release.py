"""Synthetic checks only. Run with python -B tests/test_verify_release.py."""
import io
import stat
import sys
import tempfile
import unittest
import zipfile
from contextlib import redirect_stdout
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import verify_release


class ReleaseChecks(unittest.TestCase):
    def setUp(self):
        work = ROOT / "build" / "agent-privacy"
        work.mkdir(parents=True, exist_ok=True)
        self.assertEqual(work.resolve(), work)
        temp = tempfile.TemporaryDirectory(dir=work)
        self.root = Path(temp.name)
        self.assertEqual(self.root.resolve().parent, work)
        self.addCleanup(temp.cleanup)
        self.tree = self.root / "source"
        self.tree.mkdir()
        self.archive = self.root / "package.zip"

    def run_scan(self, *targets, clean=False):
        output = io.StringIO()
        with redirect_stdout(output):
            result = verify_release.main([str(x) for x in targets])
        text = output.getvalue()
        self.assertEqual(result, 0 if clean else 1, text)
        self.assertNotIn(str(self.root), text)
        return text

    def test_clean_directory_and_zip(self):
        files = {".gitignore": "/build/\n*.env\n",
                 ".agents/plugins/marketplace.json": "{}",
                 "plugin/.codex-plugin/plugin.json": '{"name":"demo"}',
                 "README.md": "[Sample](src/file.cs#L1) [Docs](https://learn.microsoft.com/)",
                 "src/file.cs": "class Sample {}",
                 "demo.ico": b"\0\0\1\0"}
        with zipfile.ZipFile(self.archive, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
            for name, data in files.items():
                file = self.tree / name
                file.parent.mkdir(exist_ok=True, parents=True)
                file.write_bytes(data.encode() if isinstance(data, str) else data)
                bundle.write(file, "source/" + name)
        output = self.run_scan(self.tree, self.archive, clean=True)
        self.assertEqual(output.count("6 files, 0 findings, 1 image"), 2)

    def test_hidden_sources_and_sensitive_values_are_not_echoed(self):
        cases = [
            ("api-token", "sk-" + "K" * 24),
            ("api-token", "github_pat_" + "t" * 32),
            ("credential", '"OPENAI_API_KEY": "' + "x" * 24 + '"'),
            ("credential", "password=" + "X" * 13),
            ("process-secret", "setx " + "OPENAI_API_KEY " + "Q" * 20),
            ("authorization", "Bearer " + "o" * 32),
            ("private-key", "-----BEGIN " + "RSA PRIVATE KEY-----"),
            ("email", "sample" + "@" + "example.invalid"),
            ("session-id", "01" + "a" * 6 + "-1111-2222-3333-" + "2" * 12),
            ("personal-path", "C:" + "\\Users" + "\\Example\\docs"),
            ("absolute-path", "D:" + "/Example/project"),
            ("phone", "13" + "0" * 9),
        ]
        probe = self.tree / ".agents" / "plugins" / "test.json"
        probe.parent.mkdir(parents=True)
        for expected, value in cases:
            with self.subTest(category=expected):
                probe.write_text("Header\n" + value, encoding="utf-8")
                output = self.run_scan(self.tree)
                self.assertIn(expected + " .agents/plugins/test.json:2", output)
                self.assertNotIn(value, output)

    def test_readable_strings_on_odd_offsets(self):
        for encoding in ("ascii", "utf-16-le", "utf-16-be"):
            token = "ghp_" + "u" * 36
            raw = b"MZ\0\xff\x7f" + token.encode(encoding) + b"\0\0"
            with zipfile.ZipFile(self.archive, "w") as bundle:
                bundle.writestr("bin/sample.dll", raw)
            output = self.run_scan(self.archive)
            self.assertIn("api-token bin/sample.dll", output)
            self.assertNotIn(token, output)

    def test_unsafe_members_and_private_files(self):
        secret = "sk-" + "q" * 25
        link = zipfile.ZipInfo("jump")
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        with zipfile.ZipFile(self.archive, "w") as bundle:
            for filename in ("../other.txt", "auth.json", ".env.local", "trace.jsonl.zst",
                             "cache/record.bin", "usage.sqlite", "nested.zip", secret + ".txt"):
                bundle.writestr(filename, "")
            bundle.writestr(link, "elsewhere")
            bundle.comment = secret.encode()
        output = self.run_scan(self.archive)
        self.assertIn("10 findings", output)
        self.assertIn("unsafe-path-or-link", output)
        self.assertIn("private-file", output)
        self.assertNotIn(secret, output)
        self.assertFalse((self.root / "other.txt").exists())

    def test_document_links_and_missing_inputs(self):
        (self.tree / "README.md").write_text(
            "[stale](missing.zip)\n[external](https://example.invalid/test)\n",
            encoding="utf-8")
        output = self.run_scan(self.tree, self.archive)
        self.assertIn("missing-link README.md:1", output)
        self.assertIn("unexpected-link README.md:2", output)
        self.assertIn("unreadable-input", output)
        self.archive.write_bytes(b"not a zip")
        self.assertIn("unreadable-input", self.run_scan(self.archive))

    def test_local_files_and_duplicate_names(self):
        with zipfile.ZipFile(self.archive, "w") as bundle:
            for item in ("filename.txt", "FileName.txt", "auth.json.bak", "state.db-wal",
                         "tokens.local.txt", "index-v10/cache", "sessions/data.txt"):
                bundle.writestr(item, "demo")
        output = self.run_scan(self.archive)
        self.assertEqual(output.count("private-file"), 5)
        self.assertIn("duplicate-name", output)
        self.assertNotIn("tokens.local.txt", output)

    def test_utf16_hidden_file_and_empty_directory(self):
        self.assertIn("empty-input", self.run_scan(self.tree))
        val = "sk-" + "p" * 32
        (self.tree / ".gitignore").write_text("Header\n" + val, encoding="utf-16")
        output = self.run_scan(self.tree)
        self.assertIn("api-token .gitignore:2", output)
        self.assertNotIn(val, output)

    def test_private_history_and_fixture_scope(self):
        with zipfile.ZipFile(self.archive, "w") as bundle:
            bundle.writestr("private/docs/v1.5/speed.png", b"")
            bundle.writestr("P5验证记录.md", "local report")
            bundle.writestr("tests/Tests.cs", "C:" + "\\Users" + "\\Example\\docs")
            bundle.writestr("tests/OtherTests.cs", "D:" + "/Example/project")
        output = self.run_scan(self.archive)
        self.assertEqual(output.count("private-file"), 2)
        self.assertIn("personal-path tests/Tests.cs:1", output)
        self.assertIn("absolute-path tests/Tests.cs:1", output)
        self.assertIn("absolute-path tests/OtherTests.cs:1", output)


if __name__ == "__main__":
    unittest.main()
