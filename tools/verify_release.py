#!/usr/bin/env python3
"""Offline checks for a prepared Codex Pulse source tree and Windows ZIP."""
import argparse
import lzma
import posixpath
import re
import stat
import sys
import zipfile
import zlib
from pathlib import Path
from urllib.parse import unquote, urlsplit

# Match values, never print them. Restrict ambiguous identifiers to their context.
PATTERNS = {
    "private-key": r"-----BEGIN (?:[A-Z0-9 -]{1,24} )?PRIVATE KEY-----",
    "api-token": (r"(?:sk-|gh[pousr]_|github_pat_|glpat-|hf_|xox[baprs]-|xai-|gsk_|npm_|sk_live_|rk_live_)[\w.-]{14,}"
                  r"|(?:AKIA|ASIA)[A-Z0-9]{16}\b|AIza[\w-]{28,}"),
    "credential": (r"""(?<![\w])(?:[\w-]{1,32}[_-])?(?:api[_-]?key|api[_-]?secret|private[_-]?key|"""
                   r"""(?:access|refresh|auth|id|api)[_-]?token|secret[_-]?access[_-]?key|client[_-]?secret|"""
                   r"""password|passwd|pwd)["']?[ \t]*[:=][ \t]*["']?[\w./+=~-]{6,}"""
                   r"""|\btoken["']?[ \t]*[:=][ \t]*["']?[A-Z0-9./+=_-]{12,}"""),
    "authorization": r"\b(?:Bearer|Basic)[ \t]+[\w./+=~-]{12,}|(?:https?|ssh)://[^/\s:@]+:[^/\s@]+@",
    "process-secret": r"\b(?:setx|export)[ \t]+\w*(?:api[_-]?key|token|secret)[ \t]+[^\s$]{8,}",
    "session-token": r"\beyJ[\w-]{8,}\.[\w-]{8,}\.[\w-]{8,}",
    "email": r"[A-Z0-9._%+-]{1,64}@[A-Z0-9.-]{1,180}\.[A-Z]{2,24}\b",
    "phone": r"(?<![A-Z0-9_])(?:\+?86[- ]?)?1[3-9][0-9]{9}(?![A-Z0-9_])",
    "personal-path": r"[/\\]+(?:Users|Documents and Settings|home|Volumes)[/\\]+|file:/{3}",
    "session-id": (r"\b01[a-f0-9]{6}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}\b"
                   r"""|(?:thread|session|turn|conversation)[_-]?id["']?\s*[:=]\s*["']?(?!00000000-)[\da-f-]{32,36}\b"""),
}
RULES = {k: re.compile(v, re.I) for k, v in PATTERNS.items()}
ABSOLUTE = re.compile(r"(?<![\w])(?:[A-Z]:[/\\]+[\w.~-]|/root[/])", re.I)
SENSITIVE = re.compile(
    r"(?i)(?:^|/)(?:\.git|\.aws|\.ssh|\.codex|\.azure|\.vs|\.venv|__pycache__|node_modules|"
    r"sessions|archived_sessions|index-v\d+)(?:/|$)"
    r"|(?:^|/)(?:\.env(?:\..*)?|\.npmrc|\.pypirc|\.netrc|_netrc|id_(?:rsa|dsa|ecdsa|ed25519)|"
    r"(?:auth\.json|config\.toml)(?:\..+)?|(?:secret|credential|token|api[_-]?key|password)s?[-_.].+|"
    r"window\.json|quota-[\da-f]+\.json|"
    r"(?:pulse-health-|session_index\.|rollout-).+|P\d+验证记录\.md)$"
    # Historical screenshots were generated from live sessions.
    r"|(?:^|/)docs/v1\.[3-6]/.+\.png$"
    r"|\.(?:jsonl(?:\.zst)?|log|(?:db|sqlite3?)(?:-(?:shm|wal|journal))?|"
    r"env|pyc|pfx|p12|pem|key|bin|pdb|user|lnk)$")
MEDIA = {".jpg", ".jpeg", ".bmp", ".png", ".gif", ".webp", ".ico"}
# Keep archive reads bounded and never unpack anything.
MAX_FILE = 32 * 1024**2
MAX_TOTAL = 256 * 1024**2
REPARSE = stat.FILE_ATTRIBUTE_REPARSE_POINT


def safe_name(name):
    """Only show simple relative paths that don't contain a finding."""
    return bool(re.fullmatch(r"[\w./ -]{1,160}", name)
                and not any(p.search(name) for p in RULES.values()))


def text_for_scan(raw, binary):
    if raw.startswith((b"\xff\xfe", b"\xfe\xff")):
        return raw.decode("utf-16", errors="replace"), False
    if binary or b"\0" in raw:
        # PE resources and .NET strings may start on odd offsets. Keep readable
        # ASCII and both UTF-16 byte orders without relying on file alignment.
        ascii_runs = re.findall(rb"[\x20-\x7e]{5,}", raw)
        wide = re.findall(rb"(?:[\x20-\x7e]\x00){5,}|(?:\x00[\x20-\x7e]){5,}", raw)
        return b"\n".join(ascii_runs + [w.replace(b"\0", b"") for w in wide]).decode("ascii"), True
    return raw.decode("utf-8-sig", errors="replace"), False


