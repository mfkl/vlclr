#!/usr/bin/env python3
"""Rebuild libvlccore.lib, which Windows plugins link with, from the functions
of the pinned VLC headers (src/VLCLR/Native/Interop/abi/windows.json).

Needs llvm-dlltool (part of LLVM). Leaves the file alone when it already has
exactly these functions. .github/workflows/cimport-bump.yml runs it.
"""

import glob
import json
import os
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
LIBRARY = os.path.join(HERE, "libvlccore.lib")
SNAPSHOT = os.path.join(HERE, "../src/VLCLR/Native/Interop/abi/windows.json")


def functions_in(path):
    """The functions an import library gives, from its short import members."""
    with open(path, "rb") as file:
        data = file.read()
    names, offset = set(), 8
    while offset < len(data):
        size = int(data[offset + 48:offset + 58])
        member = data[offset + 60:offset + 60 + size]
        if member[:4] == b"\0\0\xff\xff":
            names.add(member[20:].split(b"\0")[0].decode())
        offset += 60 + size + size % 2
    return names


def find_dlltool():
    found = (shutil.which("llvm-dlltool")
             or next(iter(sorted(glob.glob("/usr/lib/llvm-*/bin/llvm-dlltool"), reverse=True)), None)
             or shutil.which("llvm-dlltool", path="C:/Program Files/LLVM/bin"))
    return found or sys.exit("llvm-dlltool not found: install LLVM")


def main():
    with open(SNAPSHOT, encoding="utf-8") as file:
        wanted = {f["name"] for f in json.load(file)["functions"] if f.get("isExported")}
    present = functions_in(LIBRARY) if os.path.exists(LIBRARY) else set()
    if wanted == present:
        print(f"libvlccore.lib is up to date: {len(present)} functions")
        return

    with tempfile.TemporaryDirectory() as folder:
        definitions = os.path.join(folder, "libvlccore.def")
        output = os.path.join(folder, "libvlccore.lib")
        with open(definitions, "w", encoding="ascii") as file:
            file.write("LIBRARY libvlccore.dll\nEXPORTS\n" + "".join(f"{name}\n" for name in sorted(wanted)))
        subprocess.run([find_dlltool(), "-m", "i386:x86-64", "-d", definitions, "-l", output], check=True)
        if functions_in(output) != wanted:
            sys.exit("llvm-dlltool did not write the functions asked for")
        shutil.copyfile(output, LIBRARY)
    print(f"libvlccore.lib: {len(wanted)} functions, {len(wanted - present)} added, {len(present - wanted)} removed")


if __name__ == "__main__":
    main()
