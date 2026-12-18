"""Developer loopback check. Uses the issued SL01.3 0.2 ZIP, Windows x64 net48 and Paramiko 3.5.1."""

import argparse
from contextlib import ExitStack
import hashlib
import json
import logging
import os
from pathlib import Path
import re
import socket
import struct
import subprocess
import sys
import threading
import time
import uuid
import zipfile


ROOT = Path(__file__).resolve().parents[1]
PIN = "7cc4cde2a70e64748f266a86c843119c045bdda8a56a87cb065cc1282b05d64b"
BASELINE = ROOT / "artifacts/VT7-SSH-Lifecycle-SL01-3-0.2-x64.zip"
BASELINE_HASH = "f4fc4ee844667c22f82a3a6ebe7a9d9bc136a2bc1bf149b225cfa0b9b40e174b"
STABLE_PIN = "13d4d463f37e2976c932a2c83e8d6a473e21ec6cfc6da07fdd3d088e8d8cc5ac"
STABLE_UPDATES = {
    "Renci.SshNet.dll": STABLE_PIN,
    "Microsoft.Bcl.Cryptography.dll": "a11f8b5fcd8664156594c216a6d60852e06a17f9627edb74e3c7e1f9f00c7327",
    "System.Formats.Asn1.dll": "379526b7f6d3d84dd75e9838847991231e9cae8bc510ba1fea906de9e8f9674c",
}
EXPECTED = {"refused": "SocketException/ConnectionRefused", "graceful-close": "SshConnectionException/ConnectionLost",
            "reset": "SocketException/ConnectionReset", "stall": "SshOperationTimeoutException",
            "bad-banner": "SshConnectionException/ProtocolError", "rejected-key": "SshConnectionException/KeyExchangeFailed"}


def baseline_closure():
    if hashlib.sha256(BASELINE.read_bytes()).hexdigest() != BASELINE_HASH:
        raise ValueError("Unexpected reference package")
    closure = {}
    with zipfile.ZipFile(BASELINE) as archive:
        for item in archive.namelist():
            name = Path(item).name
            if name == "VT7.Host.exe.config" or (name.endswith(".dll") and
                    name.startswith(("System.", "Microsoft.", "Renci.", "BouncyCastle."))):
                if name in closure:
                    raise ValueError("Duplicate reference dependency: " + name)
                closure[name] = archive.read(item)
    if hashlib.sha256(closure["Renci.SshNet.dll"]).hexdigest() != PIN:
        raise ValueError("Unexpected SSH.NET assembly in the issued package")
    return closure


def build(args, run):
    sources = ROOT / "tools" / "SL01-4"
    exe = run / "NumericFallbackProbe.exe"
    issued = baseline_closure()
    expected = {name: hashlib.sha256(data).hexdigest() for name, data in issued.items()}
    if args.mode != "prerelease":
        expected.update(STABLE_UPDATES)
    if args.mode == "prototype":
        if not args.prototype_dll or not args.prototype_sha256:
            raise ValueError("Prototype mode requires the exact local build DLL and SHA256")
        expected["Renci.SshNet.dll"] = args.prototype_sha256.lower()
    elif args.prototype_dll or args.prototype_sha256:
        raise ValueError("Select prototype mode to load a local build")
    if args.mode != "prerelease" and args.binary_root is None:
        raise ValueError("Stable and prototype modes require the staged stable --binary-root")
    closure = {}
    for name, digest in expected.items():
        if args.mode == "prototype" and name == "Renci.SshNet.dll":
            data = args.prototype_dll.read_bytes()
        elif args.binary_root:
            data = (args.binary_root / name).read_bytes()
        else:
            data = issued[name]
        if hashlib.sha256(data).hexdigest() != digest:
            raise ValueError("Different reference dependency: " + name)
        destination = exe.with_suffix(".exe.config") if name == "VT7.Host.exe.config" else run / name
        destination.write_bytes(data)
        closure[name] = digest
    compiler = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    extra = ["/define:ORDERED_ENDPOINTS", sources / "ConnectorContractChecks.cs"] if args.mode == "prototype" else []
    subprocess.run([compiler, "/nologo", "/platform:x64", "/optimize+", "/out:" + str(exe),
                    "/r:" + str(run / "Renci.SshNet.dll"), "/r:System.Web.Extensions.dll",
                    *extra, sources / "NumericFallbackProbe.cs", sources / "HostnameFallbackOracle.cs"], check=True)
    return exe, closure


