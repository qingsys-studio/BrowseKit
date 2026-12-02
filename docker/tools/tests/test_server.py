"""doc-mcp 路径沙箱与 Markdown/Word 往返测试。只使用标准库，目录均在临时目录内。"""
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, "/opt/doc-mcp")
import server  # noqa: E402


class DocMcpTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory(prefix="docmcp-test-")
        self.base = Path(self._tmp.name)
        self.ws = self.base / "workspace"
        self.ws.mkdir()
        self._ws_patch = patch.object(server, "WORKSPACE", self.ws.resolve())
        self._ws_patch.start()

    def tearDown(self):
        self._ws_patch.stop()
        self._tmp.cleanup()

    def test_allows_file_inside_workspace(self):
        target = self.ws / "inbox" / "ok.txt"
        target.parent.mkdir()
        target.write_text("hello", encoding="utf-8")
        resolved = server.resolve_uri(str(target))
        self.assertEqual(resolved, target.resolve())
        via_uri = server.resolve_uri(target.resolve().as_uri())
        self.assertEqual(via_uri, target.resolve())
        localhost_uri = "file://localhost" + target.resolve().as_posix()
        via_localhost = server.resolve_uri(localhost_uri)
        self.assertEqual(via_localhost, target.resolve())

    def test_rejects_directory_traversal(self):
        with self.assertRaises(ValueError) as relative_ctx:
            server.resolve_uri("../etc/passwd")
        self.assertIn("Access denied", str(relative_ctx.exception))
        escaped = self.ws / ".." / "outside.txt"
        with self.assertRaises(ValueError) as escaped_ctx:
            server.resolve_uri(str(escaped))
        self.assertIn("Access denied", str(escaped_ctx.exception))

    def test_rejects_prefix_confusion(self):
        evil = self.base / "workspace-evil"
        evil.mkdir()
        leaked = evil / "a.txt"
        leaked.write_text("nope", encoding="utf-8")
        with self.assertRaises(ValueError) as ctx:
            server.resolve_uri(str(leaked))
        self.assertIn("Access denied", str(ctx.exception))

    def test_rejects_symlink_outside_workspace(self):
        secret = self.base / "secret.txt"
        secret.write_text("secret", encoding="utf-8")
        link = self.ws / "link.txt"
        os.symlink(secret, link)
        with self.assertRaises(ValueError) as ctx:
            server.resolve_uri(str(link))
        self.assertIn("Access denied", str(ctx.exception))

    def test_rejects_file_uri_with_foreign_netloc(self):
        with self.assertRaises(ValueError) as ctx:
            server.resolve_uri("file://evil.example/workspace/a.txt")
        self.assertIn("Access denied", str(ctx.exception))

    def test_resolve_output_path_stays_inside_workspace(self):
        src = self.ws / "note.md"
        src.write_text("x", encoding="utf-8")
        src_real = server.resolve_uri(str(src))
        out = server._resolve_output_path("", src_real)
        self.assertEqual(out, src_real.with_suffix(".docx"))
        with self.assertRaises(ValueError) as ctx:
            server._resolve_output_path(str(self.base / "workspace-evil" / "out.docx"), src_real)
        self.assertIn("Access denied", str(ctx.exception))

    def test_markdown_roundtrip_smoke(self):
        token = "BrowseKit roundtrip token ALPHA-918273"
        md = self.ws / "note.md"
        md.write_text("# 标题\n\n" + token + "\n", encoding="utf-8")
        message = server.markdown_to_docx(str(md), "")
        out = self.ws / "note.docx"
        self.assertTrue(out.is_file())
        self.assertGreater(out.stat().st_size, 0)
        self.assertIn("OK:", message)
        text = server.convert_to_markdown(out.resolve().as_uri())
        self.assertIn(token, text)


if __name__ == "__main__":
    unittest.main()
