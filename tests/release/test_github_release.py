import hashlib
import importlib.util
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("github_release", ROOT / "tools" / "github_release.py")
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)


def item(tag, identifier, **extra):
    data = {"tag_name": tag, "id": identifier, "draft": False, "prerelease": False,
            "published_at": "2026-12-01T00:00:00Z", "immutable": False}
    data.update(extra)
    return data


class RetentionTests(unittest.TestCase):
    def history(self):
        tags = ["v1.13.1", "v1.14.0", "v1.15.0", "v1.15.1", "v1.16.0", "v1.16.2",
                "v1.17.0", "v1.18.0", "v1.19.0", "v1.20.0", "v1.21.0", "v1.22.0"]
        return [item(tag, n + 1) for n, tag in enumerate(tags)]

    def test_keeps_five_newest_and_milestones(self):
        retired = [r["tag_name"] for r in release.retirement_candidates(self.history(), (1, 22, 0))]
        self.assertEqual(retired, ["v1.17.0", "v1.16.2", "v1.16.0", "v1.15.1", "v1.15.0", "v1.14.0", "v1.13.1"])

    def test_milestones_survive(self):
        items = self.history() + [item("v1.10.0", 50), item("v2.0.0", 51), item("v2.1.0", 52),
                                  item("v2.2.0", 53), item("v2.3.0", 54), item("v2.4.0", 55)]
        kept = {r["tag_name"] for r in items} - {r["tag_name"] for r in release.retirement_candidates(items, (2, 4, 0))}
        self.assertTrue({"v1.10.0", "v1.20.0", "v2.0.0"} <= kept)

    def test_drafts_prereleases_immutable_and_foreign_tags_are_never_deleted(self):
        items = self.history() + [item("v1.0.1", 60, draft=True), item("v1.0.2", 61, prerelease=True),
                                  item("v1.0.3", 62, immutable=True), item("nightly", 63)]
        retired = {r["tag_name"] for r in release.retirement_candidates(items, (1, 22, 0))}
        self.assertFalse(retired & {"v1.0.1", "v1.0.2", "v1.0.3", "nightly"})

    def test_newer_releases_are_not_touched_by_an_older_run(self):
        retired = {r["tag_name"] for r in release.retirement_candidates(self.history(), (1, 13, 1))}
        self.assertEqual(retired, set())

    def test_cleanup_requires_the_current_release_to_be_published(self):
        with self.assertRaises(ValueError):
            release.retirement_candidates(self.history(), (1, 23, 0))

    def test_duplicate_versions_refuse_cleanup(self):
        with self.assertRaises(ValueError):
            release.retirement_candidates(self.history() + [item("v1.22.0", 99)], (1, 22, 0))


class LatestTests(unittest.TestCase):
    def test_only_the_highest_version_becomes_latest(self):
        items = [item("v1.21.0", 1), item("v1.22.0", 2)]
        self.assertTrue(release.should_be_latest(items, (1, 22, 0)))
        self.assertFalse(release.should_be_latest(items, (1, 21, 0)))


class FindReleaseTests(unittest.TestCase):
    def test_draft_is_found_by_tag(self):
        items = [item("v0.1.0", 1, draft=True, published_at=None), item("v0.0.9", 2)]
        self.assertEqual(release.find_release(items, "v0.1.0")["id"], 1)

    def test_missing_or_duplicate_tag_is_refused(self):
        with self.assertRaises(ValueError):
            release.find_release([item("v0.0.9", 2)], "v0.1.0")
        with self.assertRaises(ValueError):
            release.find_release([item("v0.1.0", 1, draft=True), item("v0.1.0", 3)], "v0.1.0")


class AssetTests(unittest.TestCase):
    def write_set(self, directory, version=(1, 22, 0)):
        for name in release.expected_assets(version):
            if not name.endswith(".sha256"):
                data = name.encode()
                (directory / name).write_bytes(data)
                (directory / (name + ".sha256")).write_text(
                    hashlib.sha256(data).hexdigest() + "  " + name + "\n", encoding="ascii")

    def test_expected_set_is_archive_and_checksum(self):
        self.assertEqual(release.expected_assets((1, 22, 0)), ["LightBar-1.22.0-win.zip", "LightBar-1.22.0-win.zip.sha256"])

    def test_complete_set_is_accepted(self):
        with tempfile.TemporaryDirectory() as temp:
            self.write_set(Path(temp))
            self.assertEqual(len(release.collect_assets(temp, (1, 22, 0))), 2)

    def test_missing_or_mismatched_files_are_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp)
            self.write_set(directory)
            (directory / "LightBar-1.22.0-win.zip").write_bytes(b"tampered")
            with self.assertRaises(ValueError):
                release.collect_assets(temp, (1, 22, 0))
            (directory / "LightBar-1.22.0-win.zip.sha256").unlink()
            with self.assertRaises(ValueError):
                release.collect_assets(temp, (1, 22, 0))

    def test_only_stable_tags_parse(self):
        self.assertEqual(release.version_of("v1.22.0"), (1, 22, 0))
        for tag in ("1.22.0", "v1.22", "v01.2.3", "v1.22.0-rc1", None):
            self.assertIsNone(release.version_of(tag))


if __name__ == "__main__":
    unittest.main()
