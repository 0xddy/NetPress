#!/usr/bin/env python3
"""NetPress 官方插件市场工具：生成 MSBuild 版本映射、涨版、变更侦测、包审计与索引构建。

仅使用 Python 3 标准库，可在 macOS、Linux 容器与 GitHub Actions 中直接运行。
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import unicodedata
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
import zipfile
from dataclasses import dataclass
from datetime import datetime, timezone
from functools import total_ordering
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
MARKETPLACE_JSON = REPO_ROOT / "plugins" / "marketplace.json"
GENERATED_PROPS = REPO_ROOT / "plugins" / "Marketplace.Versions.g.props"
PLUGIN_SDK_TARGETS = REPO_ROOT / "build" / "NetPress.Plugin.Sdk" / "Sdk" / "NetPress.Plugin.Common.targets"
CENTRAL_PACKAGES_PROPS = REPO_ROOT / "Directory.Packages.props"

INTENT_BEGIN = "-----BEGIN NETPRESS RELEASE INTENT-----"
INTENT_END = "-----END NETPRESS RELEASE INTENT-----"

SEMVER_RE = re.compile(
    r"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)"
    r"(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?"
    r"(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$"
)
PLUGIN_ID_RE = re.compile(r"^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$")
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")

SHARED_BUILD_INPUTS = [
    "build/NetPress.Plugin.Sdk/Sdk/NetPress.Plugin.Common.props",
    "build/NetPress.Plugin.Sdk/Sdk/NetPress.Plugin.Common.targets",
    "plugins/Directory.Build.props",
    "plugins/Directory.Build.targets",
]

MAX_PACKAGE_BYTES = 50 * 1024 * 1024
MAX_PACKAGE_ENTRIES = 20_000
MAX_ICON_BYTES = 64 * 1024
MAX_ICON_DIMENSION = 256


@total_ordering
@dataclass(frozen=True)
class SemVer:
    major: int
    minor: int
    patch: int
    prerelease: tuple[str, ...]
    raw: str

    @classmethod
    def parse(cls, value: str) -> "SemVer":
        match = SEMVER_RE.match(value.strip())
        if not match:
            raise ValueError(f"非法的语义化版本：{value}")
        pre = tuple(match.group(4).split(".")) if match.group(4) else ()
        return cls(int(match.group(1)), int(match.group(2)), int(match.group(3)), pre, value.strip())

    def normalized(self) -> str:
        core = f"{self.major}.{self.minor}.{self.patch}"
        return f"{core}-{'.'.join(self.prerelease)}" if self.prerelease else core

    def sort_key(self) -> tuple[Any, ...]:
        # SemVer 2.0: 稳定版 > 预发布版
        if not self.prerelease:
            return (self.major, self.minor, self.patch, 1, ())
        parts = tuple((0, int(p)) if p.isdigit() else (1, p) for p in self.prerelease)
        return (self.major, self.minor, self.patch, 0, parts)

    def __lt__(self, other: object) -> bool:
        if not isinstance(other, SemVer):
            return NotImplemented
        return self.sort_key() < other.sort_key()

    def __eq__(self, other: object) -> bool:
        return isinstance(other, SemVer) and self.sort_key() == other.sort_key()


def load_marketplace(repo_root: Path = REPO_ROOT) -> dict[str, Any]:
    path = repo_root / "plugins" / "marketplace.json"
    with path.open("r", encoding="utf-8") as fh:
        return json.load(fh)


def save_marketplace(data: dict[str, Any], repo_root: Path = REPO_ROOT) -> None:
    path = repo_root / "plugins" / "marketplace.json"
    text = json.dumps(data, ensure_ascii=False, indent=2) + "\n"
    path.write_text(text, encoding="utf-8")


def normalize_plugin_rel_path(project_path: str) -> str:
    norm = project_path.replace("\\", "/")
    if not norm.startswith("plugins/"):
        raise ValueError(f"插件项目路径必须位于 plugins/ 下：{project_path}")
    return norm[len("plugins/"):]


def render_versions_props(data: dict[str, Any]) -> str:
    lines = [
        "<!-- 由 build/marketplace/marketplace.py sync-props 自动生成，请勿手工编辑。 -->",
        "<Project>",
        "  <PropertyGroup>",
        "    <_NetPressPluginRelProject>$([MSBuild]::MakeRelative('$(MSBuildThisFileDirectory)', '$(MSBuildProjectFullPath)').Replace('\\', '/'))</_NetPressPluginRelProject>",
        "    <NetPressMarketplaceRegistered>false</NetPressMarketplaceRegistered>",
        "    <IsPackable>false</IsPackable>",
        "  </PropertyGroup>",
        "",
    ]
    plugins = sorted(data.get("plugins", []), key=lambda p: p["id"])
    for entry in plugins:
        rel = normalize_plugin_rel_path(entry["project"])
        channel = entry["channel"]
        lines.append(f"  <PropertyGroup Condition=\"'$(_NetPressPluginRelProject)' == '{rel}'\">")
        lines.append("    <NetPressMarketplaceRegistered>true</NetPressMarketplaceRegistered>")
        lines.append(f"    <NetPressPluginChannel>{channel}</NetPressPluginChannel>")
        if channel == "marketplace":
            version = SemVer.parse(entry["version"]).normalized()
            lines.append(f"    <NetPressMarketplaceVersion>{version}</NetPressMarketplaceVersion>")
            lines.append("    <IsPackable>true</IsPackable>")
            lines.append("    <MinVerVersionOverride Condition=\"'$(MinVerVersionOverride)' == ''\">$(NetPressMarketplaceVersion)</MinVerVersionOverride>")
        else:
            lines.append("    <IsPackable>false</IsPackable>")
        lines.append("  </PropertyGroup>")
        lines.append("")
    lines.append("</Project>")
    return "\n".join(lines) + "\n"


def run_git(repo_root: Path, *args: str, check: bool = True) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        ["git", "-C", str(repo_root), *args],
        capture_output=True,
        text=True,
        check=check,
    )


def git_show_bytes(repo_root: Path, rev: str, rel_path: str) -> bytes | None:
    proc = subprocess.run(
        ["git", "-C", str(repo_root), "show", f"{rev}:{rel_path}"],
        capture_output=True,
    )
    if proc.returncode != 0:
        return None
    return proc.stdout


def parse_central_package_versions(xml_bytes: bytes | None) -> dict[str, str]:
    if not xml_bytes:
        return {}
    root = ET.fromstring(xml_bytes)
    versions: dict[str, str] = {}
    for elem in root.iter():
        if elem.tag.endswith("PackageVersion"):
            inc = elem.attrib.get("Include", "")
            ver = elem.attrib.get("Version", "")
            for pkg in inc.split(";"):
                pkg = pkg.strip()
                if pkg:
                    versions[pkg.lower()] = ver.strip()
    return versions


def parse_csproj_package_refs(xml_bytes: bytes | None) -> list[tuple[str, str]]:
    if not xml_bytes:
        return []
    root = ET.fromstring(xml_bytes)
    refs: list[tuple[str, str]] = []
    for elem in root.iter():
        if elem.tag.endswith("PackageReference"):
            inc = elem.attrib.get("Include", "").strip()
            ver = elem.attrib.get("Version", "").strip()
            if inc:
                refs.append((inc.lower(), ver))
    return sorted(set(refs))


def is_ignored_rel_path(rel_path: str) -> bool:
    parts = rel_path.replace("\\", "/").split("/")
    for part in parts:
        if part in ("bin", "obj", ".DS_Store") or part.startswith("._"):
            return True
    return False


def compute_input_fingerprint(repo_root: Path, plugin: dict[str, Any], rev: str | None = "HEAD") -> str:
    """计算插件的确定性输入指纹（覆盖源码、关联契约、中央依赖版本与打包规则）。

    rev="HEAD" 或具体 commit SHA 时从 Git 树计算；rev=None 时从工作区磁盘计算。
    """
    watch_paths = [p.replace("\\", "/").rstrip("/") for p in plugin.get("watchPaths", [])]
    if not watch_paths:
        watch_paths = [str(Path(plugin["project"]).parent).replace("\\", "/")]

    hasher = hashlib.sha256()
    hasher.update(b"netpress-plugin-fingerprint/v1\n")

    csproj_blobs: list[bytes] = []

    if rev is not None:
        # 列出 watchPaths 下的全部树对象（精确到 blob sha）
        proc = run_git(repo_root, "ls-tree", "-r", "--full-tree", rev, "--", *watch_paths, check=False)
        tree_entries: list[tuple[str, str, str]] = []
        if proc.returncode == 0:
            for line in proc.stdout.splitlines():
                if not line.strip():
                    continue
                meta, path = line.split("\t", 1)
                if is_ignored_rel_path(path):
                    continue
                mode, _kind, oid = meta.split(" ", 2)
                tree_entries.append((path, mode, oid))
        tree_entries.sort()
        for path, mode, oid in tree_entries:
            hasher.update(f"file:{path}:{mode}:{oid}\n".encode("utf-8"))
            if path.endswith(".csproj"):
                blob = git_show_bytes(repo_root, rev, path)
                if blob:
                    csproj_blobs.append(blob)

        central_bytes = git_show_bytes(repo_root, rev, "Directory.Packages.props")
        shared_items = []
        for shared in SHARED_BUILD_INPUTS:
            blob = git_show_bytes(repo_root, rev, shared)
            if blob is not None:
                shared_items.append((shared, hashlib.sha256(blob).hexdigest()))
    else:
        disk_files: list[tuple[str, Path]] = []
        for wp in watch_paths:
            base = repo_root / wp
            if base.is_file():
                disk_files.append((wp, base))
            elif base.is_dir():
                for root_dir, dirnames, filenames in os.walk(base):
                    dirnames[:] = sorted(d for d in dirnames if d not in ("bin", "obj") and not d.startswith("._"))
                    for fname in sorted(filenames):
                        if fname == ".DS_Store" or fname.startswith("._"):
                            continue
                        full = Path(root_dir) / fname
                        rel = full.relative_to(repo_root).as_posix()
                        disk_files.append((rel, full))
        disk_files.sort(key=lambda x: x[0])
        for rel, full in disk_files:
            content = full.read_bytes()
            # 与 git blob sha1 等价的确定性内容哈希（注意：仅用于工作区对比时不跨模式混比）
            blob_sha = hashlib.sha1(f"blob {len(content)}\0".encode("utf-8") + content).hexdigest()
            mode = "100755" if os.access(full, os.X_OK) and not full.is_dir() else "100644"
            hasher.update(f"file:{rel}:{mode}:{blob_sha}\n".encode("utf-8"))
            if rel.endswith(".csproj"):
                csproj_blobs.append(content)

        central_path = repo_root / "Directory.Packages.props"
        central_bytes = central_path.read_bytes() if central_path.exists() else None
        shared_items = []
        for shared in SHARED_BUILD_INPUTS:
            p = repo_root / shared
            if p.exists():
                shared_items.append((shared, hashlib.sha256(p.read_bytes()).hexdigest()))

    central_versions = parse_central_package_versions(central_bytes)
    pkg_refs: dict[str, str] = {}
    for blob in csproj_blobs:
        for pkg, explicit_ver in parse_csproj_package_refs(blob):
            pkg_refs[pkg] = explicit_ver or central_versions.get(pkg, "UNKNOWN")
    for pkg in sorted(pkg_refs):
        hasher.update(f"pkg:{pkg}={pkg_refs[pkg]}\n".encode("utf-8"))
    for shared, digest in sorted(shared_items):
        hasher.update(f"build:{shared}={digest}\n".encode("utf-8"))

    return hasher.hexdigest()


def parse_intent_from_tag_message(message: str) -> dict[str, Any] | None:
    if INTENT_BEGIN not in message or INTENT_END not in message:
        return None
    body = message.split(INTENT_BEGIN, 1)[1].split(INTENT_END, 1)[0].strip()
    try:
        parsed = json.loads(body)
        if parsed.get("schema") == "netpress-release-intent/v1":
            return parsed
    except json.JSONDecodeError:
        return None
    return None


def collect_local_intent_tags(repo_root: Path) -> tuple[bool, list[dict[str, Any]]]:
    shallow = run_git(repo_root, "rev-parse", "--is-shallow-repository", check=False).stdout.strip() == "true"
    proc = run_git(
        repo_root,
        "for-each-ref",
        "--sort=creatordate",
        "--format=%(refname:short)%x1f%(objecttype)%x1f%(objectname)%x1f%(*objectname)%x1f%(contents)%x1e",
        "refs/tags/marketplace-*",
        "refs/tags/plugin-*",
        check=False,
    )
    records: list[dict[str, Any]] = []
    if proc.returncode != 0:
        return shallow, records
    for raw in proc.stdout.split("\x1e"):
        raw = raw.strip()
        if not raw:
            continue
        parts = raw.split("\x1f", 4)
        if len(parts) < 5:
            continue
        tag_name, obj_type, obj_id, commit_id, contents = parts
        if obj_type != "tag" or not commit_id:
            continue
        intent = parse_intent_from_tag_message(contents)
        if intent is None:
            continue
        records.append(
            {
                "tag": tag_name,
                "tagObjectId": obj_id,
                "commit": commit_id,
                "intent": intent,
            }
        )
    return shallow, records


def github_api_get(url: str, token: str | None = None) -> Any:
    headers = {
        "Accept": "application/vnd.github+json",
        "User-Agent": "NetPress-Marketplace-Tool/1.0",
    }
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(req, timeout=20) as resp:
        return json.loads(resp.read().decode("utf-8"))


def list_github_releases(repo_slug: str, token: str | None) -> list[dict[str, Any]]:
    releases: list[dict[str, Any]] = []
    page = 1
    while True:
        batch = github_api_get(f"https://api.github.com/repos/{repo_slug}/releases?per_page=100&page={page}", token)
        if not isinstance(batch, list) or not batch:
            break
        releases.extend(batch)
        if len(batch) < 100:
            break
        page += 1
    return releases


def fetch_online_state(repo_slug: str, marketplace_base_url: str, token: str | None) -> dict[str, Any]:
    releases = list_github_releases(repo_slug, token)
    published_releases: dict[tuple[str, str], dict[str, Any]] = {}
    release_tags: set[str] = set()
    for rel in releases:
        tag = rel.get("tag_name", "")
        if not (tag.startswith("marketplace-") or tag.startswith("plugin-")):
            continue
        if rel.get("draft"):
            continue
        release_tags.add(tag)
        for asset in rel.get("assets", []):
            if asset.get("name") == "release-manifest.json":
                manifest = github_api_get(asset["browser_download_url"], token)
                for item in manifest.get("items", []):
                    key = (item["id"], SemVer.parse(item["version"]).normalized())
                    published_releases[key] = {**item, "tag": tag}

    pages_index: dict[str, Any] | None = None
    pages_versions: dict[tuple[str, str], dict[str, Any]] = {}
    index_url = marketplace_base_url.rstrip("/") + "/index.json"
    try:
        pages_index = github_api_get(index_url, None)
        for pkg in pages_index.get("packages", []):
            for ver in pkg.get("versions", []):
                key = (pkg["id"], SemVer.parse(ver["version"]).normalized())
                pages_versions[key] = ver
    except (urllib.error.URLError, urllib.error.HTTPError, json.JSONDecodeError):
        pages_index = None

    return {
        "releaseTags": release_tags,
        "releasedItems": published_releases,
        "pagesIndex": pages_index,
        "pagesVersions": pages_versions,
    }


def detect_dirty_paths(repo_root: Path) -> dict[str, list[str]]:
    proc = run_git(repo_root, "status", "--porcelain=v1", "-uall", check=False)
    modified: list[str] = []
    untracked: list[str] = []
    if proc.returncode == 0:
        for line in proc.stdout.splitlines():
            if len(line) < 4:
                continue
            code = line[:2]
            path = line[3:].strip()
            if " -> " in path:
                path = path.split(" -> ", 1)[1]
            if is_ignored_rel_path(path):
                continue
            if code == "??":
                untracked.append(path)
            else:
                modified.append(path)
    return {"modified": sorted(modified), "untracked": sorted(untracked)}


def suggest_next_version(version_str: str, mode: str = "next-preview") -> str:
    sv = SemVer.parse(version_str)
    if mode == "patch":
        return f"{sv.major}.{sv.minor}.{sv.patch + 1}"
    if mode == "minor":
        return f"{sv.major}.{sv.minor + 1}.0"
    if mode == "major":
        return f"{sv.major + 1}.0.0"
    if mode == "next-preview":
        if sv.prerelease and sv.prerelease[-1].isdigit():
            bumped = list(sv.prerelease)
            bumped[-1] = str(int(bumped[-1]) + 1)
            return f"{sv.major}.{sv.minor}.{sv.patch}-{'.'.join(bumped)}"
        return f"{sv.major}.{sv.minor}.{sv.patch + 1}"
    raise ValueError(f"未知递增模式：{mode}")


def cmd_sync_props(args: argparse.Namespace) -> int:
    data = load_marketplace()
    rendered = render_versions_props(data)
    if args.check:
        if not GENERATED_PROPS.exists() or GENERATED_PROPS.read_text(encoding="utf-8") != rendered:
            print("ERROR: plugins/Marketplace.Versions.g.props 与 plugins/marketplace.json 不一致，请运行 sync-props。", file=sys.stderr)
            return 1
        print("OK: plugins/Marketplace.Versions.g.props 与 plugins/marketplace.json 一致。")
        return 0
    GENERATED_PROPS.write_text(rendered, encoding="utf-8")
    print(f"已更新 {GENERATED_PROPS.relative_to(REPO_ROOT).as_posix()}")
    return 0


def cmd_bump(args: argparse.Namespace) -> int:
    data = load_marketplace()
    targets = {t.strip() for t in args.plugins.split(",") if t.strip()} if args.plugins != "all" else None
    changed: list[tuple[str, str, str]] = []
    for entry in data["plugins"]:
        if entry["channel"] != "marketplace":
            continue
        if targets is not None and entry["id"] not in targets:
            continue
        old = entry["version"]
        new = SemVer.parse(args.to).normalized() if args.to else suggest_next_version(old, args.mode)
        if SemVer.parse(new) <= SemVer.parse(old):
            raise SystemExit(f"ERROR: {entry['id']} 新版本 {new} 必须严格大于当前版本 {old}")
        entry["version"] = new
        changed.append((entry["id"], old, new))
    if not changed:
        raise SystemExit("ERROR: 未匹配到任何 marketplace 插件。")
    save_marketplace(data)
    GENERATED_PROPS.write_text(render_versions_props(data), encoding="utf-8")
    for pid, old, new in changed:
        print(f"  {pid}: {old} -> {new}")
    return 0


def cmd_status(args: argparse.Namespace) -> int:
    data = load_marketplace()
    head = run_git(REPO_ROOT, "rev-parse", "HEAD").stdout.strip()
    shallow, local_tags = collect_local_intent_tags(REPO_ROOT)
    dirty = detect_dirty_paths(REPO_ROOT)

    superseded: set[str] = set()
    for rec in local_tags:
        sup = rec["intent"].get("supersedesTag")
        if sup:
            superseded.add(sup)

    active_local_tags = [r for r in local_tags if r["tag"] not in superseded]
    local_by_plugin: dict[str, list[dict[str, Any]]] = {}
    for rec in active_local_tags:
        for item in rec["intent"].get("items", []):
            local_by_plugin.setdefault(item["id"], []).append(
                {
                    "tag": rec["tag"],
                    "commit": rec["commit"],
                    "version": SemVer.parse(item["version"]).normalized(),
                    "inputFingerprint": item["inputFingerprint"],
                }
            )

    online: dict[str, Any] | None = None
    if args.online:
        token = os.environ.get("GITHUB_TOKEN") or os.environ.get("GH_TOKEN")
        online = fetch_online_state(args.repo or data["repository"], data["marketplaceBaseUrl"], token)

    sdk_dirty_paths = [
        p for p in dirty["modified"] + dirty["untracked"]
        if p.startswith("src/NetPress.Sdk") or p.startswith("src/NetPress.UI")
    ]

    rows: list[dict[str, Any]] = []
    for entry in data["plugins"]:
        pid = entry["id"]
        channel = entry["channel"]
        if channel != "marketplace":
            rows.append(
                {
                    "id": pid,
                    "channel": channel,
                    "bundled": bool(entry.get("bundled", False)),
                    "status": "SKIPPED_INTERNAL_DEV",
                    "reason": entry.get("reason", ""),
                }
            )
            continue

        desired_ver = SemVer.parse(entry["version"]).normalized()
        head_fp = compute_input_fingerprint(REPO_ROOT, entry, rev="HEAD")
        watch_prefixes = [w.replace("\\", "/").rstrip("/") + "/" for w in entry.get("watchPaths", [])]
        dirty_files = [
            p for p in dirty["modified"] + dirty["untracked"]
            if any(p.startswith(prefix) or p == prefix.rstrip("/") for prefix in watch_prefixes)
        ]

        if online is not None:
            rel_items = [v for (k_id, _), v in online["releasedItems"].items() if k_id == pid]
            rel_items.sort(key=lambda x: SemVer.parse(x["version"]).sort_key())
            latest_rel = rel_items[-1] if rel_items else None
            exact_rel = online["releasedItems"].get((pid, desired_ver))
            exact_page = online["pagesVersions"].get((pid, desired_ver))
            local_exact = [x for x in local_by_plugin.get(pid, []) if x["version"] == desired_ver]

            if exact_rel is not None:
                if exact_rel.get("inputFingerprint") and exact_rel["inputFingerprint"] != head_fp:
                    status = "NEEDS_BUMP" if exact_page is not None else "DRIFT_OR_REGRESSION"
                    note = f"相对线上 {desired_ver} 输入指纹已变化，建议升至 {suggest_next_version(desired_ver)}"
                elif exact_page is not None and exact_page.get("sha256") == exact_rel.get("sha256"):
                    status = "PUBLISHED"
                    note = f"已上架（{exact_rel['tag']}）"
                else:
                    status = "RELEASED_PENDING_INDEX"
                    note = f"Release 资产已发（{exact_rel['tag']}），待部署 Pages 索引"
            elif latest_rel is None:
                if local_exact:
                    status = "TAGGED_PENDING_OR_FAILED"
                    note = f"已打 Tag（{local_exact[-1]['tag']}），线上尚无正式 Release"
                else:
                    status = "NEW_FIRST_RELEASE"
                    note = f"线上无历史版本，待首发 {desired_ver}"
            else:
                latest_sv = SemVer.parse(latest_rel["version"])
                desired_sv = SemVer.parse(desired_ver)
                if desired_sv < latest_sv:
                    status = "DRIFT_OR_REGRESSION"
                    note = f"目标版本 {desired_ver} 低于线上最新 {latest_rel['version']}"
                elif local_exact:
                    status = "TAGGED_PENDING_OR_FAILED"
                    note = f"已打 Tag（{local_exact[-1]['tag']}），待 CI 完成 Release"
                else:
                    status = "READY_TO_TAG"
                    note = f"已涨版（{latest_rel['version']} -> {desired_ver}），可打附注 Tag 发布"
            baseline_ver = latest_rel["version"] if latest_rel else None
            baseline_commit = latest_rel.get("commit") if latest_rel else None
        else:
            hist = sorted(local_by_plugin.get(pid, []), key=lambda x: SemVer.parse(x["version"]).sort_key())
            if shallow or not hist:
                status = "BASELINE_UNKNOWN"
                note = "离线且缺少本地附注发布标签（请运行 git fetch --tags 或加 --online）"
                baseline_ver = None
                baseline_commit = None
            else:
                latest_local = hist[-1]
                baseline_ver = latest_local["version"]
                baseline_commit = latest_local["commit"]
                desired_sv = SemVer.parse(desired_ver)
                base_sv = SemVer.parse(baseline_ver)
                if desired_sv < base_sv:
                    status = "DRIFT_OR_REGRESSION"
                    note = f"目标版本 {desired_ver} 低于本地已知标签版本 {baseline_ver}"
                elif desired_sv > base_sv:
                    status = "READY_TO_TAG"
                    note = f"已涨版（截至本地标签 {baseline_ver} -> {desired_ver}）"
                elif latest_local["inputFingerprint"] != head_fp:
                    status = "NEEDS_BUMP"
                    note = f"相对本地标签 {latest_local['tag']} 有改动，建议升至 {suggest_next_version(desired_ver)}"
                else:
                    status = "FROZEN_IN_LOCAL_TAG"
                    note = f"截至本地标签 {latest_local['tag']} 无新改动（需 --online 确认线上已上架）"

        sdk_changed = False
        if baseline_commit:
            sdk_diff = run_git(
                REPO_ROOT,
                "diff",
                "--name-only",
                f"{baseline_commit}..HEAD",
                "--",
                "src/NetPress.Sdk",
                "src/NetPress.Sdk.Data",
                "src/NetPress.UI",
                check=False,
            )
            sdk_changed = bool(sdk_diff.stdout.strip())
        if sdk_dirty_paths:
            sdk_changed = True

        rows.append(
            {
                "id": pid,
                "channel": channel,
                "bundled": bool(entry.get("bundled", False)),
                "version": desired_ver,
                "baselineVersion": baseline_ver,
                "headFingerprint": head_fp[:12],
                "status": status,
                "dirtyFiles": dirty_files,
                "sdkHint": sdk_changed,
                "note": note,
            }
        )

    payload = {
        "mode": "online" if online is not None else "offline",
        "head": head,
        "shallow": shallow,
        "dirtyWorkspace": dirty,
        "plugins": rows,
    }
    if args.json:
        print(json.dumps(payload, ensure_ascii=False, indent=2))
        return 0

    print(f"模式: {'在线权威核对' if online is not None else '离线本地快照'} | HEAD: {head[:10]}{' (shallow)' if shallow else ''}")
    print(f"{'插件 ID':<26} {'随附':<4} {'目标版本':<24} {'基线版本':<24} {'状态':<24} 说明")
    print("-" * 130)
    for r in rows:
        if r["channel"] != "marketplace":
            print(f"{r['id']:<26} {'否':<4} {'-':<24} {'-':<24} {r['status']:<24} {r['reason']}")
            continue
        bundled = "是" if r["bundled"] else "否"
        base = r["baselineVersion"] or "-"
        extra = []
        if r["dirtyFiles"]:
            extra.append(f"工作区未提交:{len(r['dirtyFiles'])}文件")
        if r["sdkHint"] and r["status"] in ("NEEDS_BUMP", "READY_TO_TAG", "NEW_FIRST_RELEASE"):
            extra.append("SDK/UI有变动请复核requires.netpress")
        suffix = f" [{'；'.join(extra)}]" if extra else ""
        print(f"{r['id']:<26} {bundled:<4} {r['version']:<24} {base:<24} {r['status']:<24} {r['note']}{suffix}")
    return 0


def cmd_tag_intent(args: argparse.Namespace) -> int:
    tag = args.tag.strip()
    if "/" in tag or tag.startswith("v"):
        raise SystemExit(f"ERROR: 市场发布 Tag 不能含 '/' 或以 'v' 开头（会与宿主 MinVer 冲突）：{tag}")
    if not (tag.startswith("marketplace-") or tag.startswith("plugin-")):
        raise SystemExit(f"ERROR: 市场发布 Tag 必须以 'marketplace-' 或 'plugin-' 开头：{tag}")

    data = load_marketplace()
    head = run_git(REPO_ROOT, "rev-parse", "HEAD").stdout.strip()
    wanted = {p.strip() for p in args.plugins.split(",") if p.strip()} if args.plugins else None
    items = []
    for entry in data["plugins"]:
        if entry["channel"] != "marketplace":
            continue
        if wanted is not None and entry["id"] not in wanted:
            continue
        items.append(
            {
                "kind": "plugin",
                "id": entry["id"],
                "version": SemVer.parse(entry["version"]).normalized(),
                "inputFingerprint": compute_input_fingerprint(REPO_ROOT, entry, rev="HEAD"),
            }
        )
    if not items:
        raise SystemExit("ERROR: 没有匹配到待冻结的 marketplace 插件。")

    intent = {
        "schema": "netpress-release-intent/v1",
        "tag": tag,
        "commit": head,
        "createdAt": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "items": items,
    }
    if args.supersedes:
        intent["supersedesTag"] = args.supersedes.strip()

    message = f"NetPress Marketplace Release {tag}\n\n{INTENT_BEGIN}\n{json.dumps(intent, ensure_ascii=False, indent=2)}\n{INTENT_END}\n"
    if args.output:
        Path(args.output).write_text(message, encoding="utf-8")
        print(f"已写入附注标签内容到 {args.output}")
    else:
        print(message)
    return 0


def cmd_parse_tag_intent(args: argparse.Namespace) -> int:
    tag = args.tag.strip()
    if "/" in tag or tag.startswith("v"):
        raise SystemExit(f"ERROR: 市场发布 Tag 不能含 '/' 或以 'v' 开头：{tag}")
    if not (tag.startswith("marketplace-") or tag.startswith("plugin-")):
        raise SystemExit(f"ERROR: 市场发布 Tag 必须以 'marketplace-' 或 'plugin-' 开头：{tag}")

    obj_type = run_git(REPO_ROOT, "cat-file", "-t", f"refs/tags/{tag}").stdout.strip()
    if obj_type != "tag":
        raise SystemExit(f"ERROR: 市场发布必须使用附注标签（annotated tag），{tag} 当前类型为 {obj_type}")

    tag_commit = run_git(REPO_ROOT, "rev-parse", f"refs/tags/{tag}^{{commit}}").stdout.strip()
    head_commit = run_git(REPO_ROOT, "rev-parse", "HEAD").stdout.strip()
    if not args.allow_head_mismatch and tag_commit != head_commit:
        raise SystemExit(f"ERROR: 标签 {tag} 指向提交 {tag_commit}，与当前检出 HEAD ({head_commit}) 不一致")

    contents = run_git(REPO_ROOT, "for-each-ref", "--format=%(contents)", f"refs/tags/{tag}").stdout
    intent = parse_intent_from_tag_message(contents)
    if intent is None:
        raise SystemExit(f"ERROR: 附注标签 {tag} 缺少 {INTENT_BEGIN}..{INTENT_END} 意图块")
    if intent.get("tag") and intent["tag"] != tag:
        raise SystemExit(f"ERROR: 意图块 tag={intent['tag']} 与实际标签 {tag} 不一致")

    data = load_marketplace()
    rendered_props = render_versions_props(data)
    if not GENERATED_PROPS.exists() or GENERATED_PROPS.read_text(encoding="utf-8") != rendered_props:
        raise SystemExit("ERROR: plugins/Marketplace.Versions.g.props 与 plugins/marketplace.json 不一致")

    by_id = {p["id"]: p for p in data["plugins"]}
    resolved_items: list[dict[str, Any]] = []
    seen: set[str] = set()
    for item in intent.get("items", []):
        pid = item.get("id", "")
        if pid in seen:
            raise SystemExit(f"ERROR: 意图块中存在重复插件 ID：{pid}")
        seen.add(pid)
        entry = by_id.get(pid)
        if entry is None or entry.get("channel") != "marketplace":
            raise SystemExit(f"ERROR: 意图块中的插件 {pid} 未在 plugins/marketplace.json 登记为 marketplace 通道")
        expected_ver = SemVer.parse(entry["version"]).normalized()
        intent_ver = SemVer.parse(item["version"]).normalized()
        if intent_ver != expected_ver:
            raise SystemExit(f"ERROR: 意图块中 {pid} 版本 {intent_ver} 与台账版本 {expected_ver} 不一致")
        fp = compute_input_fingerprint(REPO_ROOT, entry, rev=tag_commit)
        if item.get("inputFingerprint") and item["inputFingerprint"] != fp:
            raise SystemExit(f"ERROR: 意图块中 {pid} 输入指纹 {item['inputFingerprint']} 与提交 {tag_commit[:10]} 实测指纹 {fp} 不一致")
        resolved_items.append(
            {
                "kind": "plugin",
                "id": pid,
                "version": expected_ver,
                "project": entry["project"],
                "inputFingerprint": fp,
            }
        )

    if not resolved_items:
        raise SystemExit(f"ERROR: 标签 {tag} 意图块未包含任何待发布插件")

    resolved = {
        "schema": "netpress-release-intent/v1",
        "tag": tag,
        "commit": tag_commit,
        "supersedesTag": intent.get("supersedesTag"),
        "items": resolved_items,
    }
    text = json.dumps(resolved, ensure_ascii=False, indent=2) + "\n"
    if args.output:
        Path(args.output).write_text(text, encoding="utf-8")
        print(f"已校验并解析标签 {tag}：{len(resolved_items)} 个插件 -> {args.output}")
    else:
        print(text)
    return 0


def cmd_write_release_manifest(args: argparse.Namespace) -> int:
    catalog = load_marketplace()
    meta_by_id = {p["id"]: p for p in catalog["plugins"] if p["channel"] == "marketplace"}
    intent = json.loads(Path(args.intent).read_text(encoding="utf-8"))
    tag = intent["tag"]
    commit = intent["commit"]
    repo = args.repo or catalog["repository"]
    packages_dir = Path(args.packages_dir)
    if not packages_dir.is_dir():
        raise SystemExit(f"ERROR: 包目录不存在：{packages_dir}")

    asset_ids: dict[str, int] = {}
    if args.asset_ids:
        raw_assets = json.loads(Path(args.asset_ids).read_text(encoding="utf-8"))
        if isinstance(raw_assets, dict):
            asset_ids = {str(k): int(v) for k, v in raw_assets.items()}
        elif isinstance(raw_assets, list):
            for entry in raw_assets:
                if isinstance(entry, dict) and entry.get("name") and entry.get("id") is not None:
                    asset_ids[str(entry["name"])] = int(entry["id"])

    nupkgs = sorted(packages_dir.glob("*.nupkg"))
    audited_by_key: dict[tuple[str, str], tuple[Path, dict[str, Any]]] = {}
    for pkg_path in nupkgs:
        res = audit_single_nupkg(pkg_path)
        key = (res["id"], res["version"])
        if key in audited_by_key:
            raise SystemExit(f"ERROR: 打包目录存在重复的包版本：{key}")
        audited_by_key[key] = (pkg_path, res)

    expected_keys = {(item["id"], SemVer.parse(item["version"]).normalized()) for item in intent["items"]}
    actual_keys = set(audited_by_key.keys())
    if actual_keys != expected_keys:
        missing = sorted(expected_keys - actual_keys)
        extra = sorted(actual_keys - expected_keys)
        raise SystemExit(f"ERROR: 打包产物集合与发布意图不一致。缺失={missing}，多余={extra}")

    published_at = args.published_at or datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    manifest_items: list[dict[str, Any]] = []
    for item in intent["items"]:
        pid = item["id"]
        ver = SemVer.parse(item["version"]).normalized()
        pkg_path, audited = audited_by_key[(pid, ver)]
        meta = meta_by_id.get(pid)
        if meta and meta.get("icon"):
            icon_path = REPO_ROOT / meta["icon"]
            if icon_path.is_file():
                validate_png_icon(icon_path)
        filename = pkg_path.name
        download_url = f"https://github.com/{repo}/releases/download/{tag}/{filename}"
        release_notes = ""
        if meta:
            notes_path = REPO_ROOT / Path(meta["project"]).parent / "CHANGELOG.md"
            if notes_path.is_file():
                release_notes = notes_path.read_text(encoding="utf-8")[:16384]

        manifest_items.append(
            {
                "kind": "plugin",
                "id": pid,
                "version": ver,
                "filename": filename,
                "downloadUrl": download_url,
                "sha256": audited["sha256"],
                "size": audited["size"],
                "tfm": audited["tfm"],
                "tag": tag,
                "commit": commit,
                "inputFingerprint": item["inputFingerprint"],
                "publishedAt": published_at,
                "assetId": asset_ids.get(filename),
                "manifest": audited["manifest"],
                "descriptionEn": audited.get("descriptionEn") or "",
                "releaseNotes": release_notes,
            }
        )

    doc = {
        "schema": "netpress-release-manifest/v1",
        "repository": repo,
        "tag": tag,
        "commit": commit,
        "generatedAt": published_at,
        "items": manifest_items,
    }
    out_path = Path(args.output)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"已生成发布清单：{len(manifest_items)} 个插件 -> {out_path}")
    return 0


def cmd_fetch_manifests(args: argparse.Namespace) -> int:
    catalog = load_marketplace()
    repo = args.repo or catalog["repository"]
    token = os.environ.get("GITHUB_TOKEN") or os.environ.get("GH_TOKEN")
    out_dir = Path(args.output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    releases = list_github_releases(repo, token)
    fetched = 0
    for rel in releases:
        tag = rel.get("tag_name", "")
        if not (tag.startswith("marketplace-") or tag.startswith("plugin-")):
            continue
        if rel.get("draft"):
            continue
        asset = next((a for a in rel.get("assets", []) if a.get("name") == "release-manifest.json"), None)
        if asset is None:
            continue
        manifest = github_api_get(asset["browser_download_url"], token)
        if manifest.get("tag") and manifest["tag"] != tag:
            raise SystemExit(f"ERROR: Release {tag} 的 release-manifest.json 声明了不匹配的 tag={manifest['tag']}")
        safe_name = re.sub(r"[^A-Za-z0-9._-]", "_", tag)
        (out_dir / f"{safe_name}.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        fetched += 1

    print(f"已从 {repo} 拉取 {fetched} 份已发布的 release-manifest.json -> {out_dir}")
    return 0


def load_shared_assembly_prefixes() -> list[str]:
    text = PLUGIN_SDK_TARGETS.read_text(encoding="utf-8")
    return re.findall(r'<NetPressSharedAssemblyPrefix\s+Include="([^"]+)"\s*/>', text)


def is_shared_assembly(name: str, prefixes: list[str]) -> bool:
    for prefix in prefixes:
        if prefix.endswith("."):
            if name.lower().startswith(prefix.lower()):
                return True
        else:
            if name.lower() == prefix.lower() or name.lower().startswith(prefix.lower() + "."):
                return True
    return False


def audit_single_nupkg(path: Path, expected_id: str | None = None, expected_version: str | None = None) -> dict[str, Any]:
    if not path.is_file():
        raise ValueError(f"包文件不存在：{path}")
    size = path.stat().st_size
    if size <= 0 or size > MAX_PACKAGE_BYTES:
        raise ValueError(f"包大小不合法：{size} 字节（上限 {MAX_PACKAGE_BYTES}）")
    sha256 = hashlib.sha256(path.read_bytes()).hexdigest()
    prefixes = load_shared_assembly_prefixes()

    with zipfile.ZipFile(path, "r") as zf:
        infos = zf.infolist()
        if len(infos) > MAX_PACKAGE_ENTRIES:
            raise ValueError(f"包条目数超限：{len(infos)}")

        names: list[str] = []
        nuspec_entries: list[str] = []
        for info in infos:
            norm = info.filename.replace("\\", "/")
            if norm.endswith("/"):
                continue
            if norm.startswith("/") or ":" in norm or any(seg in (".", "..") for seg in norm.split("/")):
                raise ValueError(f"包内路径不合法：{info.filename}")
            names.append(norm)
            if "/" not in norm and norm.lower().endswith(".nuspec"):
                nuspec_entries.append(norm)

        if "plugin.json" not in names:
            raise ValueError("包根目录缺少 plugin.json")
        manifest = json.loads(zf.read("plugin.json").decode("utf-8-sig"))
        pid = manifest.get("id", "")
        ver = manifest.get("version", "")
        assembly = manifest.get("assembly", "")
        if not PLUGIN_ID_RE.match(pid):
            raise ValueError(f"plugin.json 中 id 不合法：{pid}")
        norm_ver = SemVer.parse(ver).normalized()
        if not assembly or not assembly.lower().endswith(".dll") or "/" in assembly or "\\" in assembly:
            raise ValueError(f"plugin.json 中 assembly 不合法：{assembly}")
        if expected_id and pid != expected_id:
            raise ValueError(f"plugin.json id={pid} 与期望 {expected_id} 不一致")
        if expected_version and norm_ver != SemVer.parse(expected_version).normalized():
            raise ValueError(f"plugin.json version={norm_ver} 与期望 {expected_version} 不一致")

        if len(nuspec_entries) != 1:
            raise ValueError(f"期望恰好 1 个根 .nuspec，实际为 {len(nuspec_entries)}")
        nuspec_root = ET.fromstring(zf.read(nuspec_entries[0]))
        ns_id = next((e.text.strip() for e in nuspec_root.iter() if e.tag.endswith("}id") or e.tag == "id"), "")
        ns_ver = next((e.text.strip() for e in nuspec_root.iter() if e.tag.endswith("}version") or e.tag == "version"), "")
        if ns_id != pid:
            raise ValueError(f"nuspec id={ns_id} 与 plugin.json id={pid} 不一致")
        if SemVer.parse(ns_ver).normalized() != norm_ver:
            raise ValueError(f"nuspec version={ns_ver} 与 plugin.json version={norm_ver} 不一致")

        # 校验单 TFM 布局与主程序集
        tfms: set[str] = set()
        found_main = False
        for name in names:
            if name.lower().startswith("lib/"):
                parts = name.split("/")
                if len(parts) < 3:
                    raise ValueError(f"非法的 lib 布局：{name}")
                tfms.add(parts[1])
                if len(parts) == 3 and parts[2].lower() == assembly.lower():
                    found_main = True
                if name.lower().endswith(".dll"):
                    dll_name = Path(name).stem
                    if is_shared_assembly(dll_name, prefixes):
                        raise ValueError(f"包内包含宿主共享程序集私有副本：{name}")
            elif name.lower().endswith(".dll") and not name.lower().startswith("runtimes/"):
                raise ValueError(f"lib/ 与 runtimes/ 之外发现游离程序集：{name}")

        if len(tfms) != 1:
            raise ValueError(f"v1 仅允许单一 TFM，实际检测到：{sorted(tfms)}")
        if not found_main:
            raise ValueError(f"未在 lib/{next(iter(tfms))}/ 下找到主程序集 {assembly}")

        description_en = extract_en_description_from_nupkg(zf, names, pid, manifest.get("description") or "")

        return {
            "kind": "plugin",
            "id": pid,
            "version": norm_ver,
            "sha256": sha256,
            "size": size,
            "tfm": next(iter(tfms)),
            "manifest": manifest,
            "descriptionEn": description_en,
        }


_PO_ESCAPE_MAP = {
    "n": "\n",
    "t": "\t",
    "r": "\r",
    '"': '"',
    "\\": "\\",
}


class _PoFormatError(Exception):
    pass


def _is_cs_whitespace(ch: str) -> bool:
    return (
        len(ch) == 1
        and ord(ch) <= 0xFFFF
        and (
            ch in ("\t", "\n", "\x0b", "\x0c", "\r", "\x85")
            or unicodedata.category(ch) in ("Zs", "Zl", "Zp")
        )
    )


def _strip_cs_ws(text: str) -> str:
    start = 0
    end = len(text)
    while start < end and _is_cs_whitespace(text[start]):
        start += 1
    while end > start and _is_cs_whitespace(text[end - 1]):
        end -= 1
    return text[start:end]


def _read_po_string(line: str, start: int) -> str:
    pos = start
    n = len(line)
    while pos < n and _is_cs_whitespace(line[pos]):
        pos += 1
    if pos >= n or line[pos] != '"':
        raise _PoFormatError("Expected quoted string")
    pos += 1
    out: list[str] = []
    closed = False
    while pos < n:
        ch = line[pos]
        pos += 1
        if ch == '"':
            closed = True
            break
        if ch != "\\":
            out.append(ch)
            continue
        if pos >= n:
            raise _PoFormatError("Incomplete escape sequence")
        esc = line[pos]
        pos += 1
        out.append(_PO_ESCAPE_MAP.get(esc, esc))
    if not closed:
        raise _PoFormatError("Unterminated quoted string")
    while pos < n and _is_cs_whitespace(line[pos]):
        pos += 1
    if pos < n:
        raise _PoFormatError("Trailing content after quoted string")
    return "".join(out)


def _is_po_keyword(line: str, keyword: str) -> bool:
    return line.startswith(keyword) and (
        len(line) == len(keyword)
        or line[len(keyword)] == '"'
        or _is_cs_whitespace(line[len(keyword)])
    )


def extract_en_description_from_po_text(text: str, description: str) -> str | None:
    if not description:
        return None
    content = text[1:] if text.startswith("\ufeff") else text

    class _Pending:
        __slots__ = ("ctx", "msgid", "plural_id", "translations", "has_id", "obsolete", "fuzzy", "target")

        def __init__(self) -> None:
            self.ctx: str | None = None
            self.msgid: str = ""
            self.plural_id: str | None = None
            self.translations: list[str] = []
            self.has_id: bool = False
            self.obsolete: bool = False
            self.fuzzy: bool = False
            self.target: str | None = None

    pending: _Pending | None = None
    header_seen = False
    by_key: dict[tuple[str, str], tuple[list[str], bool]] = {}

    def flush() -> None:
        nonlocal pending, header_seen
        cur = pending
        pending = None
        if cur is None or cur.obsolete or not cur.has_id:
            return
        if not header_seen and cur.msgid == "" and cur.ctx is None:
            header_seen = True
            return
        by_key[(cur.ctx or "", cur.msgid)] = (cur.translations, cur.fuzzy)

    def current(keyword: str) -> _Pending:
        if pending is None or not pending.has_id:
            raise _PoFormatError(f"{keyword} without preceding msgid")
        return pending

    try:
        for raw_line in content.split("\n"):
            s = _strip_cs_ws(raw_line)
            if not s:
                flush()
                continue

            if s[0] == "#":
                marker = s[1] if len(s) > 1 else " "
                if marker == "~":
                    if pending is not None and pending.has_id:
                        flush()
                    if pending is None:
                        pending = _Pending()
                    pending.obsolete = True
                    pending.target = None
                    continue

                if pending is not None and (pending.has_id or pending.obsolete):
                    flush()
                if pending is None:
                    pending = _Pending()
                pending.target = None
                if marker == ",":
                    if any(_strip_cs_ws(flag) == "fuzzy" for flag in s[2:].split(",")):
                        pending.fuzzy = True
                continue

            if s[0] == '"':
                if pending is not None and pending.obsolete:
                    continue
                if pending is None or pending.target is None:
                    raise _PoFormatError("Orphan continuation line")
                val = _read_po_string(s, 0)
                if pending.target == "ctx":
                    pending.ctx = (pending.ctx or "") + val
                elif pending.target == "id":
                    pending.msgid += val
                elif pending.target == "plural":
                    pending.plural_id = (pending.plural_id or "") + val
                else:
                    pending.translations[-1] += val
                continue

            if pending is not None and pending.obsolete:
                flush()

            if _is_po_keyword(s, "msgctxt"):
                if pending is not None and pending.has_id:
                    flush()
                if pending is None:
                    pending = _Pending()
                if pending.ctx is not None:
                    raise _PoFormatError("Duplicate msgctxt")
                pending.ctx = _read_po_string(s, len("msgctxt"))
                pending.target = "ctx"
            elif _is_po_keyword(s, "msgid_plural"):
                cur = current("msgid_plural")
                if cur.plural_id is not None:
                    raise _PoFormatError("Duplicate msgid_plural")
                if cur.translations:
                    raise _PoFormatError("msgid_plural after msgstr")
                cur.plural_id = _read_po_string(s, len("msgid_plural"))
                cur.target = "plural"
            elif _is_po_keyword(s, "msgid"):
                if pending is not None and pending.has_id:
                    flush()
                if pending is None:
                    pending = _Pending()
                pending.msgid = _read_po_string(s, len("msgid"))
                pending.has_id = True
                pending.target = "id"
            elif s.startswith("msgstr["):
                close = s.find("]", len("msgstr["))
                if close < 0:
                    raise _PoFormatError("Missing closing bracket in msgstr[")
                digits = _strip_cs_ws(s[len("msgstr[") : close])
                if not digits or not all("0" <= ch <= "9" for ch in digits):
                    raise _PoFormatError("Invalid index in msgstr[]")
                stripped_digits = digits.lstrip("0") or "0"
                if len(stripped_digits) > 10:
                    raise _PoFormatError("Index out of Int32 range in msgstr[]")
                ordinal = int(stripped_digits)
                if ordinal > 2147483647:
                    raise _PoFormatError("Index out of Int32 range in msgstr[]")
                cur = current("msgstr")
                if cur.plural_id is None:
                    raise _PoFormatError("msgstr[n] without msgid_plural")
                if ordinal != len(cur.translations):
                    raise _PoFormatError("Non-contiguous msgstr[n] index")
                cur.translations.append(_read_po_string(s, close + 1))
                cur.target = "str"
            elif _is_po_keyword(s, "msgstr"):
                cur = current("msgstr")
                if cur.plural_id is not None:
                    raise _PoFormatError("msgstr used with msgid_plural")
                if cur.translations:
                    raise _PoFormatError("Duplicate msgstr")
                cur.translations.append(_read_po_string(s, len("msgstr")))
                cur.target = "str"
            else:
                raise _PoFormatError("Unknown PO keyword")

        flush()
    except _PoFormatError:
        return None

    matched = by_key.get(("", description))
    if matched is None:
        return None
    translations, is_fuzzy = matched
    if is_fuzzy or not translations or not translations[0]:
        return None
    return translations[0]


def extract_en_description_from_nupkg(zf: zipfile.ZipFile, names: list[str], pid: str, description: str) -> str | None:
    if not description:
        return None
    target_suffix = f"languages/{pid}-en-us.po"
    po_name = next((n for n in names if n.lower() == target_suffix), None)
    if po_name is None:
        return None
    try:
        text = zf.read(po_name).decode("utf-8-sig")
    except Exception:
        return None
    return extract_en_description_from_po_text(text, description)


def cmd_audit(args: argparse.Namespace) -> int:
    target = Path(args.target)
    files = sorted(target.glob("*.nupkg")) if target.is_dir() else [target]
    if not files:
        raise SystemExit(f"ERROR: 未找到 .nupkg：{target}")
    results = []
    for f in files:
        res = audit_single_nupkg(f, expected_id=args.expected_id, expected_version=args.expected_version)
        results.append(res)
        if not args.json:
            print(f"OK  {res['id']} {res['version']} ({res['tfm']}, {res['size']} B) sha256={res['sha256']}")
    if args.json:
        print(json.dumps(results, ensure_ascii=False, indent=2))
    return 0


def validate_png_icon(icon_path: Path) -> bytes:
    raw = icon_path.read_bytes()
    if len(raw) > MAX_ICON_BYTES:
        raise ValueError(f"图标文件超过 {MAX_ICON_BYTES} 字节：{icon_path}")
    if len(raw) < 24 or raw[:8] != b"\x89PNG\r\n\x1a\n" or raw[12:16] != b"IHDR":
        raise ValueError(f"首版市场图标仅接受安全 PNG 文件：{icon_path}")
    width, height = struct.unpack(">II", raw[16:24])
    if width <= 0 or height <= 0 or width > MAX_ICON_DIMENSION or height > MAX_ICON_DIMENSION:
        raise ValueError(f"PNG 图标尺寸超出 {MAX_ICON_DIMENSION}x{MAX_ICON_DIMENSION} 限制：{width}x{height}")
    return raw


def is_safe_http_url(url: str | None) -> bool:
    if not url:
        return True
    lower = url.strip().lower()
    return lower.startswith("https://") or lower.startswith("http://")


def cmd_export_public_catalog(args: argparse.Namespace) -> int:
    catalog = load_marketplace()
    icons_dir = Path(args.icons_dir) if getattr(args, "icons_dir", None) else None
    if icons_dir is not None:
        icons_dir.mkdir(parents=True, exist_ok=True)

    public_plugins = []
    exported_icons = 0
    for p in catalog["plugins"]:
        if p.get("channel") != "marketplace":
            continue
        item: dict[str, Any] = {
            "id": p["id"],
            "category": p["category"],
            "tags": p.get("tags") or [],
            "featured": bool(p.get("featured", False)),
        }
        if p.get("icon"):
            icon_src = REPO_ROOT / p["icon"]
            if not icon_src.is_file():
                raise SystemExit(f"ERROR: 插件 {p['id']} 声明的图标不存在：{p['icon']}")
            png_bytes = validate_png_icon(icon_src)
            # 公开市场仓内路径固定为相对 catalog/ 的 icons/{id}.png，不暴露私仓目录结构
            item["icon"] = f"icons/{p['id']}.png"
            if icons_dir is not None:
                (icons_dir / f"{p['id']}.png").write_bytes(png_bytes)
                exported_icons += 1
        public_plugins.append(item)

    doc = {
        "schema": "netpress-marketplace-public-catalog/v1",
        "repository": catalog["repository"],
        "marketplaceBaseUrl": catalog["marketplaceBaseUrl"],
        "categories": catalog["categories"],
        "plugins": public_plugins,
    }
    rendered = json.dumps(doc, ensure_ascii=False, indent=2) + "\n"
    if args.output:
        out = Path(args.output)
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(rendered, encoding="utf-8")
        icon_note = f"，同时导出 {exported_icons} 张 PNG 图标 -> {icons_dir}" if icons_dir is not None else ""
        print(f"已导出公开市场目录元数据（{len(public_plugins)} 个插件）-> {out}{icon_note}")
    else:
        print(rendered, end="")
    return 0


def cmd_build_index(args: argparse.Namespace) -> int:
    catalog = json.loads(Path(args.catalog).read_text(encoding="utf-8")) if getattr(args, "catalog", None) else load_marketplace()
    meta_by_id = {p["id"]: p for p in catalog["plugins"] if p.get("channel", "marketplace") == "marketplace"}
    manifests_dir = Path(args.manifests_dir)
    out_dir = Path(args.output_dir)
    plugins_out = out_dir / "plugins"
    icons_out = out_dir / "icons"
    out_dir.mkdir(parents=True, exist_ok=True)
    plugins_out.mkdir(parents=True, exist_ok=True)
    icons_out.mkdir(parents=True, exist_ok=True)

    # 不可变锁：跨 Release 同一 (kind, id, version) 禁止不同 sha256 / downloadUrl
    locked: dict[tuple[str, str, str], dict[str, Any]] = {}
    for manifest_file in sorted(manifests_dir.glob("*.json")):
        batch = json.loads(manifest_file.read_text(encoding="utf-8"))
        for item in batch.get("items", []):
            kind = item.get("kind", "plugin")
            pid = item["id"]
            ver = SemVer.parse(item["version"]).normalized()
            sha = item["sha256"].lower()
            dl = item["downloadUrl"]
            if not SHA256_RE.match(sha):
                raise SystemExit(f"ERROR: 非法 sha256 ({pid} {ver}): {sha}")
            if not dl.startswith("https://"):
                raise SystemExit(f"ERROR: downloadUrl 必须为 https ({pid} {ver}): {dl}")
            key = (kind, pid, ver)
            if key in locked:
                prev = locked[key]
                if prev["sha256"] != sha or prev["downloadUrl"] != dl:
                    raise SystemExit(f"ERROR: 不可变锁冲突：{key} 已存在不同资产摘要或地址！")
                continue
            locked[key] = item

    grouped: dict[str, list[dict[str, Any]]] = {}
    for (_kind, pid, _ver), item in locked.items():
        if pid not in meta_by_id:
            continue
        grouped.setdefault(pid, []).append(item)

    packages_index = []
    generated_at = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    generation = args.generation or datetime.now(timezone.utc).strftime("%Y%m%d%H%M%S")

    for pid in sorted(grouped):
        meta = meta_by_id[pid]
        versions_raw = sorted(grouped[pid], key=lambda x: SemVer.parse(x["version"]).sort_key(), reverse=True)
        latest_item = versions_raw[0]
        latest_manifest = latest_item["manifest"]

        homepage = latest_manifest.get("homepage") or f"https://github.com/{catalog['repository']}"
        if not is_safe_http_url(homepage):
            raise SystemExit(f"ERROR: 不安全的 homepage 地址 ({pid}): {homepage}")

        icon_rel: str | None = None
        if meta.get("icon"):
            icon_path = REPO_ROOT / meta["icon"]
            if icon_path.is_file():
                png_bytes = validate_png_icon(icon_path)
                icon_hash = hashlib.sha256(png_bytes).hexdigest()[:12]
                icon_name = f"{pid}.{icon_hash}.png"
                (icons_out / icon_name).write_bytes(png_bytes)
                icon_rel = f"icons/{icon_name}"

        index_versions = []
        detail_versions = []
        for item in versions_raw:
            m = item["manifest"]
            req_np = (m.get("requires") or {}).get("netpress")
            common = {
                "version": SemVer.parse(item["version"]).normalized(),
                "publishedAt": item.get("publishedAt", generated_at),
                "requiresNetPress": req_np,
                "downloadUrl": item["downloadUrl"],
                "sha256": item["sha256"].lower(),
                "size": int(item["size"]),
                "tag": item.get("tag"),
                "assetId": item.get("assetId"),
            }
            index_versions.append(common)
            detail_versions.append(
                {
                    **common,
                    "description": m.get("description") or "",
                    "descriptionEn": item.get("descriptionEn") or None,
                    "authors": m.get("authors") or [],
                    "license": m.get("license"),
                    "homepage": m.get("homepage") if is_safe_http_url(m.get("homepage")) else None,
                    "permissions": m.get("permissions") or [],
                    "dependencies": m.get("dependencies") or {},
                    "optionalDependencies": m.get("optionalDependencies") or {},
                    "conflicts": m.get("conflicts") or {},
                    "exports": m.get("exports") or [],
                    "replaces": m.get("replaces") or [],
                    "releaseNotes": item.get("releaseNotes") or "",
                }
            )

        detail_doc = {
            "schema": "netpress-marketplace-detail/v1",
            "id": pid,
            "kind": "plugin",
            "name": latest_manifest.get("name") or pid,
            "description": latest_manifest.get("description") or "",
            "descriptionEn": latest_item.get("descriptionEn") or None,
            "authors": latest_manifest.get("authors") or [],
            "license": latest_manifest.get("license"),
            "homepage": homepage,
            "repository": f"https://github.com/{catalog['repository']}",
            "category": meta["category"],
            "tags": meta.get("tags") or [],
            "iconUrl": icon_rel,
            "verified": True,
            "featured": bool(meta.get("featured", False)),
            "versions": detail_versions,
        }
        detail_bytes = (json.dumps(detail_doc, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
        detail_sha = hashlib.sha256(detail_bytes).hexdigest()
        detail_filename = f"{pid}.{detail_sha[:8]}.json"
        (plugins_out / detail_filename).write_bytes(detail_bytes)

        stable_versions = [v for v in index_versions if not SemVer.parse(v["version"]).prerelease]
        prerelease_versions = [v for v in index_versions if SemVer.parse(v["version"]).prerelease]
        packages_index.append(
            {
                "id": pid,
                "kind": "plugin",
                "name": detail_doc["name"],
                "description": detail_doc["description"],
                "descriptionEn": detail_doc["descriptionEn"],
                "authors": detail_doc["authors"],
                "license": detail_doc["license"],
                "homepage": homepage,
                "category": meta["category"],
                "tags": meta.get("tags") or [],
                "iconUrl": icon_rel,
                "verified": True,
                "featured": bool(meta.get("featured", False)),
                "detailUrl": f"plugins/{detail_filename}",
                "detailSha256": detail_sha,
                "latest": stable_versions[0]["version"] if stable_versions else index_versions[0]["version"],
                "latestPrerelease": prerelease_versions[0]["version"] if prerelease_versions else None,
                "updatedAt": index_versions[0]["publishedAt"],
                "versions": index_versions,
            }
        )

    index_doc = {
        "schema": "netpress-marketplace/v1",
        "name": "NetPress 官方应用市场",
        "repository": catalog["repository"],
        "generation": generation,
        "generatedAt": generated_at,
        "categories": catalog["categories"],
        "packages": packages_index,
    }
    (out_dir / "index.json").write_text(json.dumps(index_doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"已生成市场索引：{len(packages_index)} 个插件，generation={generation} -> {out_dir}")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="NetPress 官方插件市场维护与发布工具")
    sub = parser.add_subparsers(dest="command", required=True)

    p_sync = sub.add_parser("sync-props", help="从 plugins/marketplace.json 生成 plugins/Marketplace.Versions.g.props")
    p_sync.add_argument("--check", action="store_true", help="仅检查是否一致，不写文件")
    p_sync.set_defaults(func=cmd_sync_props)

    p_bump = sub.add_parser("bump", help="更新 marketplace 插件独立版本并同步 .g.props")
    p_bump.add_argument("plugins", help="逗号分隔的插件 ID，或 all")
    p_bump.add_argument("--to", help="显式指定目标版本")
    p_bump.add_argument("--mode", choices=["next-preview", "patch", "minor", "major"], default="next-preview")
    p_bump.set_defaults(func=cmd_bump)

    p_status = sub.add_parser("status", help="检查仓内受管插件发布状态")
    p_status.add_argument("--online", action="store_true", help="连接 GitHub API 与 Pages 核对权威发布态")
    p_status.add_argument("--repo", help="覆盖仓库 slug（如 0xddy/NetPress）")
    p_status.add_argument("--json", action="store_true", help="输出 JSON 格式")
    p_status.set_defaults(func=cmd_status)

    p_tag = sub.add_parser("tag-intent", help="生成冻结批次的附注标签正文")
    p_tag.add_argument("--tag", required=True, help="无斜线、非 v 开头的标签名，如 marketplace-2026.12.01.1")
    p_tag.add_argument("--plugins", help="逗号分隔的插件 ID；省略表示全部 marketplace 插件")
    p_tag.add_argument("--supersedes", help="若取代失败/废弃的旧 Tag，填写旧 Tag 名")
    p_tag.add_argument("--output", help="写入目标文件；省略输出到 stdout")
    p_tag.set_defaults(func=cmd_tag_intent)

    p_parse_tag = sub.add_parser("parse-tag-intent", help="校验并解析附注发布标签中的冻结发布意图")
    p_parse_tag.add_argument("--tag", required=True, help="附注标签名")
    p_parse_tag.add_argument("--allow-head-mismatch", action="store_true", help="允许标签指向与当前 HEAD 不同（仅本地核查）")
    p_parse_tag.add_argument("--output", help="写入解析后的意图 JSON 文件")
    p_parse_tag.set_defaults(func=cmd_parse_tag_intent)

    p_manifest = sub.add_parser("write-release-manifest", help="审计产物并生成不可变 release-manifest.json")
    p_manifest.add_argument("--intent", required=True, help="parse-tag-intent 输出的意图 JSON")
    p_manifest.add_argument("--packages-dir", required=True, help="包含本次构建 .nupkg 产物的目录")
    p_manifest.add_argument("--repo", help="覆盖仓库 slug（如 0xddy/NetPress）")
    p_manifest.add_argument("--asset-ids", help="包含 Draft Release 资产 ID 映射的 JSON 文件")
    p_manifest.add_argument("--published-at", help="发布时间（UTC ISO-8601）")
    p_manifest.add_argument("--output", required=True, help="输出的 release-manifest.json 路径")
    p_manifest.set_defaults(func=cmd_write_release_manifest)

    p_fetch = sub.add_parser("fetch-manifests", help="从 GitHub Releases 拉取全部已发布的 release-manifest.json")
    p_fetch.add_argument("--repo", help="覆盖仓库 slug（如 0xddy/NetPress）")
    p_fetch.add_argument("--output-dir", required=True, help="保存目录")
    p_fetch.set_defaults(func=cmd_fetch_manifests)

    p_audit = sub.add_parser("audit", help="对 .nupkg 执行静态安全与身份审计")
    p_audit.add_argument("target", help=".nupkg 文件或包含多个 .nupkg 的目录")
    p_audit.add_argument("--expected-id", help="期望的插件 ID")
    p_audit.add_argument("--expected-version", help="期望的语义化版本")
    p_audit.add_argument("--json", action="store_true", help="输出 JSON 格式")
    p_audit.set_defaults(func=cmd_audit)

    p_export = sub.add_parser("export-public-catalog", help="导出不含私仓路径的公开市场展示元数据（供公开市场仓 Pages 构建使用）")
    p_export.add_argument("--output", help="输出 JSON 文件路径；省略输出到 stdout")
    p_export.add_argument("--icons-dir", help="可选：同时导出并校验 PNG 图标到目标目录（对应公开仓 catalog/icons）")
    p_export.set_defaults(func=cmd_export_public_catalog)

    p_index = sub.add_parser("build-index", help="从不可变 Release 清单全量重建静态市场索引")
    p_index.add_argument("--catalog", help="覆盖市场元数据文件（默认读取 plugins/marketplace.json）")
    p_index.add_argument("--manifests-dir", required=True, help="包含所有正式 Release release-manifest.json 的目录")
    p_index.add_argument("--output-dir", required=True, help="输出目录（marketplace/v1）")
    p_index.add_argument("--generation", help="索引代次标识")
    p_index.set_defaults(func=cmd_build_index)

    args = parser.parse_args()
    return args.func(args)


if __name__ == "__main__":
    raise SystemExit(main())
