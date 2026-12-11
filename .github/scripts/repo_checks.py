#!/usr/bin/env python3
#
# Copyright (c) 2026 LG Electronics Inc.
#
# SPDX-License-Identifier: MIT
#
"""Repository checks that run without a Unity editor.

Usage:
  python3 .github/scripts/repo_checks.py [--base REF] [--offline] [CHECK ...]

CHECK is any of: meta shaders new-files files lfs packages docs versions json
(default: all). --base limits the new-file checks (license header, BOM,
final newline, tabs, file size) to files added or modified since REF.
Allowlists live in .github/repo-checks.json.
"""

import argparse
import json
import os
import re
import subprocess
import sys
from collections import defaultdict

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
CONFIG_PATH = os.path.join(ROOT, ".github", "repo-checks.json")
IN_GITHUB = os.environ.get("GITHUB_ACTIONS") == "true"

TEXT_EXTENSIONS = (
    ".cs", ".cpp", ".h", ".hpp", ".shader", ".compute", ".hlsl", ".cginc",
    ".md", ".sh", ".py", ".yml", ".yaml", ".json", ".txt", ".asmdef", ".asmref",
    ".uss", ".uxml", ".xml", ".proto",
)
LICENSE_EXTENSIONS = (".cs", ".cpp", ".h", ".hpp", ".shader", ".compute", ".hlsl", ".cginc", ".sh", ".py")
TAB_INDENT_EXTENSIONS = (".cs",)
UNITY_SERIALIZED_EXTENSIONS = (
    ".unity", ".prefab", ".asset", ".mat", ".anim", ".controller", ".overrideController",
    ".physicMaterial", ".physicsMaterial", ".lighting", ".renderTexture", ".mask",
    ".playable", ".signal", ".preset", ".spriteatlas", ".terrainlayer", ".mixer",
)


class Report:
    def __init__(self):
        self.errors = 0
        self.warnings = 0

    def _emit(self, level, check, msg, path=None, line=None):
        if IN_GITHUB:
            loc = ""
            if path:
                loc = f" file={path}"
                if line:
                    loc += f",line={line}"
                loc += ","
            else:
                loc = " "
            print(f"::{level}{loc}title={check}::{msg}")
        else:
            where = f"{path}:{line}" if path and line else (path or "")
            print(f"[{level.upper()}] {check}: {where} {msg}".rstrip())

    def error(self, check, msg, path=None, line=None):
        self.errors += 1
        self._emit("error", check, msg, path, line)

    def warning(self, check, msg, path=None, line=None):
        self.warnings += 1
        self._emit("warning", check, msg, path, line)


def git(*args, input_text=None, check=True):
    result = subprocess.run(["git", *args], cwd=ROOT, input=input_text, capture_output=True, text=True)
    if check and result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed: {result.stderr.strip()}")
    return result.stdout


def tracked_files():
    return [f for f in git("ls-files", "-z").split("\0") if f]


def read_bytes(path):
    try:
        with open(os.path.join(ROOT, path), "rb") as handle:
            return handle.read()
    except (FileNotFoundError, IsADirectoryError):
        return None


def read_text(path):
    data = read_bytes(path)
    return None if data is None else data.decode("utf-8-sig", errors="replace")


def under(path, prefixes):
    return any(path.startswith(p) for p in prefixes)


def lfs_paths(files):
    out = git("check-attr", "filter", "--stdin", "-z", input_text="\0".join(files)).split("\0")
    return {out[i] for i in range(0, len(out) - 2, 3) if out[i + 2] == "lfs"}


def changed_files(base):
    """Files added (A) or modified (M) between merge-base(base, HEAD) and HEAD."""
    if not base or re.fullmatch(r"0+", base):
        return None
    if subprocess.run(["git", "cat-file", "-e", f"{base}^{{commit}}"], cwd=ROOT, capture_output=True).returncode != 0:
        print(f"base {base} is not in this clone (force push or shallow fetch); changed-file checks skipped")
        return None
    merge_base = git("merge-base", base, "HEAD", check=False).strip() or base
    status = git("diff", "--name-status", "-z", "--no-renames", merge_base, "HEAD")
    parts = [p for p in status.split("\0") if p]
    result = {}
    for i in range(0, len(parts) - 1, 2):
        if parts[i] in ("A", "M"):
            result[parts[i + 1]] = parts[i]
    return result


# --------------------------------------------------------------------------- meta

def is_hidden_for_unity(path):
    return any(part.startswith(".") or part.endswith("~") for part in path.split("/"))


