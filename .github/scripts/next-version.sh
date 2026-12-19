#!/usr/bin/env bash
# Prints the tag the checked-out commit should be released as (like v0.9.3), or nothing if it shouldn't be released.
# Why goes to stderr. Needs the whole history and its tags. Used by auto-release.yml; safe to run by hand.
set -euo pipefail

last=$(git tag --list 'v[0-9]*.[0-9]*.[0-9]*' --merged HEAD --sort=-v:refname | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+$' | head -n 1 || true)
if [[ -z "$last" ]]; then
  echo "No release tag to count from." >&2
  exit 1
fi

# Only what people install: not the website, the docs or the workflows themselves.
if git diff --quiet "$last" HEAD -- . ':(exclude).github' ':(exclude)docs' ':(exclude,glob)**/*.md' ':(exclude)client/apps/site'; then
  echo "Nothing to release since $last." >&2
  exit 0
fi

# A line of its own in a commit message: "Release: minor", "Release: major", or "Release: skip" (latest commit only).
asked=$(git log --format=%B "$last..HEAD" | tr -d '\r' | grep -ioE '^release: *(minor|major) *$' | tr '[:upper:]' '[:lower:]' || true)
if git log -1 --format=%B | tr -d '\r' | grep -iE '^release: *skip *$' >/dev/null; then
  echo "The latest commit asks for no release." >&2
  exit 0
fi

IFS=. read -r major minor patch <<<"${last#v}"
case "$asked" in
  *major*) next="$((major + 1)).0.0" ;;
  *minor*) next="$major.$((minor + 1)).0" ;;
  *) next="$major.$minor.$((patch + 1))" ;;
esac
echo "$last -> v$next" >&2
echo "v$next"