class Listener:
    def __init__(self, address, port, behavior, paramiko, key):
        self.behavior = behavior
        self.paramiko = paramiko
        self.key = key
        self.accepts = 0
        self.auth_requests = 0
        self.banners = 0
        self.failure = None
        self.done = threading.Event()
        self.thread = None
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        try:
            self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            self.sock.bind((address, port))
            self.port = self.sock.getsockname()[1]
            if behavior != "refused":
                self.start_listening(behavior)
        except BaseException:
            self.sock.close()
            raise

    def start_listening(self, behavior):
        self.behavior = behavior
        self.sock.listen(2)
        self.sock.settimeout(0.1)
        self.thread = threading.Thread(target=self.serve)
        self.thread.start()

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc_value, traceback):
        self.done.set()
        if self.thread is not None:
            self.thread.join(6)
            if self.thread.is_alive():
                self.sock.close()
                raise RuntimeError("Loopback peer did not settle")
        self.sock.close()
        if self.failure:
            raise RuntimeError("Loopback peer failed: " + self.failure)

    def serve(self):
        try:
            while not self.done.is_set():
                try:
                    client, _ = self.sock.accept()
                except socket.timeout:
                    continue
                with client:
                    self.accepts += 1
                    if self.behavior in ("healthy", "rejected-key"):
                        self.serve_ssh(client)
                    else:
                        self.serve_banner(client)
        except Exception as e:
            self.failure = type(e).__name__

    def serve_ssh(self, client):
        fixture = self
        paramiko = self.paramiko

        class NoShell(paramiko.ServerInterface):
            def check_auth_none(self, username):
                fixture.auth_requests += 1
                if fixture.behavior == "healthy" and username == "vt7-loopback":
                    return paramiko.AUTH_SUCCESSFUL
                return paramiko.AUTH_FAILED

        transport = paramiko.Transport(client)
        try:
            transport.add_server_key(self.key)
            transport.start_server(event=threading.Event(), server=NoShell())
            while transport.is_active() and not self.done.wait(0.02):
                pass
        finally:
            transport.close()
            transport.join(2)
            if transport.is_alive():
                raise RuntimeError("Paramiko worker did not settle")

    def serve_banner(self, client):
        # Observe the real SSH client banner before inducing any post-connect failure.
        client.settimeout(3)
        banner = b""
        while b"\n" not in banner and len(banner) < 512:
            piece = client.recv(128)
            if not piece:
                break
            banner += piece
        if not banner.startswith(b"SSH-2.0-") or b"\n" not in banner:
            raise ValueError("Missing client identification")
        self.banners += 1
        if self.behavior == "reset":
            client.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("HH", 1, 0))
        elif self.behavior == "stall":
            self.done.wait(12)
        elif self.behavior == "bad-banner":
            # A NUL in the identification must trigger a protocol error before EOF.
            client.sendall(b"SSH-2.0-\x00\r\n")
            self.done.wait(12)
        else:
            client.shutdown(socket.SHUT_WR)


def attempts_match(attempts, behavior, ordered):
    fallback = behavior == "refused"
    key_rejected = behavior == "rejected-key"
    outer_retry = fallback and not ordered
    expected_count = 2 if outer_retry else 1
    if [a["index"] for a in attempts] != list(range(expected_count)):
        return False
    if outer_retry:
        first = attempts[0]
        if (not first["retry"] or first["errors"] != [EXPECTED["refused"]] or
                first["connected"] or first["identified"] or first["sawKey"]):
            return False
    final = attempts[-1]
    if ordered:
        selected = 1 if fallback else 0
        if final["socketAfterConnect"] != selected:
            return False
        if final["socketAtKey"] != (selected if (fallback or key_rejected) else None):
            return False
        if final["sawKey"] and not final["originalHostname"]:
            return False
    return (not final["retry"] and final["connected"] == fallback and final["trusted"] == fallback and
            final["sawKey"] == (fallback or key_rejected) and final["identified"] == (fallback or key_rejected) and
            bool(final["errors"]) != fallback)