def check_meta(rep, files, cfg):
    tracked = set(files)
    assets, dirs = set(), set()
    for f in files:
        if not f.startswith("Assets/") or f.endswith(".meta") or is_hidden_for_unity(f):
            continue
        assets.add(f)
        parts = f.split("/")
        for i in range(2, len(parts)):
            dirs.add("/".join(parts[:i]))

    wanted = sorted(a + ".meta" for a in assets | dirs)
    ignored = set(git("check-ignore", "--no-index", "--stdin", input_text="\n".join(wanted), check=False).split("\n"))
    for meta in wanted:
        if meta not in tracked and meta not in ignored:
            rep.error("meta", "missing .meta file (Unity will generate a new GUID on every clone)", meta[:-5])

    metas = [f for f in files if f.startswith("Assets/") and f.endswith(".meta")]
    guids = defaultdict(list)
    for meta in metas:
        target = meta[:-5]
        if target not in assets and target not in dirs and not is_hidden_for_unity(target):
            rep.error("meta", "orphan .meta file (its asset is not tracked)", meta)
        text = read_text(meta)
        if text is None:
            continue
        match = re.search(r"^guid: *([0-9a-f]{32})\s*$", text, re.M)
        if not match:
            rep.error("meta", "missing or malformed guid", meta)
            continue
        guids[match.group(1)].append(meta)

    for guid, owners in guids.items():
        if len(owners) > 1:
            for owner in owners:
                rep.error("meta", f"duplicate guid {guid} shared with {', '.join(o for o in owners if o != owner)}", owner)


# ------------------------------------------------------------------------ shaders

def strip_comments(src):
    src = re.sub(r"/\*.*?\*/", lambda m: "\n" * m.group(0).count("\n"), src, flags=re.S)
    return re.sub(r"//[^\n]*", "", src)


def line_of(src, index):
    return src.count("\n", 0, index) + 1


def check_shaders(rep, files, cfg):
    scfg = cfg.get("shaders", {})
    legacy_ok = set(scfg.get("legacy_sampler_allowed", []))
    target_ok = set(scfg.get("compute_missing_target_allowed", []))
    renderers_ok = set(scfg.get("compute_missing_only_renderers_allowed", []))

    for f in files:
        ext = os.path.splitext(f)[1]
        if ext not in (".shader", ".compute", ".hlsl", ".cginc") or under(f, ["Assets/Plugins/"]):
            continue
        raw = read_text(f)
        if raw is None:
            continue
        src = strip_comments(raw)

        def forbid(pattern, msg):
            for m in re.finditer(pattern, src):
                rep.error("shaders", msg, f, line_of(src, m.start()))

        forbid(r"\b(CGPROGRAM|ENDCG|CGINCLUDE)\b", "use HLSLPROGRAM/ENDHLSL (URP), not CG blocks")
        forbid(r"\bUnityObjectToClipPos\b", "use TransformObjectToHClip() (URP)")
        forbid(r'#include\s+"Unity(CG|ShaderVariables)\.cginc"', "built-in pipeline include; use URP ShaderLibrary")

        if f not in legacy_ok:
            forbid(r"\bsampler2D\b", "use TEXTURE2D()/SAMPLER() macros instead of sampler2D")
            forbid(r"\btex2D\s*\(", "use SAMPLE_TEXTURE2D() instead of tex2D()")

        if ext == ".shader":
            for m in re.finditer(r"\bSubShader\b", src):
                block = src[m.end():m.end() + 2000]
                tags = re.search(r"\bTags\s*\{([^}]*)\}", block)
                if not tags or not re.search(r'"RenderPipeline"\s*=\s*"UniversalPipeline"', tags.group(1)):
                    rep.error("shaders", 'SubShader needs Tags { "RenderPipeline" = "UniversalPipeline" }', f, line_of(src, m.start()))

        if ext in (".hlsl", ".cginc"):
            forbid(r"#pragma\s+kernel\b", "#pragma kernel belongs in the root .compute file, not an include")

        if ext == ".compute":
            if not re.search(r"#pragma\s+kernel\b", src):
                rep.error("shaders", "compute shader declares no #pragma kernel", f)
            if f not in target_ok and not re.search(r"#pragma\s+target\s+\d", src):
                rep.error("shaders", "compute shader needs #pragma target 4.5", f)
            if f not in renderers_ok and not re.search(r"#pragma\s+only_renderers\b", src):
                rep.error("shaders", "compute shader needs #pragma only_renderers d3d11 vulkan metal", f)


# ---------------------------------------------------------------------- new files

