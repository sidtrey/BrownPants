"""Exercise the Spec Kit URL installer using only a locally built release archive."""
import os
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from threading import Thread


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def run(archive):
    payload = archive.read_bytes()
    requests = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path != "/" + archive.name:
                self.send_error(404)
                return
            requests.append(self.path)
            self.send_response(200)
            self.send_header("Content-Type", "application/zip")
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            self.wfile.write(payload)

        def log_message(self, *_):
            pass

    with TemporaryDirectory(prefix="brownpants-url-") as folder:
        root = Path(folder)
        env = dict(os.environ, NO_PROXY="127.0.0.1,localhost", no_proxy="127.0.0.1,localhost",
                   PYTHONUTF8="1", NO_COLOR="1")

        def specify(*args, answer=""):
            result = subprocess.run(["specify", *args], cwd=root, env=env, input=answer,
                                    capture_output=True, text=True, encoding="utf-8",
                                    errors="replace", timeout=90)
            check(result.returncode == 0, result.stdout + result.stderr)
            return result.stdout

        specify("init", "--here", "--integration", "copilot", "--non-interactive", "--ignore-agent-tools")
        skills = root / ".github/skills"
        core = {path.relative_to(root): path.read_bytes() for path in skills.rglob("SKILL.md")}
        check(core, "No core Copilot skills")
        config = root / ".specify/extensions.yml"
        installed = root / ".specify/extensions/brownpants"

        def registered():
            return {p.name for p in skills.glob("speckit-brownpants*")}

        with HTTPServer(("127.0.0.1", 0), Handler) as server:
            worker = Thread(target=server.serve_forever, daemon=True)
            worker.start()
            try:
                url = f"http://127.0.0.1:{server.server_port}/{archive.name}"
                specify("extension", "add", "brownpants", "--from", url, answer="n\n")
                check(not requests and not registered() and not installed.exists(), "Declined install changed project")
                specify("extension", "add", "brownpants", "--from", url, answer="y\n")
            finally:
                server.shutdown()
                worker.join()
        check(requests, "Installer never downloaded the release")
        check(not (installed / ".specify-dev").exists(), "Unexpected development installation")
        check(registered() == {"speckit-brownpants-" + name for name in ("context", "handoff", "bug-evidence")},
              "Unexpected full profile skills")
        hooks = config.read_text(encoding="utf-8")
        check(hooks.count("command: speckit.brownpants.") == 11, "Missing lifecycle registrations")
        specify("extension", "remove", "brownpants", "--force")
        check(not installed.exists() and not registered(), "Removal left extension files or skills")
        check(not config.exists() or "brownpants" not in config.read_text(encoding="utf-8"),
              "Removal left BrownPants hooks")
        status = Path(__file__).resolve().parents[1] / "integrations/speckit-status"
        specify("extension", "add", str(status), "--dev")
        check(registered() == {"speckit-brownpants-handoff"}, "Unexpected restricted profile skills")
        check("hooks: {}" in config.read_text(encoding="utf-8"), "Unexpected restricted profile hooks")
        check(all((root / name).read_bytes() == content for name, content in core.items()),
              "A core skill changed during the profile switch")
        print("Verified declined download, archive install, removal, status-only install and core skill preservation.")


if __name__ == "__main__":
    run(Path(sys.argv[1]).resolve(strict=True))
