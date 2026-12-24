"""Publish one verified LightBar release and retire old ones.

Rules (shared with the ServerPanel and PoE2 Price Overlay release workflows):
- Only stable vMAJOR.MINOR.PATCH tags on commits that are already on main are released.
- A release is created as a draft, its assets are uploaded and verified by size and SHA-256,
  and only then is it published. A published release is never silently replaced.
- "Latest" is set only when this version is the highest stable one, so a late or re-run
  older build never becomes the auto-update target.
- After a verified publish, the five newest stable releases and milestone releases
  (X.0.0 and X.Y0.0, i.e. every tenth minor) are kept. Older ones are deleted with their
  assets; their Git tags stay. Drafts, prereleases and immutable releases are never deleted.

Usage (in GitHub Actions, with GH_TOKEN and GITHUB_REPOSITORY set):
    python3 tools/github_release.py --tag v0.1.0 --assets package --publish --prune
"""
import argparse
import hashlib
import json
import os
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TAG = re.compile(r"v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)")
REPO = re.compile(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+")
KEEP_NEWEST = 5


def version_of(tag):
    match = TAG.fullmatch(tag or "")
    return tuple(map(int, match.groups())) if match else None


def expected_assets(version):
    v = ".".join(map(str, version))
    names = [f"LightBar-{v}-win.zip"]
    return sorted(names + [name + ".sha256" for name in names])


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def collect_assets(directory, version):
    """Return the exact asset set for this version after checking every .sha256 file."""
    directory = Path(directory)
    paths = [directory / name for name in expected_assets(version)]
    missing = [p.name for p in paths if not p.is_file()]
    if missing:
        raise ValueError("Missing release assets: " + ", ".join(missing))
    for path in paths:
        if path.suffix == ".sha256":
            archive = path.with_suffix("")
            line = path.read_text(encoding="ascii").strip()
            if line != f"{sha256(archive)}  {archive.name}":
                raise ValueError("Checksum file does not match its archive: " + path.name)
    return paths


def is_milestone(version):
    _, minor, patch = version
    return patch == 0 and minor % 10 == 0


def stable_releases(items):
    """Published, non-draft, non-prerelease releases with a stable tag, newest version first."""
    result = {}
    for item in items:
        version = version_of(item.get("tag_name"))
        if version is None or item.get("draft") or item.get("prerelease") or not item.get("published_at"):
            continue
        identifier = item.get("id")
        if type(identifier) is not int or identifier <= 0:
            raise ValueError("Invalid release ID")
        if version in result:
            raise ValueError("Duplicate release version, cleanup refused: " + item["tag_name"])
        result[version] = item
    return [result[v] for v in sorted(result, reverse=True)]


def retirement_candidates(items, current_version):
    """Releases to delete: older than the current one, outside the newest five, not milestones."""
    ordered = stable_releases(items)
    if not any(version_of(item["tag_name"]) == current_version for item in ordered):
        raise ValueError("Current release is not published; preserving old releases")
    return [item for item in ordered[KEEP_NEWEST:]
            if version_of(item["tag_name"]) < current_version
            and not is_milestone(version_of(item["tag_name"]))
            and not item.get("immutable")]


def should_be_latest(items, current_version):
    versions = [version_of(item["tag_name"]) for item in stable_releases(items)]
    return all(current_version >= v for v in versions)


def gh(*args, check=True):
    return subprocess.run(["gh", *args], check=check, capture_output=True, text=True, encoding="utf-8")


def git(*args):
    return subprocess.check_output(["git", "-C", str(ROOT), *args], text=True).strip()


def all_releases(repo):
    pages = json.loads(gh("api", "--paginate", "--slurp", f"repos/{repo}/releases?per_page=100").stdout)
    return [item for page in pages for item in page]


def find_release(items, tag):
    """The one release (draft or published) for this tag.

    The REST endpoint releases/tags/{tag} answers 404 for drafts, so the release is looked up
    in the full list, which includes drafts for a token with push access.
    """
    matches = [item for item in items if item.get("tag_name") == tag]
    if len(matches) != 1:
        raise ValueError(f"Expected exactly one release for {tag}, found {len(matches)}")
    return matches[0]


def verify_uploaded(repo, tag, paths):
    release = find_release(all_releases(repo), tag)
    uploaded = {a["name"]: a for a in release["assets"] if a.get("state") == "uploaded"}
    for path in paths:
        asset = uploaded.get(path.name)
        if not asset or asset.get("size") != path.stat().st_size or asset.get("digest") != "sha256:" + sha256(path):
            raise ValueError("Uploaded asset not verified: " + path.name)
    return release


def require_on_branch(tag, branch):
    commit = git("rev-parse", tag + "^{commit}")
    if subprocess.run(["git", "-C", str(ROOT), "merge-base", "--is-ancestor", commit, "origin/" + branch]).returncode:
        raise ValueError(f"{tag} points at {commit[:12]}, which is not on {branch}; releases come from {branch} only")
    return commit


def publish(repo, tag, assets_dir, branch):
    version = version_of(tag)
    if version is None:
        raise ValueError("Expected a stable vMAJOR.MINOR.PATCH tag")
    commit = require_on_branch(tag, branch)
    paths = collect_assets(assets_dir, version)
    existing = gh("release", "view", tag, "--repo", repo, "--json", "isDraft", check=False)
    if existing.returncode == 0 and not json.loads(existing.stdout)["isDraft"]:
        # Re-runs are harmless only when the published release already holds exactly these files.
        verify_uploaded(repo, tag, paths)
        print("Release already published and verified; no duplicate created:", tag)
        return
    if existing.returncode != 0:
        notes = ROOT / "releases" / "notes" / (tag + ".md")
        text = ["--notes-file", str(notes)] if notes.is_file() else ["--generate-notes"]
        gh("release", "create", tag, "--repo", repo, "--verify-tag", "--draft",
           "--title", "LightBar " + tag[1:], *text)
    gh("release", "upload", tag, *map(str, paths), "--repo", repo, "--clobber")
    verify_uploaded(repo, tag, paths)
    latest = should_be_latest(all_releases(repo), version)
    gh("release", "edit", tag, "--repo", repo, "--draft=false", "--latest=" + str(latest).lower())
    print(f"Published {tag} ({commit[:12]}), latest={latest}")


def prune(repo, tag):
    deleted = []
    for item in retirement_candidates(all_releases(repo), version_of(tag)):
        # Deletes the release and its assets only; the Git tag stays.
        gh("api", "-X", "DELETE", f"repos/{repo}/releases/{int(item['id'])}")
        deleted.append(item["tag_name"])
    print("Retired releases:", deleted)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--tag", required=True)
    parser.add_argument("--assets", required=True)
    parser.add_argument("--branch", default=os.environ.get("RELEASE_BRANCH", "main"))
    parser.add_argument("--publish", action="store_true")
    parser.add_argument("--prune", action="store_true")
    args = parser.parse_args()
    repo = os.environ.get("GITHUB_REPOSITORY", "")
    if not REPO.fullmatch(repo):
        raise ValueError("Invalid GITHUB_REPOSITORY")
    version = version_of(args.tag)
    if version is None:
        raise ValueError("Expected a stable vMAJOR.MINOR.PATCH tag")
    if not args.publish:
        collect_assets(args.assets, version)
        print("Assets verified for", args.tag)
        return
    publish(repo, args.tag, args.assets, args.branch)
    if args.prune:
        prune(repo, args.tag)


if __name__ == "__main__":
    main()