def check_new_files(rep, files, cfg, changes):
    if changes is None:
        print("new-files: no usable --base, skipped")
        return
    third_party = cfg.get("third_party_paths", [])
    lfs = lfs_paths(list(changes))
    for path, status in sorted(changes.items()):
        data = read_bytes(path)
        if data is None or path in lfs:
            continue
        ext = os.path.splitext(path)[1]
        if status == "A" and ext in TEXT_EXTENSIONS and not under(path, third_party):
            if data.startswith(b"\xef\xbb\xbf"):
                rep.error("new-files", "new text file starts with a UTF-8 BOM", path)
            if data and not data.endswith(b"\n"):
                rep.error("new-files", "new text file has no final newline", path)
            if ext in LICENSE_EXTENSIONS and b"SPDX-License-Identifier" not in data[:1024]:
                rep.error("new-files", "new source file has no SPDX-License-Identifier header", path)
            if ext in TAB_INDENT_EXTENSIONS:
                for no, line in enumerate(data.decode("utf-8", errors="replace").split("\n"), 1):
                    if re.match(r"^ {2,}\S", line) and not line.lstrip().startswith("*"):
                        rep.error("new-files", "indent with tabs, not spaces", path, no)
                        break


# -------------------------------------------------------------------------- files

def check_files(rep, files, cfg, changes):
    fcfg = cfg.get("files", {})
    lfs = lfs_paths(files)
    limit = fcfg.get("max_non_lfs_mb", 5) * 1024 * 1024
    crlf_ok = fcfg.get("crlf_allowed_paths", [])
    forbidden = [re.compile(p) for p in fcfg.get("forbidden_tracked_patterns", [])]

    for f in files:
        for pattern in forbidden:
            if pattern.search(f):
                rep.error("files", f"tracked file matches forbidden pattern {pattern.pattern}", f)

    size_scope = files if changes is None else [f for f in changes if f in set(files)]
    for f in size_scope:
        path = os.path.join(ROOT, f)
        if f not in lfs and os.path.isfile(path) and os.path.getsize(path) > limit:
            if changes is None:
                rep.warning("files", f"{os.path.getsize(path) // 1048576} MB file outside Git LFS", f)
            else:
                rep.error("files", f"{os.path.getsize(path) // 1048576} MB file outside Git LFS; add it to .gitattributes", f)

    for f in files:
        ext = os.path.splitext(f)[1]
        if f in lfs:
            continue
        if ext in TEXT_EXTENSIONS and not under(f, crlf_ok):
            data = read_bytes(f)
            if data and b"\r\n" in data:
                rep.error("files", "CRLF line endings", f)
        if ext in UNITY_SERIALIZED_EXTENSIONS:
            data = read_bytes(f)
            if data and b"\0" in data[:8192]:
                rep.error("files", "binary Unity asset; keep Asset Serialization on Force Text", f)

    allowed_ignored = set(fcfg.get("tracked_but_ignored_allowed", []))
    for f in git("ls-files", "-ci", "--exclude-standard").splitlines():
        if f and f not in allowed_ignored:
            rep.error("files", "tracked file matches .gitignore (git rm --cached, or fix .gitignore)", f)


# ---------------------------------------------------------------------------- lfs

def check_lfs(rep, files, cfg):
    paths = sorted(lfs_paths(files))
    if not paths:
        return
    # Index entries, not the working tree: a checkout with LFS smudging shows real content on disk.
    out = git("ls-files", "-s", "-z", "--", *paths).split("\0")
    blobs = {e.split("\t", 1)[1]: e.split()[1] for e in out if "\t" in e}
    sizes = git("cat-file", "--batch-check", input_text="\n".join(blobs.values()) + "\n").splitlines()
    for (path, sha), line in zip(blobs.items(), sizes):
        size = int(line.split()[2]) if len(line.split()) == 3 else -1
        head = b""
        if 0 < size < 1024:
            head = subprocess.run(["git", "cat-file", "blob", sha], cwd=ROOT, capture_output=True).stdout
        if not head.startswith(b"version https://git-lfs.github.com/spec/"):
            rep.error("lfs", "file matches an LFS rule in .gitattributes but was committed as a normal blob", path)


# ----------------------------------------------------------------------- packages

def ls_remote(url, ref):
    out = subprocess.run(
        ["git", "ls-remote", url, f"refs/tags/{ref}", f"refs/tags/{ref}^{{}}", f"refs/heads/{ref}"],
        capture_output=True, text=True, timeout=60,
    )
    if out.returncode != 0:
        raise RuntimeError(out.stderr.strip())
    refs = dict(reversed(line.split("\t")) for line in out.stdout.splitlines() if "\t" in line)
    return refs.get(f"refs/tags/{ref}^{{}}") or refs.get(f"refs/tags/{ref}") or refs.get(f"refs/heads/{ref}")


