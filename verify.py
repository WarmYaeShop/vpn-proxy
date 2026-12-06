"""Compare the release to a local C# rebuild. Does not launch the supplied EXE."""
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import uuid
import zipfile

BASE = Path(__file__).resolve().parent
INPUTS = json.loads((BASE / "build-inputs.json").read_text(encoding="utf-8"))
CSC = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def comparable(data, guid_offset, has_private_details):
    # Fixed offsets apply only to the pinned 1.64.9 x64 release and its bridge.
    # Reject any other change to the executable, including its embedded resources.
    copy = bytearray(data)
    pe = struct.unpack_from("<I", data, 0x3c)[0]
    if data[pe:pe+4] != b"PE\0\0":
        raise ValueError("Invalid PE signature")
    copy[pe+8:pe+12] = bytes(4)  # COFF TimeDateStamp
    guid = data[guid_offset:guid_offset+16]
    copy[guid_offset:guid_offset+16] = bytes(16)  # .NET ModuleVersionId
    if has_private_details:
        name = b"<PrivateImplementationDetails>{" + str(uuid.UUID(bytes_le=guid)).upper().encode("ascii") + b"}\0"
        if data.count(name) != 1:
            raise ValueError("Unexpected compiler-generated name")
        start = data.index(name) + len(b"<PrivateImplementationDetails>{")
        copy[start:start+36] = b"0"*36
    return copy


def compile_cs(work, name, target, refs, sources, options):
    output = work / name
    cmd = [str(CSC), "-nologo", "-platform:x64", "-optimize+", "-target:"+target, "-out:"+str(output)]
    cmd += options + ["-r:"+r+".dll" for r in refs] + [str(BASE / "src" / s) for s in sources]
    subprocess.run(cmd, check=True)
    return output.read_bytes()


def verify(path):
    if path.suffix.lower() == ".zip":
        with zipfile.ZipFile(path) as archive:
            image = archive.read("EpicUA/VPNProxy.exe")
    else:
        image = path.read_bytes()
    if sha(image) != INPUTS["original_sha256"]:
        raise ValueError("Different client EXE (expected the Dima SDK 1.64.9 kit)")
    with tempfile.TemporaryDirectory() as temp:
        work = Path(temp)
        deps = work / "resources"
        deps.mkdir()
        args = []
        refs = ["System", "System.Core", "System.Web.Extensions"]
        for r in INPUTS["resources"]:
            offset, length = r["offset"], r["length"]
            blob = image[offset:offset+length]
            if len(blob) != length or sha(blob) != r["sha256"]:
                raise ValueError("Unexpected resource: "+r["name"])
            if r["label"] == "VPNProxy.LiveBridge":
                rebuilt = compile_cs(work, r["name"], "exe", refs, INPUTS["host_sources"], [])
                if comparable(blob, 24552, False) != comparable(rebuilt, 24552, False):
                    raise ValueError("ProxyBridge_CLI code differs")
                # Keep the original compiler metadata on this already checked nested file.
            file = deps / r["name"]
            file.write_bytes(blob)
            args.append("-resource:"+str(file)+","+r["label"])
        options = ["-win32icon:"+str(BASE/"src/app.ico"), "-win32manifest:"+str(BASE/"src/app.manifest")]
        main_refs = ["System", "System.Core", "System.Drawing", "System.Windows.Forms", "System.Web.Extensions"]
        rebuilt = compile_cs(work, "VPNProxy.exe", "winexe", main_refs, INPUTS["main_sources"], options+args)
        if comparable(image, 35559644, True) != comparable(rebuilt, 35559644, True):
            raise ValueError("Application differs from rebuild")
    print("Match: both C# programs, except compiler timestamps and module IDs.")
    print("Third-party binary components were hash-checked and reused, not rebuilt.")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: py -3 verify.py path-to-VPN-Proxy-Dima-SDK-1.64.9.zip")
    verify(Path(sys.argv[1]))
