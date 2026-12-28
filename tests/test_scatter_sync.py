import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


class ScatterSyncTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.tools = self.root / "ai/tools"
        self.tools.mkdir(parents=True)
        for script in ("sync-fgui-scatter.py", "audit-scatter-manifest.py", "scatter_assets.py"):
            shutil.copy(Path(__file__).resolve().parents[1] / "ai/tools" / script, self.tools)
        assets = self.root / "UIProject/assets/Bag"
        assets.mkdir(parents=True)
        (assets / "package.xml").write_text(
            '<packageDescription id="pkg"><image id="one" name="a.png" exported="true"/></packageDescription>',
            encoding="utf-8")
        (assets / "a.png").write_bytes(b"image")
        ui = self.root / "new_260409/ui"
        self.engine = ui / "image/fgui/scatter"
        self.mirror = ui / "AppBundle/user_files/image/fgui/scatter"
        self.engine.mkdir(parents=True)
        entry = {"PackageId": "pkg", "PackageName": "Bag", "ItemId": "other",
                 "ImagePath": "image/fgui/scatter/Bag/other__b.png"}
        (self.engine / "manifest.bytes").write_text(
            json.dumps({"Version": 1, "Entries": [entry]}), encoding="utf-8")

    def run_tool(self, name, *args):
        return subprocess.run([sys.executable, "-X", "utf8", self.tools / name, *args],
                              cwd=self.root, capture_output=True, encoding="utf-8")

    def test_first_sync_keeps_embedded_entries_and_writes_both_formats(self):
        result = self.run_tool("sync-fgui-scatter.py")
        self.assertEqual(result.returncode, 0, result.stderr)
        data = (self.mirror / "manifest.json").read_bytes()
        self.assertEqual({e["ItemId"] for e in json.loads(data)["Entries"]}, {"one", "other"})
        for root in (self.mirror, self.engine):
            for name in ("manifest.json", "manifest.bytes"):
                self.assertEqual((root / name).read_bytes(), data)

    def test_audit_without_common_ui_reports_missing_mirror_image(self):
        self.assertEqual(self.run_tool("sync-fgui-scatter.py").returncode, 0)
        result = self.run_tool("audit-scatter-manifest.py")
        self.assertEqual(result.returncode, 0, result.stderr)
        (self.mirror / "Bag/one__a.png").unlink()
        result = self.run_tool("audit-scatter-manifest.py")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("broken (either)              : 1", result.stdout)
        self.assertNotIn("Traceback", result.stderr)

    def test_prune_keeps_internal_images_and_removes_only_stale_entries(self):
        package = self.root / "UIProject/assets/Bag/package.xml"
        package.write_text(
            '<packageDescription id="pkg"><resources>'
            '<image id="one" name="a.png" exported="true"/>'
            '<image id="other" name="b.png"/>'
            '</resources></packageDescription>', encoding="utf-8")
        self.assertEqual(self.run_tool("sync-fgui-scatter.py", "--prune").returncode, 0)
        for root in (self.engine, self.mirror):
            for name in ("manifest.json", "manifest.bytes"):
                entries = json.loads((root / name).read_bytes())["Entries"]
                self.assertEqual({entry["ItemId"] for entry in entries}, {"one", "other"})
        package.write_text(
            '<packageDescription id="pkg"><image id="one" name="a.png" exported="true"/></packageDescription>',
            encoding="utf-8")
        before = (self.engine / "manifest.bytes").read_bytes()
        self.assertNotEqual(self.run_tool("sync-fgui-scatter.py", "--prune", "--check").returncode, 0)
        self.assertEqual(before, (self.engine / "manifest.bytes").read_bytes())
        self.assertEqual(self.run_tool("sync-fgui-scatter.py", "--prune").returncode, 0)
        self.assertEqual([e["ItemId"] for e in json.loads((self.engine / "manifest.bytes").read_bytes())["Entries"]], ["one"])

    def test_repair_preserves_published_pixels_and_manifest_when_only_mirror_is_missing(self):
        self.assertEqual(self.run_tool("sync-fgui-scatter.py").returncode, 0)
        published = self.engine / "Bag/one__a.png"
        published.write_bytes(b"editor-encoded")
        mirror = self.mirror / "Bag/one__a.png"
        mirror.unlink()
        before = (self.engine / "manifest.bytes").read_bytes()
        self.assertNotEqual(self.run_tool("sync-fgui-scatter.py", "--check").returncode, 0)
        self.assertFalse(mirror.exists())
        self.assertEqual(self.run_tool("sync-fgui-scatter.py").returncode, 0)
        self.assertEqual(published.read_bytes(), b"editor-encoded")
        self.assertEqual(mirror.read_bytes(), published.read_bytes())
        self.assertEqual(before, (self.engine / "manifest.bytes").read_bytes())

    def test_missing_or_conflicting_runtime_manifest_fails_both_checks(self):
        self.assertEqual(self.run_tool("sync-fgui-scatter.py").returncode, 0)
        embedded = self.engine / "manifest.bytes"
        before = embedded.read_bytes()
        embedded.unlink()
        for args in (("sync-fgui-scatter.py", "--check"), ("audit-scatter-manifest.py",)):
            self.assertNotEqual(self.run_tool(*args).returncode, 0)
        self.assertFalse(embedded.exists())
        self.assertEqual(self.run_tool("sync-fgui-scatter.py").returncode, 0)
        self.assertEqual(before, embedded.read_bytes())
        embedded.write_text('{"Version":1,"Entries":[]}', encoding="utf-8")
        for args in (("sync-fgui-scatter.py", "--check"), ("audit-scatter-manifest.py",), ("sync-fgui-scatter.py",)):
            self.assertNotEqual(self.run_tool(*args).returncode, 0)
        self.assertEqual(before, (self.mirror / "manifest.json").read_bytes())

    def test_missing_source_does_not_create_false_mapping_or_remove_atlas(self):
        (self.root / "UIProject/assets/Bag/a.png").unlink()
        atlas = self.engine / "Bag_atlas0.png"
        atlas.write_bytes(b"old")
        before = (self.engine / "manifest.bytes").read_bytes()
        result = self.run_tool("sync-fgui-scatter.py")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(before, (self.engine / "manifest.bytes").read_bytes())
        self.assertTrue(atlas.exists())

    def test_both_tools_follow_manifest_path_and_decode_xml_entities(self):
        assets = self.root / "UIProject/assets/Bag"
        (assets / "package.xml").write_text(
            '<packageDescription id="pkg"><image exported="true" name="a&amp;b.png" id="other"/>'
            '</packageDescription>', encoding="utf-8")
        (assets / "a&b.png").write_bytes(b"png")
        self.assertEqual(self.run_tool("sync-fgui-scatter.py").returncode, 0)
        for root in (self.engine, self.mirror):
            self.assertEqual((root / "Bag/other__b.png").read_bytes(), b"png")
        self.assertEqual(self.run_tool("sync-fgui-scatter.py", "--check").returncode, 0)
        self.assertEqual(self.run_tool("audit-scatter-manifest.py").returncode, 0)

    def test_bad_xml_prevents_partial_pruning(self):
        (self.root / "UIProject/assets/Bag/package.xml").write_text('<packageDescription id="pkg">')
        before = (self.engine / "manifest.bytes").read_bytes()
        result = self.run_tool("sync-fgui-scatter.py", "--prune")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(before, (self.engine / "manifest.bytes").read_bytes())
        self.assertFalse(self.mirror.exists())