def check_packages(rep, files, cfg, offline):
    manifest_path, lock_path = "Packages/manifest.json", "Packages/packages-lock.json"
    manifest = json.loads(read_text(manifest_path))["dependencies"]
    lock = json.loads(read_text(lock_path))["dependencies"]

    for name, value in manifest.items():
        if value.startswith("file:"):
            rep.error("packages", f"{name} points to a local path ({value}); CI and other clones cannot resolve it", manifest_path)
            continue
        entry = lock.get(name)
        if entry is None:
            rep.error("packages", f"{name} is in manifest.json but missing from packages-lock.json; open the project once to update the lock", lock_path)
            continue
        if entry.get("depth") == 0 and entry.get("version") != value:
            rep.error("packages", f"{name}: lock has {entry.get('version')} but manifest has {value}", lock_path)
        if not re.match(r"^(https?|git|ssh)[:+]", value):
            continue
        url, _, fragment = value.partition("#")
        url = url.split("?")[0]
        if not fragment:
            rep.warning("packages", f"{name} is not pinned to a tag or branch", manifest_path)
            continue
        if offline:
            continue
        try:
            sha = ls_remote(url, fragment)
        except Exception as exc:  # network trouble is not a repo defect
            rep.warning("packages", f"{name}: could not query {url}: {exc}")
            continue
        if sha is None:
            rep.error("packages", f"{name}: ref '{fragment}' does not exist in {url}", manifest_path)
        elif entry.get("hash") and entry["hash"] != sha:
            rep.error("packages", f"{name}: lock hash {entry['hash'][:10]} != {fragment} ({sha[:10]}); re-resolve the package", lock_path)


# --------------------------------------------------------------------------- docs

MD_LINK = re.compile(r"!?\[[^\]]*\]\(\s*<?([^)\s>]+)>?(?:\s+\"[^\"]*\")?\s*\)")
REPO_PATH = re.compile(r"`((?:Assets|Packages|ProjectSettings|scripts|Docker|Release|\.github|\.claude)/[^`\s*<>{}]+)`")


def check_docs(rep, files, cfg):
    dcfg = cfg.get("docs", {})
    ignore_paths = dcfg.get("ignore_paths", [])
    ignore_base = re.compile(dcfg.get("ignore_basename_regex", r"$^"))
    docs = [f for f in files if f.endswith(".md") and not under(f, cfg.get("third_party_paths", []))]

    # Judge against tracked files, not the working tree: git-ignored local folders
    # (e.g. the installed PhysX backend) must not make a link look valid.
    tracked = set(files)
    tracked_dirs = {"/".join(f.split("/")[:i]) for f in files for i in range(1, f.count("/") + 1)}

    def exists(path):
        path = path.rstrip("/")
        return path in tracked or path in tracked_dirs or path in ("", ".")

    for f in docs:
        text = read_text(f) or ""
        no_fences = re.sub(r"```.*?```", lambda m: "\n" * m.group(0).count("\n"), text, flags=re.S)
        for m in MD_LINK.finditer(no_fences):
            url = m.group(1).split("#")[0].split("?")[0]
            if not url or re.match(r"^[a-zA-Z][a-zA-Z0-9+.-]*:", url) or url.startswith("//"):
                continue
            target = url.lstrip("/") if url.startswith("/") else os.path.normpath(os.path.join(os.path.dirname(f), url))
            if under(target, ignore_paths) or ignore_base.search(os.path.basename(target.rstrip("/"))):
                continue
            if not exists(target):
                rep.error("docs", f"broken link: {url}", f, line_of(no_fences, m.start()))
        for m in REPO_PATH.finditer(text):
            path = m.group(1).rstrip(".,:;)")
            if under(path, ignore_paths) or ignore_base.search(os.path.basename(path.rstrip("/"))):
                continue
            if any(c in path for c in "*?$"):
                continue
            if not exists(path):
                rep.error("docs", f"referenced path does not exist: {path}", f, line_of(text, m.start()))


# ----------------------------------------------------------------------- versions