def connect(exe, port, trusted_key, selected=None):
    args = [exe, str(port), trusted_key.get_base64()]
    if selected is not None:
        args.append(str(selected))
    result = subprocess.run(args, capture_output=True, text=True, timeout=16, check=True)
    return [json.loads(line) for line in result.stdout.splitlines()]


def verify_loaded(attempts, closure):
    loaded = attempts[-1].pop("loaded")
    for attempt in attempts[:-1]:
        attempt.pop("loaded")
    if (loaded.get("Renci.SshNet.dll") != closure["Renci.SshNet.dll"] or
            any(closure.get(name) != digest for name, digest in loaded.items())):
        raise ValueError("Unexpected loaded dependency")
    return loaded


def run_case(exe, behavior, paramiko, healthy_key, rejected_key, closure, ordered):
    with ExitStack() as peers:
        second = peers.enter_context(Listener("127.0.0.1", 0, "healthy", paramiko, healthy_key))
        first = peers.enter_context(Listener("127.0.0.2", second.port, behavior, paramiko, rejected_key))
        start = time.monotonic()
        attempts = connect(exe, second.port, healthy_key)
    # All fixture threads have now joined. These counts come from the peer side.
    fallback = behavior == "refused"
    key_rejected = behavior == "rejected-key"
    loaded = verify_loaded(attempts, closure)
    elapsed_ms = round((time.monotonic() - start) * 1000)
    routing = (attempts_match(attempts, behavior, ordered) and
               first.accepts == (0 if fallback else 1) and second.accepts == int(fallback) and
               first.banners == int(not fallback and not key_rejected) and
               first.auth_requests == 0 and second.auth_requests == int(fallback) and
               (behavior != "stall" or elapsed_ms >= 7900))
    outcome = (attempts[0]["errors"][:1] == ([] if fallback and ordered else [EXPECTED[behavior]]))
    return dict(case=behavior, passed=routing and outcome, routingPassed=routing, expectedPublicOutcomePassed=outcome,
                firstAccepts=first.accepts, secondAccepts=second.accepts,
                firstClientBanners=first.banners, firstAuthRequests=first.auth_requests,
                secondAuthRequests=second.auth_requests, attempts=attempts, loadedDependencies=loaded,
                elapsedMs=elapsed_ms)


