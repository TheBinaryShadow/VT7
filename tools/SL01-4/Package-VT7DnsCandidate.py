"""Verify and package the already-built VT7 SL01.4 Release candidate."""

import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import zipfile


ROOT = Path(__file__).resolve().parents[2]
ARTIFACTS = ROOT / "artifacts"
WORK = ARTIFACTS / "vt7/sl01-4-candidate"
BASELINE = ARTIFACTS / "VT7-SSHNET-Stable-2026.0.1-0.1-x64.zip"
BASELINE_HASH = "a0035d92e7e87e25e8aaff7c0b133aac4875920073f290b2a75d5d41690b6e4e"
ENDPOINT_HASH = "7aee089850483a66d002eaec00db88c44b52511b0790f5c3ad0e6ea2d5048b3f"
NAME = "VT7-SSH-DNS-SL01-4-0.2-x64"


def sha(contents):
    return hashlib.sha256(contents).hexdigest()


def assemble():
    if sha(BASELINE.read_bytes()) != BASELINE_HASH:
        raise ValueError("Unexpected qualification baseline archive")
    with zipfile.ZipFile(BASELINE) as archive:
        files = {member.filename: archive.read(member) for member in archive.infolist() if not member.is_dir()}
    parent = json.loads(files.pop("PACKAGE-MANIFEST.json"))
    files.pop("SHA256SUMS.txt")
    files.pop("RUN-SSHNET-STABLE.cmd")
    binary = WORK / "bin/Release"
    closure = dict(parent["runtimeSha256"])
    closure["Renci.SshNet.dll"] = ENDPOINT_HASH
    for member, expected in closure.items():
        contents = (binary / member).read_bytes()
        if sha(contents) != expected:
            raise ValueError("Candidate dependency mismatch: " + member)
        files[member] = contents
    packaging = ROOT / "src/vt7/packaging"
    patch = ROOT / "tools/SL01-4/sshnet-2026.0.1-ordered-endpoints.patch"
    replacements = {
        "VT7.Host.exe": binary / "VT7.Host.exe",
        "VT7.Host.exe.config": binary / "VT7.Host.exe.config",
        "symbols/VT7.Host.pdb": binary / "VT7.Host.pdb",
        "VT7.Resolver.exe": ARTIFACTS / "vt7/bin/Release/VT7.Resolver.exe",
        "tests/VT7.ResolverChecks.exe": ARTIFACTS / "vt7/sl01-4-resolver-checks/Release/VT7.ResolverChecks.exe",
        "README.txt": packaging / "SL01-4-README.txt",
        "RUN-SSH-DNS-SL01-4.cmd": packaging / "RUN-SSH-DNS-SL01-4.cmd",
        "Test-VT7SshStartupStalls.ps1": ROOT / "tools/Test-VT7SshStartupStalls.ps1",
        "licenses/sshnet-2026.0.1-ordered-endpoints.patch": patch,
    }
    files.update({member: path.read_bytes() for member, path in replacements.items()})
    files["NOTICE.md"] = (
        "# SL01.4 DNS qualification archive\n\n"
        "The Renci.SshNet assembly comes from SSH.NET 2026.0.1 at "
        "eaa52dba9555ca1ce57972557277c46733987dc5 with the ordered-endpoints patch. "
        "The MIT license, upstream notices and patch are in licenses/. "
        "The following notices also cover the original qualification archive.\n\n"
    ).encode() + files["NOTICE.md"]
    sources = []
    for directory in ("src/vt7/VT7.Host", "src/vt7/VT7.Resolver", "tools/SL01-4/ResolverChecks", "tools/SshNetStable"):
        sources.extend(path for path in (ROOT / directory).iterdir() if path.suffix in
                       (".cs", ".csproj", ".xaml", ".manifest", ".props", ".json"))
    sources.extend((patch, ROOT / "tools/SL01-4/Build-EndpointPrototype.ps1", Path(__file__).resolve(),
                    ROOT / "src/vt7/Directory.Build.props", ROOT / "src/vt7/Directory.Build.targets",
                    replacements["Test-VT7SshStartupStalls.ps1"], replacements["RUN-SSH-DNS-SL01-4.cmd"],
                    replacements["README.txt"]))
    manifest = dict(schema="vt7-sl01-4-dns-v1", package=NAME, targetAccepted=False,
                    applicationVersion="0.16.0", nativeAbi=11, targetFramework="net48",
                    qualificationArchiveSha256=BASELINE_HASH, sourceCommit=parent["sourceCommit"],
                    sshNetPackage="2026.0.1", sshNetAssemblyVersion="2026.0.1.4", upstreamAssembly=False,
                    connectorPatchSha256=sha(patch.read_bytes()), resolverSha256=sha(files["VT7.Resolver.exe"]),
                    configSha256=sha(files["VT7.Host.exe.config"]), runtimeSha256=closure,
                    dependencies=parent["dependencies"],
                    buildInputs={path.relative_to(ROOT).as_posix(): sha(path.read_bytes()) for path in sorted(sources)})
    files["PACKAGE-MANIFEST.json"] = (json.dumps(manifest, indent=2) + "\n").encode()
    files["SHA256SUMS.txt"] = "".join(sha(files[name]) + "  " + name + "\n" for name in sorted(files)).encode()
    return files


def main():
    output = ARTIFACTS / (NAME + ".zip")
    if output.exists():
        raise FileExistsError(output)
    files = assemble()
    with tempfile.TemporaryDirectory(prefix="stage ", dir=WORK) as temp:
        stage = Path(temp)
        for name, contents in files.items():
            path = stage / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(contents)
        subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                        ROOT / "tools/Verify-VT7.ps1", "-BinaryDirectory", stage,
                        "-Configuration", "Release", "-AllowAnyCpuManaged"], check=True)
        environment = dict(os.environ, VT7_TEST_NO_PAUSE="1", VT7_TEST_OUTPUT_DIRECTORY=str(WORK / "logs"))
        subprocess.run(["cmd.exe", "/d", "/c", "RUN-SSH-DNS-SL01-4.cmd", "--self-test"], cwd=stage,
                       env=environment, check=True)
        candidate = stage / (NAME + ".zip")
        with zipfile.ZipFile(candidate, "x", compression=zipfile.ZIP_DEFLATED) as archive:
            for name, contents in sorted(files.items()):
                archive.writestr(zipfile.ZipInfo(name, (2026, 12, 3, 0, 0, 0)), contents,
                                 compress_type=zipfile.ZIP_DEFLATED)
        with zipfile.ZipFile(candidate) as archive:
            if len(archive.infolist()) != len(files) or any(archive.read(name) != contents for name, contents in files.items()):
                raise ValueError("ZIP verification failed")
        candidate.rename(output)
    print(f"{output}\nSHA256 {sha(output.read_bytes())}\n{len(files)} files")


if __name__ == "__main__":
    main()
