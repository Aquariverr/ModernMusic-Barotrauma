"""Exercise the packaged bridge through the game-facing protocol using a fresh, anonymous session."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import subprocess
import urllib.error
import urllib.parse
import urllib.request


def main():
    options = argparse.ArgumentParser()
    options.add_argument("--live", action="store_true", help="also check the three online music services")
    helper = Path("Bridge/ModernMusic.Bridge.exe") if os.name == "nt" else Path("Linux/Bridge/ModernMusic.Bridge")
    options.add_argument("--bridge", type=Path, default=Path(__file__).resolve().parents[1] /
                         "dist" / "Modern Music" / helper)
    args = options.parse_args()
    # Exercise the shipped executable with only system tools on its search path.
    env = os.environ.copy()
    env.pop("JAVA_HOME", None)
    env["PATH"] = str(Path(os.environ["SystemRoot"]) / "System32") if os.name == "nt" else os.defpath
    env["DOTNET_ROOT"] = env["DOTNET_ROOT_X64"] = str(args.bridge.parent / "unused-runtime")
    proc = subprocess.Popen([str(args.bridge.resolve()), "--port", "0"], env=env,
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    try:
        line = proc.stdout.readline().decode("ascii").strip().split()
        assert len(line) == 3 and line[0] == "READY", "Bridge startup failed"
        _, port, token = line
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

        def call(path, *, values=None, method="GET", body=None, auth=True, expected=200, binary=False):
            target = f"http://127.0.0.1:{port}{path}"
            if values:
                target += "?" + urllib.parse.urlencode(values)
            headers = {"Authorization": f"Bearer {token}"} if auth else {}
            request = urllib.request.Request(target, data=body, method=method, headers=headers)
            try:
                response = opener.open(request, timeout=130)
            except urllib.error.HTTPError as exc:
                response = exc
            with response:
                payload = response.read()
                if response.status != expected:
                    code = json.loads(payload).get("error", "unknown")
                    raise RuntimeError(f"{path}: {response.status} {code}")
                return payload if binary else json.loads(payload)

        assert call("/health")["protocol"] == 1
        assert call("/health", auth=False, expected=403)["error"] == "forbidden"
        for name in ("netease", "qq", "kugou"):
            platform = {"platform": name}
            assert not call("/account", values=platform)["loggedIn"]
            assert not call("/account/logout", values=platform, method="POST")["loggedIn"]
            assert call("/account/poll", values={**platform, "challenge":"stale"}, method="POST")["state"] == "expired"
            assert call("/account/cookie", values=platform, body=b"invalid", method="POST", expected=400)["error"] == "invalid_cookie"
            assert call("/search", values={**platform, "limit":"50", "q":"a"}, expected=400)["error"] == "invalid_input"
        assert call("/cover", values={"url":"http://localhost/image"}, expected=400)["error"] == "invalid_input"
        assert call("/lyrics", values={"platform":"bilibili", "id":"av42"}) == {"lines": []}
        assert call("/player/stop", values={"gen":1}, method="POST")["gen"] == 1
        print("PASS packaged startup, protected endpoints, guest accounts, input validation and player routing.", flush=True)
        if args.live:
            sources = {"netease":"347230", "qq":"0039MnYb0qxYhV", "kugou":"A331C7D3DC826D784124C8DC9284436F"}

            def probe(name):
                platform = {"platform":name}
                page = call("/search", values={**platform, "q":"hello", "limit":5})
                assert page["tracks"] and page["tracks"][0]["platform"] == name
                track = call("/import", values={**platform, "kind":"song", "q":sources[name]})["tracks"][0]
                selected = {**platform, "id":track["id"]}
                lines = call("/lyrics", values=selected)["lines"]
                if track["artwork"]:
                    assert len(call("/cover", values={"url":track["artwork"]}, binary=True)) > 128
                print(f"PASS {name} search={len(page['tracks'])}, track={track['id']}, lyric lines={len(lines)}.", flush=True)
                try:
                    audio = call("/audio", values=selected, binary=True)
                except RuntimeError as exc:
                    if str(exc).endswith(("auth_required","trial_only","auth_expired","unavailable")):
                        print(f"{name} guest playback status for sample: {exc}.", flush=True)
                        return False
                    raise
                assert len(audio) > 4096
                print(f"PASS {name} audio bytes={len(audio)}.", flush=True)
                return True

            with ThreadPoolExecutor(max_workers=3) as pool:
                checks = {name:pool.submit(probe, name) for name in sources}
                failures = []
                played = False
                for source, result in checks.items():
                    try:
                        played |= result.result()
                    except Exception as error:
                        failures.append(f"{source} {error}")
                if failures:
                    raise RuntimeError(" | ".join(failures))
                assert played, "None of the public probe songs supplied a full audio stream"
    finally:
        proc.stdin.close()
        try:
            proc.wait(8)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()
            raise AssertionError("Bridge outlived its host pipe")
        proc.stdout.close()
    assert proc.returncode == 0
    print("PASS host disconnect shuts down bridge.")


if __name__ == "__main__":
    main()
