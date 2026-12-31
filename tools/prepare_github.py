#!/usr/bin/env python3
"""Prepare an offline, allowlisted GitHub snapshot. No Git writes or uploads."""
import argparse
import hashlib
import json
import re
import stat
import sys
import tempfile
import zipfile
from pathlib import Path, PurePosixPath

import verify_release

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = "plugins/codex-pulse/.codex-plugin/plugin.json"
PORTABLE = {
    "README.md", "README.en.md", "LICENSE", "start.cmd", "install-plugin.ps1", ".agents/plugins/marketplace.json",
    "docs/guide.zh-CN.md", "docs/guide.en.md",
    "docs/demo/download-zh.svg", "docs/demo/download-en.svg",
    "docs/demo/dashboard.png", "docs/demo/cache.png", "docs/demo/taskbar.png", MANIFEST,
    "docs/demo/calendar.png", "docs/demo/projects.png", "docs/demo/attribution.png", "docs/demo/forecast.png",
    "docs/demo/settings-zh.png", "docs/demo/settings-en.png",
    "plugins/codex-pulse/bin/CodexPulse.exe", "plugins/codex-pulse/bin/libzstd.dll",
    "plugins/codex-pulse/bin/LICENSE-zstd.txt", "plugins/codex-pulse/skills/codex-pulse/SKILL.md",
    "plugins/codex-pulse/skills/codex-pulse/scripts/pulse.ps1",
}
# Deliberately list inputs, including hidden manifests. Do not recursively copy
# user workspaces or select arbitrary text, scripts, archives or pictures.
SOURCES = PORTABLE | {".gitattributes", ".gitignore", "build.ps1", "src/app.manifest", "ui/Pulse.ico"}
SOURCES.update("src/" + item + ".cs" for item in """
    Account Analytics Attribution AttributionUI Background Context DesktopRoute EventReader GrowthUI
    Index IndexStore InsightUI Live LiveUI MonitorHealth NoticeUI Notifications Performance
    PersonalForecast PersonalUI Program Projects PulseOptions ReadOnlyRpc Report ReviewUI Rollout
    Scenarios ScenarioUI SettingsCenter SettingsLink SmartSettings SmartWidget SpeedSignal Taskbar
    TrendsUI UI Usage Widget
""".split())
SOURCES.update("ui/" + item + ".xaml" for item in "Band Details Settings Styles Widget".split())
SOURCES.update("tests/" + item for item in """
    audit.py audit_live.py audit_p1.py audit_p2.py audit_p3.py audit_p4.py audit_p5.py
    measure_p5.py scan_lines.py test_verify_release.py DiagnosticsTests.cs History161Tests.cs
    Index161Tests.cs Pulse16Tests.cs ReplayFrames.cs ResidentChecks.cs SmartTests.cs Tests.cs
    TrendsTests.cs Ui161Tests.cs
""".split())
SOURCES.update(("tools/icon.ps1", "tools/prepare_github.py", "tools/verify_release.py"))


def checked(root, name, directory=False):
    current = root
    for part in PurePosixPath(name).parts:
        current /= part
        info = current.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError("Links are not release inputs")
    if not (stat.S_ISDIR if directory else stat.S_ISREG)(info.st_mode):
        raise ValueError("Unexpected release entry")
    return current


def read_files():
    data = {name: checked(ROOT, name).read_bytes() for name in sorted(SOURCES)}
    for pattern in ("src/*.cs", "ui/*.xaml", "tests/*.cs", "tests/*.py", "tools/*.py"):
        if any(p.relative_to(ROOT).as_posix() not in data for p in ROOT.glob(pattern)):
            raise ValueError("Unreviewed source file. Check the release allowlist before packaging.")
    meta = json.loads(data[MANIFEST])
    version = meta["version"]
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ValueError("Invalid plugin version")
    exe = data["plugins/codex-pulse/bin/CodexPulse.exe"]
    for tag in (version + ".0", meta["author"]["name"]):
        if (tag + "\0").encode("utf-16-le") not in exe or tag.encode() not in data["src/Program.cs"]:
            raise ValueError("Executable metadata and source disagree with the plugin")
    return data, "v" + version


def verify_zip(path, expected):
    with zipfile.ZipFile(path) as archive:
        if sorted(archive.namelist()) != sorted(expected) or any(
                archive.read(key) != value for key, value in expected.items()):
            raise ValueError("Archive differs from reviewed files. Rebuild the package.")


def validate(folder, version, data):
    tree = checked(folder, "GitHub", directory=True)
    archive = checked(folder, "CodexPulse-" + version + "-GitHub.zip")
    binary = checked(ROOT, "CodexPulse-Windows-x64.zip")
    if verify_release.main([str(tree), str(archive), str(binary)]):
        raise ValueError("Release blocked by privacy scan")
    if {p.relative_to(tree).as_posix() for p in tree.rglob("*") if p.is_file()} != set(data) or any(
            checked(tree, k).read_bytes() != v for k, v in data.items()):
        raise ValueError("Existing snapshot differs from source. Preserve it separately before rebuilding.")
    verify_zip(archive, data)
    verify_zip(binary, {name: data[name] for name in PORTABLE})
    for path in (archive, binary):
        print(path.name, "SHA256", hashlib.sha256(path.read_bytes()).hexdigest())


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--check", action="store_true", help="Verify without keeping a new snapshot")
    args = cli.parse_args()
    data, version = read_files()
    parent = ROOT / "release"
    parent.mkdir(exist_ok=True)
    checked(ROOT, "release", directory=True)
    destination = parent / version
    if destination.exists():
        validate(checked(parent, version, directory=True), version, data)
        print("Existing snapshot matches.")
        return
    with tempfile.TemporaryDirectory(dir=parent) as work:
        stage = Path(work) / version
        tree = stage / "GitHub"
        tree.mkdir(parents=True)
        with zipfile.ZipFile(stage / ("CodexPulse-" + version + "-GitHub.zip"), "x") as archive:
            for name, blob in data.items():
                output = tree / name
                output.parent.mkdir(exist_ok=True, parents=True)
                output.write_bytes(blob)
                archive.writestr(zipfile.ZipInfo(name), blob, compress_type=zipfile.ZIP_DEFLATED)
        validate(stage, version, data)
        if not args.check:
            stage.rename(destination)
            print("Prepared release/" + version + "/GitHub")
    print("Review the demo pictures and icon before sharing. No files uploaded.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, zipfile.BadZipFile) as exc:
        print("Release check failed.", str(exc) if type(exc) is ValueError else type(exc).__name__, file=sys.stderr)
        sys.exit(1)