def check_versions(rep, files, cfg):
    project_version = re.search(r"^m_EditorVersion:\s*(\S+)", read_text("ProjectSettings/ProjectVersion.txt"), re.M).group(1)
    manifest = json.loads(read_text("Packages/manifest.json"))["dependencies"]

    scan = [f for f in files if (f.endswith((".md", ".yml", ".yaml", ".sh")) or os.path.basename(f) == "Dockerfile")
            and not under(f, cfg.get("third_party_paths", []) + ["ProjectSettings/"])]
    for f in scan:
        text = read_text(f) or ""
        for m in re.finditer(r"\b6000\.\d+\.\d+[abfp]\d+\b", text):
            if m.group(0) != project_version:
                rep.error("versions", f"mentions Unity {m.group(0)} but ProjectVersion.txt is {project_version}", f, line_of(text, m.start()))

    arch = read_text("ARCHITECTURE.md")
    if arch is None:
        return
    for m in re.finditer(r"^\|\s*`(com\.[^`]+)`\s*\|\s*([^|\n]+?)\s*\|", arch, re.M):
        name, cell = m.group(1), m.group(2)
        actual = manifest.get(name)
        line = line_of(arch, m.start())
        if actual is None:
            rep.error("versions", f"{name} is listed but not in Packages/manifest.json", "ARCHITECTURE.md", line)
            continue
        if re.fullmatch(r"\d[\w.\-]*", cell) and cell != actual:
            rep.error("versions", f"{name} listed as {cell}, manifest.json has {actual}", "ARCHITECTURE.md", line)
        tag = re.search(r"#(upm/[^`\s)]+)", cell)
        if tag and not actual.endswith("#" + tag.group(1)):
            rep.error("versions", f"{name} listed as #{tag.group(1)}, manifest.json has {actual}", "ARCHITECTURE.md", line)

    # The "Third-party libraries in `Assets/Plugins/`" table names each library as "<Name> <version>",
    # which must match a tracked Assets/Plugins/<Name>.<version>/ directory.
    lines = arch.split("\n")
    start = next((i for i, l in enumerate(lines) if "Third-party libraries in `Assets/Plugins/`" in l), None)
    if start is not None:
        in_table = False
        for i in range(start + 1, len(lines)):
            if not lines[i].startswith("|"):
                if in_table:
                    break
                continue
            in_table = True
            row = re.match(r"^\|\s*([A-Za-z][\w.\-]*) (\d[\w.\-]*)\b", lines[i])
            if not row:
                continue
            dirname = f"Assets/Plugins/{row.group(1)}.{row.group(2)}"
            if not any(f.startswith(dirname + "/") for f in files):
                rep.error("versions", f"{row.group(1)} {row.group(2)} listed but {dirname}/ does not exist", "ARCHITECTURE.md", i + 1)


# --------------------------------------------------------------------------- json

def check_json(rep, files, cfg):
    for f in files:
        if f.endswith((".json", ".asmdef", ".asmref", ".inputactions")) or f == "ProjectSettings/XRSettings.asset":
            text = read_text(f)
            if text is None:
                continue
            try:
                json.loads(text)
            except json.JSONDecodeError as exc:
                rep.error("json", f"invalid JSON: {exc.msg}", f, exc.lineno)


CHECKS = ["meta", "shaders", "new-files", "files", "lfs", "packages", "docs", "versions", "json"]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("checks", nargs="*", metavar="CHECK", help=" ".join(CHECKS))
    parser.add_argument("--base", help="git ref to diff against for new/changed-file checks")
    parser.add_argument("--offline", action="store_true", help="skip network lookups (package refs)")
    args = parser.parse_args()
    unknown = [c for c in args.checks if c not in CHECKS]
    if unknown:
        parser.error(f"unknown check(s): {', '.join(unknown)}; choose from {' '.join(CHECKS)}")

    with open(CONFIG_PATH, encoding="utf-8") as handle:
        cfg = json.load(handle)
    files = tracked_files()
    changes = changed_files(args.base) if args.base else None
    rep = Report()

    for name in args.checks or CHECKS:
        before = rep.errors
        if name == "meta":
            check_meta(rep, files, cfg)
        elif name == "shaders":
            check_shaders(rep, files, cfg)
        elif name == "new-files":
            check_new_files(rep, files, cfg, changes)
        elif name == "files":
            check_files(rep, files, cfg, changes)
        elif name == "lfs":
            check_lfs(rep, files, cfg)
        elif name == "packages":
            check_packages(rep, files, cfg, args.offline)
        elif name == "docs":
            check_docs(rep, files, cfg)
        elif name == "versions":
            check_versions(rep, files, cfg)
        elif name == "json":
            check_json(rep, files, cfg)
        print(f"{name}: {'ok' if rep.errors == before else f'{rep.errors - before} error(s)'}")

    print(f"total: {rep.errors} error(s), {rep.warnings} warning(s)")
    return 1 if rep.errors else 0


if __name__ == "__main__":
    sys.exit(main())
