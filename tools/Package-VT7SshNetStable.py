"""Build the isolated SSH.NET 2026.0.1 qualification candidate on Windows."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parents[1]
BUILD = ROOT / "artifacts/vt7/sshnet-stable"
PROJECT = ROOT / "tools/SshNetStable/VT7.Host.Stable.csproj"
BASELINE = ROOT / "artifacts/VT7-SSH-Lifecycle-SL01-3-0.2-x64.zip"
NAME = "VT7-SSHNET-Stable-2026.0.1-0.1-x64"
COMMIT = "eaa52dba9555ca1ce57972557277c46733987dc5"
REPLACEMENTS = {
    "ssh.net": "c933c4e0163cd7d78960796fcf27b5908cf2feb05fd95ccfd9d3cc37334a5b2b",
    "microsoft.bcl.cryptography": "16fba39f21cc28dfc80c4b5ee4c3c688aabaaf97ed26d9b7d28bd75e4110064d",
    "system.formats.asn1": "abc8ae7f7153619c737ac614e52c3a90354c77a91248f6d5479a1db7622fe9be",
}


def digest(contents):
    return hashlib.sha256(contents).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def build():
    subprocess.run(["dotnet", "restore", PROJECT, "--locked-mode", "-p:Configuration=Release",
                    "-p:Platform=x64"], check=True)
    vswhere = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio/Installer/vswhere.exe"
    vs = subprocess.check_output([vswhere, "-latest", "-products", "*", "-version", "[17.0,18.0)",
                                  "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                                  "-property", "installationPath"], text=True).strip()
    subprocess.run([Path(vs) / "MSBuild/Current/Bin/MSBuild.exe", PROJECT, "/p:Platform=x64",
                    "/p:Configuration=Release", "/verbosity:minimal", "/nologo"], check=True)


def stable_assets(files, manifest):
    assets = json.loads((BUILD / "obj/project.assets.json").read_bytes())["targets"]
    target = next(value for name, value in assets.items() if name in ("net48", ".NETFramework,Version=v4.8"))
    prior = {dep["id"].lower(): dep for dep in manifest["dependencies"]}
    require(len(target) == len(prior) == 13, "Unexpected number of resolved packages")
    assemblies, dependencies, packages = {}, [], []
    for package, selection in sorted(target.items()):
        package_id, version = package.lower().split("/")
        dep = prior[package_id]
        original_dir = "licenses/" + package_id + "-" + dep["version"] + "/"
        notice_dir = "licenses/" + package_id + "-" + version + "/"
        nupkg = BUILD / "nuget" / package_id / version / (package_id + "." + version + ".nupkg")
        packages.append(nupkg)
        expected = REPLACEMENTS.get(package_id, dep["nupkgSha256"].lower())
        require(digest(nupkg.read_bytes()) == expected, "Package hash mismatch: " + package)
        with zipfile.ZipFile(nupkg) as archive:
            names = {name.lower(): name for name in archive.namelist()}
            nuspec = ET.fromstring(archive.read(names[package_id + ".nuspec"]))
            metadata = nuspec.find("{*}metadata")
            require(metadata is not None and metadata.findtext("{*}id").lower() == package_id and
                    metadata.findtext("{*}version") == version, "NuGet metadata mismatch: " + package)
            if package_id == "ssh.net":
                repository = metadata.find("{*}repository")
                require(repository is not None and repository.get("commit") == COMMIT and
                        repository.get("url") == "https://github.com/sshnet/SSH.NET", "Stable source mismatch")
            for name in dep["noticeFiles"]:
                # NuGet may normalize the case of the nuspec in the extracted cache.
                archived_name = names[name.lower()]
                files.pop(original_dir + name)
                files[notice_dir + name] = archive.read(archived_name)
            runtime = list(selection.get("runtime", {}))
            for asset in runtime:
                if asset.endswith("/_._"):
                    continue
                filename = Path(asset).name
                contents = archive.read(asset)
                require(contents == (BUILD / "bin/Release" / filename).read_bytes(), "Build copied a different " + filename)
                files[filename] = contents
                assemblies[filename] = digest(contents)
            dependencies.append(dict(id=package_id, version=version, nupkgSha256=expected, runtime=runtime))
    require(len(assemblies) == 12, "Unexpected managed runtime closure")
    require(assemblies["Renci.SshNet.dll"] == "13d4d463f37e2976c932a2c83e8d6a473e21ec6cfc6da07fdd3d088e8d8cc5ac",
            "Stable assembly identity differs")
    with (BUILD / "qualification-signatures.txt").open("w", encoding="utf-8") as audit:
        subprocess.run(["dotnet", "nuget", "verify", *packages, "--all", "--verbosity", "normal"], stdout=audit,
                       stderr=subprocess.STDOUT, check=True)
    return dependencies, assemblies


def assemble():
    baseline_hash = digest(BASELINE.read_bytes())
    require(baseline_hash == "f4fc4ee844667c22f82a3a6ebe7a9d9bc136a2bc1bf149b225cfa0b9b40e174b", "Unexpected baseline archive")
    with zipfile.ZipFile(BASELINE) as archive:
        files = {entry.filename.replace("\\", "/"): archive.read(entry)
                 for entry in archive.infolist() if not entry.is_dir()}
    manifest = json.loads(files.pop("PACKAGE-MANIFEST.json"))
    files.pop("SHA256SUMS.txt")
    files.pop("RUN-SSH-LIFECYCLE-SL01-3.cmd")
    files["SL01-3-FIXTURE.txt"] = files["README.txt"]
    dependencies, assemblies = stable_assets(files, manifest)
    files["VT7.Host.exe"] = (BUILD / "bin/Release/VT7.Host.exe").read_bytes()
    files["VT7.Host.exe.config"] = (BUILD / "bin/Release/VT7.Host.exe.config").read_bytes()
    redirects = {item.find("{*}assemblyIdentity").get("name"): item.find("{*}bindingRedirect").get("newVersion")
                 for item in ET.fromstring(files["VT7.Host.exe.config"]).iterfind(".//{*}dependentAssembly")}
    require(redirects == {"System.Buffers": "4.0.5.0", "System.Memory": "4.0.5.0",
                          "System.Runtime.CompilerServices.Unsafe": "6.0.3.0"}, "Unexpected qualification binding redirects")
    files["symbols/VT7.Host.pdb"] = (BUILD / "bin/Release/VT7.Host.pdb").read_bytes()
    files["README.txt"] = (ROOT / "src/vt7/packaging/SSHNET-STABLE-README.txt").read_bytes()
    files["RUN-SSHNET-STABLE.cmd"] = (ROOT / "src/vt7/packaging/RUN-SSHNET-STABLE.cmd").read_bytes()
    files["Test-VT7SshStartupStalls.ps1"] = (ROOT / "tools/Test-VT7SshStartupStalls.ps1").read_bytes()
    files["NOTICE.md"] = (f"# Stable qualification archive\n\nThis archive uses SSH.NET 2026.0.1 from commit {COMMIT} "
                          "and the dependency versions in PACKAGE-MANIFEST.json. The following project notices "
                          "also cover earlier candidates.\n\n").encode() + files["NOTICE.md"]
    for key, expected in {
        "licenses/SSH.NET-LICENSE.txt": "84c79a38515de2833a7c353395e04056c0cbd77545d450fe216d569e1570b78e",
        "licenses/SSH.NET-THIRD-PARTY-NOTICES.txt": "9ce436c5811f18ba3deb9442dacdbad4fada7923cba5a582a4250a5e4b195426",
    }.items():
        require(digest(files[key]) == expected, "Stable source notice mismatch")
    source_files = list((ROOT / "src/vt7/VT7.Host").glob("*.cs"))
    source_files.extend((ROOT / "src/vt7/VT7.Host").glob("*.xaml"))
    source_files.extend(PROJECT.parent.glob("*.cs"))
    source_files.extend((PROJECT, PROJECT.parent / "packages.lock.json", PROJECT.parent / "Directory.Build.props",
                         ROOT / "src/vt7/Directory.Build.props", ROOT / "src/vt7/Directory.Build.targets",
                         ROOT / "src/vt7/packaging/RUN-SSHNET-STABLE.cmd", ROOT / "src/vt7/packaging/SSHNET-STABLE-README.txt",
                         ROOT / "tools/Test-VT7SshStartupStalls.ps1", ROOT / "tools/Verify-VT7.ps1",
                         ROOT / "src/vt7/VT7.Host/app.manifest", Path(__file__).resolve()))
    record = dict(schema="vt7-sshnet-stable-qualification-v1", package=NAME, targetAccepted=False,
                  productionPin="2026.0.1-prerelease.6", applicationVersion="0.16.0", nativeAbi=11,
                  targetFramework="net48", assemblyVersion="2026.0.1.1", sshNetPackage="2026.0.1",
                  sourceCommit=COMMIT, baselineArchiveSha256=baseline_hash,
                  configSha256=digest(files["VT7.Host.exe.config"]), bindingRedirects=redirects, dependencies=dependencies,
                  runtimeSha256=assemblies,
                  buildInputs={p.relative_to(ROOT).as_posix(): digest(p.read_bytes()) for p in sorted(source_files)})
    files["PACKAGE-MANIFEST.json"] = (json.dumps(record, indent=2) + "\n").encode()
    files["SHA256SUMS.txt"] = "".join(digest(files[n]) + "  " + n + "\n" for n in sorted(files)).encode()
    return files


def main():
    output = ROOT / "artifacts" / (NAME + ".zip")
    if output.exists():
        raise FileExistsError(output)
    build()
    files = assemble()
    with tempfile.TemporaryDirectory(prefix="stage ", dir=BUILD) as temp:
        stage = Path(temp)
        for name, contents in files.items():
            path = stage / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(contents)
        subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                        ROOT / "tools/Verify-VT7.ps1", "-BinaryDirectory", stage,
                        "-Configuration", "Release", "-AllowAnyCpuManaged"], check=True)
        environment = dict(os.environ, VT7_TEST_NO_PAUSE="1", VT7_TEST_OUTPUT_DIRECTORY=str(BUILD / "logs"))
        subprocess.run(["cmd.exe", "/d", "/c", "RUN-SSHNET-STABLE.cmd", "--self-test"], cwd=stage,
                       env=environment, check=True)
        candidate = stage / (NAME + ".zip")
        with zipfile.ZipFile(candidate, "x", compression=zipfile.ZIP_DEFLATED) as archive:
            for name, contents in sorted(files.items()):
                entry = zipfile.ZipInfo(name, (2026, 12, 2, 0, 0, 0))
                archive.writestr(entry, contents, compress_type=zipfile.ZIP_DEFLATED)
        with zipfile.ZipFile(candidate) as archive:
            require(len(archive.infolist()) == len(files) and
                    all(archive.read(n) == v for n, v in files.items()), "ZIP verification failed")
        # Windows rename fails if a competing packager already published this identity.
        candidate.rename(output)
    print(f"{output}\nSHA256 {digest(output.read_bytes())}\n{len(files)} files")


if __name__ == "__main__":
    main()
