"""Bounded, read-only I/O for the historical independent audit scripts."""
import subprocess


def complete_lines(path):
    if path.suffix == ".zst":
        with subprocess.Popen(["zstd", "-qdc", path], stdout=subprocess.PIPE,
                              bufsize=262144) as proc:
            yield from proc.stdout
            if proc.wait():
                raise RuntimeError("archive decompression failed")
    else:
        with path.open("rb") as stream:
            # Do not follow a growing file or count a partially flushed event.
            remaining = path.stat().st_size
            while remaining:
                line = stream.readline(remaining)
                if not line.endswith(b"\n"):
                    break
                remaining -= len(line)
                yield line