def run_trust_retry(exe, paramiko, known_key, other_key, closure):
    # Make the original first choice newly reachable before the fresh connection.
    # The second invocation receives only the address observed at the key callback.
    with ExitStack() as peers:
        second = peers.enter_context(Listener("127.0.0.1", 0, "healthy", paramiko, known_key))
        first = peers.enter_context(Listener("127.0.0.2", second.port, "refused", paramiko, other_key))
        initial = connect(exe, second.port, other_key)
        initial_loaded = verify_loaded(initial, closure)
        selection = initial[0]["socketAtKey"]
        if (len(initial) != 1 or selection != 1 or not initial[0]["originalHostname"] or
                initial[0]["errors"][:1] != [EXPECTED["rejected-key"]] or first.accepts or second.auth_requests):
            raise ValueError("Probe did not observe the selected second peer at key rejection")
        first.start_listening("healthy")
        resumed = connect(exe, second.port, known_key, selected=selection)
        resumed_loaded = verify_loaded(resumed, closure)
    passed = (len(resumed) == 1 and resumed[0]["connected"] and resumed[0]["trusted"] and
              resumed[0]["originalHostname"] and resumed[0]["socketAfterConnect"] == selection and
              resumed[0]["socketAtKey"] == selection and first.accepts == 0 and
              second.accepts == 2 and second.auth_requests == 1)
    return dict(case="selected-trust-retry", passed=passed, firstAccepts=first.accepts,
                secondAccepts=second.accepts, secondAuthRequests=second.auth_requests,
                initial=initial, resumed=resumed, loadedDependencies={"initial": initial_loaded, "resumed": resumed_loaded})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--mode", choices=("prerelease", "stable", "prototype"), default="prerelease")
    parser.add_argument("--binary-root", type=Path, help="Staged managed DLLs and VT7.Host.exe.config")
    parser.add_argument("--prototype-dll", type=Path, help="Unpublished build containing the connector API")
    parser.add_argument("--prototype-sha256", help="SHA256 from the independent local prototype build")
    parser.add_argument("--paramiko-path", type=Path, help="Local verified fixture dependencies")
    args = parser.parse_args()
    if args.paramiko_path:
        sys.path.insert(0, str(args.paramiko_path.resolve()))
    import paramiko
    if paramiko.__version__ != "3.5.1":
        raise ValueError("Use the existing SL01.3 Paramiko 3.5.1 fixture environment")
    logging.getLogger("paramiko").addHandler(logging.NullHandler())
    logging.getLogger("paramiko").propagate = False
    run = ROOT / "artifacts/vt7" / ("sl01-4-fallback-" + args.mode + "-" + uuid.uuid4().hex)
    run.mkdir()
    evidence = dict(schema="vt7-ssh-address-fallback-v2", mode=args.mode, paramiko=paramiko.__version__, cases=[])
    path = run / "results.json"
    phase = "build"
    try:
        exe, closure = build(args, run)
        evidence.update(archiveSha256=BASELINE_HASH, referenceClosure=closure)
        phase = "identity"
        identity = json.loads(subprocess.check_output([exe, "--identity"], timeout=8, text=True))
        evidence["identity"] = identity
        if identity["sha256"] != closure["Renci.SshNet.dll"] or not identity["x64"]:
            raise ValueError("Unexpected loaded assembly or process architecture")
        phase = "hostname-oracle"
        def run_checks(switch, timeout):
            output = subprocess.run([exe, switch], capture_output=True, timeout=timeout, text=True)
            if output.returncode == 0:
                return json.loads(output.stdout)
            # Retain the public exception types without arbitrary messages or paths.
            classes = re.findall(r"\b(?:System|Renci)\.[A-Za-z.]*Exception\b", output.stderr)
            return ["FAIL " + switch + " exit=" + str(output.returncode) + " errors=" +
                    ",".join(dict.fromkeys(classes))]

        evidence["hostnameOracle"] = run_checks("--hostname-oracle", 45)
        for line in evidence["hostnameOracle"]:
            print(line, flush=True)
        held = [line for line in evidence["hostnameOracle"] if line.startswith("hostname.FirstWithholdsBanner ")]
        evidence["hostnameTimeoutContractPassed"] = len(held) == 1 and held[0].endswith(" result=SshOperationTimeoutException")
        if args.mode == "prototype":
            phase = "connector-contract"
            evidence["connectorContract"] = run_checks("--connector-contract", 60)
            for line in evidence["connectorContract"]:
                print(line, flush=True)
        healthy_key, rejected_key = paramiko.RSAKey.generate(2048), paramiko.RSAKey.generate(2048)
        for case in EXPECTED:
            phase = case
            report = run_case(exe, case, paramiko, healthy_key, rejected_key, closure, args.mode == "prototype")
            evidence["cases"].append(report)
            print(json.dumps({k: v for k, v in report.items() if k != "loadedDependencies"}), flush=True)
        if args.mode == "prototype":
            phase = "selected-trust-retry"
            report = run_trust_retry(exe, paramiko, healthy_key, rejected_key, closure)
            evidence["cases"].append(report)
            print(json.dumps({k: v for k, v in report.items() if k != "loadedDependencies"}), flush=True)
        evidence["passed"] = (all(case["passed"] for case in evidence["cases"]) and
                              evidence["hostnameTimeoutContractPassed"] and
                              all("FAIL" not in line for line in evidence.get("connectorContract", [])) and
                              all("FAIL" not in line for line in evidence["hostnameOracle"]))
    except Exception as error:
        evidence.update(passed=False, failedPhase=phase, failure=type(error).__name__)
        raise
    finally:
        path.write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")
        print(path, flush=True)
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
