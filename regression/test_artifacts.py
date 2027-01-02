#!/usr/bin/env python3
"""Files of a release are accepted only if all of them were built from the same source and nothing changed since."""
import json, pathlib, tempfile, unittest
from unittest import mock

import artifacts
from artifacts import RUNTIMES, Rejected

SOURCE = {"commit": "c0", "tree": "t0", "modified": False}


class Artifacts(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = pathlib.Path(temporary.name)
        self.source = dict(SOURCE)
        self.addCleanup(mock.patch.stopall)
        mock.patch.object(artifacts, "source", lambda: dict(self.source)).start()

    def build(self, name, files, version="1.0.0"):
        """One job with a folder of its own, whose files are then downloaded into the common one."""
        with tempfile.TemporaryDirectory() as folder:
            own = pathlib.Path(folder)
            for file in files:
                (own / file).write_text(file)
            artifacts.record(own, name, version)
            for file in own.iterdir():
                (self.folder / file.name).write_bytes(file.read_bytes())

    def everything(self, runtimes=RUNTIMES):
        self.build("packages", artifacts.packages_of("1.0.0"))
        for runtime in runtimes:
            self.build(runtime, artifacts.files_for("1.0.0", runtime))

    def sealed(self):
        self.everything()
        artifacts.seal(self.folder, "1.0.0")
        return artifacts.verify(self.folder, "c0", complete=True)

    def rejected(self, reason, action, *arguments, **options):
        with self.assertRaisesRegex(Rejected, reason):
            action(self.folder, *arguments, **options)

    def test_complete_files_of_one_source_are_accepted(self):
        provenance = self.sealed()
        self.assertEqual((provenance["version"], provenance["source"], len(provenance["builds"])), ("1.0.0", SOURCE, 5))
        self.assertEqual(len((self.folder / "SHA256SUMS").read_text().splitlines()), 12)
        self.assertEqual(list(self.folder.glob("*.part.json")), [])

    def test_a_missing_platform_or_package_is_refused(self):
        self.everything(RUNTIMES[:3])
        self.rejected("missing or unexpected.*osx-arm64", artifacts.seal, "1.0.0")
        self.build("osx-arm64", ["notaro-1.0.0-osx-arm64.tar.gz"])
        self.rejected("Notaro.Cli.osx-arm64", artifacts.seal, "1.0.0")

    def test_parts_of_another_source_or_version_are_refused(self):
        self.everything(RUNTIMES[:3])
        self.source["commit"] = "c1"
        self.build("osx-arm64", artifacts.files_for("1.0.0", "osx-arm64"))
        self.source["commit"] = "c0"
        self.rejected("part 'osx-arm64'", artifacts.seal, "1.0.0")
        self.build("osx-arm64", artifacts.files_for("1.0.0", "osx-arm64"), version="2.0.0")
        self.rejected("version 2.0.0", artifacts.seal, "1.0.0")

    def test_files_that_changed_before_sealing_are_refused(self):
        self.everything()
        (self.folder / "Notaro.MTP.1.0.0.nupkg").write_text("other")
        self.rejected("Notaro.MTP.1.0.0.nupkg", artifacts.seal, "1.0.0")
        (self.folder / "Notaro.MTP.1.0.0.nupkg").write_text("Notaro.MTP.1.0.0.nupkg")
        (self.folder / "Extra.1.0.0.nupkg").write_text("nobody built this")
        self.rejected("Extra.1.0.0.nupkg", artifacts.seal, "1.0.0")

    def test_a_file_that_is_no_package_or_archive_is_refused_everywhere(self):
        self.build("packages", [*artifacts.packages_of("1.0.0"), "setup.sh"])
        for runtime in RUNTIMES:
            self.build(runtime, artifacts.files_for("1.0.0", runtime))
        self.rejected("missing or unexpected: setup.sh", artifacts.seal, "1.0.0")
        (self.folder / "setup.sh").unlink()
        self.build("packages", artifacts.packages_of("1.0.0"))
        (self.folder / "setup.sh").write_text("nobody built this")
        self.rejected("without a recorded build: setup.sh", artifacts.seal, "1.0.0")
        (self.folder / "setup.sh").unlink()
        artifacts.seal(self.folder, "1.0.0")
        for name in ("setup.sh", "late.part.json"):
            (self.folder / name).write_text("added after sealing")
            self.rejected(name, artifacts.verify)
            (self.folder / name).unlink()
        (self.folder / "tools").mkdir()
        self.rejected("not a file: tools", artifacts.verify)

    def test_files_that_changed_after_sealing_are_refused(self):
        self.sealed()
        file, sums = self.folder / "notaro-1.0.0-win-x64.tar.gz", self.folder / "SHA256SUMS"
        for change in (lambda: file.write_text("other"), file.unlink):
            change()
            self.rejected("win-x64", artifacts.verify)
        file.write_text("other")
        # Somebody who also corrects the list still does not have the one that was sealed.
        sums.write_text("".join(f"{sha}  {n}\n" for n, sha in artifacts.digests(self.folder, "SHA256SUMS", "provenance.json").items()))
        self.rejected("not the one that was sealed", artifacts.verify)

    def test_another_commit_other_checksums_or_no_provenance_are_refused(self):
        provenance = self.sealed()
        self.rejected("not from c1", artifacts.verify, "c1")
        self.rejected("not the one that was sealed", artifacts.verify, "c0", "0" * 64)
        self.assertEqual(artifacts.verify(self.folder, "c0", provenance["checksums"]), provenance)
        file = self.folder / "provenance.json"
        for change in ({"source": SOURCE | {"modified": True}},):
            file.write_text(json.dumps(provenance | change))
            self.rejected("with changes", artifacts.verify, "c0")
        for text in (json.dumps(provenance | {"format": 2}), "{}", "[]", "", None):
            file.unlink() if text is None else file.write_text(text)
            self.rejected("provenance|format", artifacts.verify)

    def test_one_platform_is_enough_locally_but_not_complete(self):
        self.everything(["linux-x64"])
        artifacts.seal(self.folder, "1.0.0", ["linux-x64"])
        artifacts.verify(self.folder, "c0")
        self.rejected("missing", artifacts.verify, "c0", complete=True)


if __name__ == "__main__":
    unittest.main()
