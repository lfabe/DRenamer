"""Verify that the shipped ZIP matches the updater's folder and manifest contract."""
import sys
from zipfile import ZipFile

ROOT = "DrawingRenamer-win-x64/"
MANIFEST = "release-files.txt"

with ZipFile(sys.argv[1]) as archive:
    names = [entry.filename for entry in archive.infolist()]
    if any(not name.startswith(ROOT) or "\\" in name for name in names):
        sys.exit(f"Every ZIP entry must be inside {ROOT} using forward slashes.")
    files = [name.removeprefix(ROOT) for name in names if not name.endswith("/")]
    if len(files) != len(set(name.casefold() for name in files)):
        sys.exit("Duplicate ZIP entry.")
    manifest = archive.read(ROOT + MANIFEST).decode("utf-8-sig").splitlines()
    expected = [name.replace("\\", "/") for name in manifest]
    if sorted(files) != sorted(expected) or "DrawingRenamer.exe" not in files:
        sys.exit("ZIP payload does not match its release manifest.")
    print(f"Verified {len(files)} packaged paths under {ROOT}.")