class Scan:
    def __init__(self, index):
        self.index = index
        self.files = self.total = self.media = self.errors = self.entries = 0
        self.names = {}
        self.links = []

    def flag(self, rule, name="", line=0):
        self.errors += 1
        where = name if safe_name(name) else f"[entry {self.entries}]"
        if line:
            where += f":{line}"
        print(f"FAIL {self.index} {rule} {where}")

    def accept(self, name, linked=False):
        self.entries += 1
        parts = name.split("/")
        if (linked or "\\" in name or ":" in name or any(
                p in ("", ".", "..") or p.endswith((" ", ".")) for p in parts)):
            self.flag("unsafe-path-or-link")
            return False
        if SENSITIVE.search(name):
            self.flag("private-file")
            return False
        if not safe_name(name):
            self.flag("suspicious-name")
            return False
        key = name.casefold()
        if key in self.names:
            self.flag("duplicate-name", name)
            return False
        self.names[key] = name
        return True

    def inspect(self, name, size, read):
        suffix = Path(name).suffix.lower()
        if suffix in (".zip", ".rar", ".7z", ".tar", ".gz", ".zst"):
            self.flag("nested-archive", name)
            return
        self.total += size
        if size > MAX_FILE or self.total > MAX_TOTAL:
            self.flag("size-limit", name)
            return
        raw = read()
        if raw.startswith(b"PK\x03\x04"):
            self.flag("nested-archive", name)
            return
        self.files += 1
        self.media += suffix in MEDIA
        text, binary = text_for_scan(raw, suffix in MEDIA or suffix in (".exe", ".dll"))
        text = text.replace('\\"', '"').replace('""', '"')
        if not binary and "\ufffd" in text:
            self.flag("check-encoding", name)
        for label, rule in RULES.items():
            match = rule.search(text)
            if match:
                self.flag(label, name, 0 if binary else text.count("\n", 0, match.start()) + 1)
        match = ABSOLUTE.search(text)
        if match:
            self.flag("absolute-path", name, 0 if binary else text.count("\n", 0, match.start()) + 1)
        if suffix == ".md":
            for no, line in enumerate(text.splitlines(), 1):
                for url in re.findall(r"\]\(([^)]+)\)", line):
                    self.links.append((name, no, url))

    def directory(self, folder, prefix=""):
        for item in sorted(folder.iterdir()):
            name = prefix + item.name
            info = item.lstat()
            subdir = stat.S_ISDIR(info.st_mode)
            other = not (subdir or stat.S_ISREG(info.st_mode))
            linked = bool(getattr(info, "st_file_attributes", 0) & REPARSE)
            if not self.accept(name, other or linked):
                continue
            if subdir:
                self.directory(item, name + "/")
            else:
                self.inspect(name, info.st_size, item.read_bytes)

    def archive(self, path):
        with zipfile.ZipFile(path) as archive:
            if archive.comment:
                self.flag("archive-comment")
            for item in archive.infolist():
                name = item.orig_filename.removesuffix("/")
                mode = stat.S_IFMT(item.external_attr >> 16)
                linked = mode not in (0, stat.S_IFREG, stat.S_IFDIR) or item.external_attr & REPARSE
                if item.comment:
                    self.flag("entry-comment")
                if self.accept(name, linked) and not item.is_dir():
                    self.inspect(name, item.file_size, lambda: archive.read(item))

    def check_links(self):
        for name, no, url in self.links:
            parsed = urlsplit(unquote(url))
            if parsed.scheme or parsed.netloc:
                if parsed.scheme != "https" or parsed.hostname not in {
                        "github.com", "learn.microsoft.com", "developers.openai.com", "openai.com"}:
                    self.flag("unexpected-link", name, no)
            elif parsed.path:
                target = posixpath.normpath(posixpath.join(posixpath.dirname(name), parsed.path))
                if self.names.get(target.casefold()) != target and not any(
                        entry.startswith(target + "/") for entry in self.names.values()):
                    self.flag("missing-link", name, no)

    def run(self, target):
        try:
            info = target.lstat()
            if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & REPARSE:
                self.flag("linked-input")
            elif stat.S_ISDIR(info.st_mode):
                self.directory(target)
            elif stat.S_ISREG(info.st_mode) and target.suffix.lower() == ".zip":
                self.archive(target)
            else:
                self.flag("expected-directory-or-zip")
            self.check_links()
        except (OSError, RuntimeError, ValueError, zipfile.BadZipFile, zlib.error, lzma.LZMAError,
                EOFError, OverflowError):
            self.flag("unreadable-input")
        if not self.files and not self.errors:
            self.flag("empty-input")
        print(f"Target {self.index} | {self.files} files, {self.errors} findings, "
              f"{self.media} image(s) requiring visual review.")
        return self.errors


def main(args=None):
    cli = argparse.ArgumentParser(
        description="Check prepared Codex Pulse sources and Windows ZIPs offline, including hidden files.",
        epilog="For example, run python -B tools/verify_release.py build/clean-source release.zip. "
               "Scans every entry without applying .gitignore. Checks common secrets, personal paths, "
               "local data files, links and readable binary strings. Review image pixels manually. "
               "Returns 1 on any finding or unreadable input. No files are extracted or modified.")
    cli.add_argument("targets", nargs="+", type=Path, help="Clean directory or ZIP file")
    return int(sum(Scan(i).run(p) for i, p in enumerate(cli.parse_args(args).targets, 1)) > 0)


if __name__ == "__main__":
    sys.exit(main())
