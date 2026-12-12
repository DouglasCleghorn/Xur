#!/usr/bin/env bash
# Run only on the default branch, with a patch from the read-only refresh job.
set -euo pipefail
branch=automation/nuget-locks
bot='github-actions[bot]'
subject='Refresh NuGet lockfiles'

# The write job never restores packages or runs code from the artifact.
git apply --index --include='*/packages.lock.json' "$1"
git diff --cached --quiet && exit 0
[[ -z "$(git diff --cached --summary)" ]] || { echo "Lockfiles must keep their paths and file modes." >&2; exit 1; }
while IFS= read -r change; do
  [[ "$change" == M$'\t'*/packages.lock.json ]] || { echo "Unexpected change: $change" >&2; exit 1; }
done < <(git diff --cached --name-status)

base=$(git rev-parse HEAD)
[[ "$(git rev-parse "origin/$GITHUB_REF_NAME")" == "$base" ]] || {
  echo 'The default branch advanced during testing. Rerun the refresh.' >&2
  exit 1
}
previous=$(git rev-parse --verify --quiet "origin/$branch" || true)
if [[ -n "$previous" ]] && ! git merge-base --is-ancestor "$previous" "$base"; then
  # Never replace a contributor's work on the automation branch.
  [[ "$(git log --format='%an %s' "$base..$previous")" == "$bot $subject" ]] || {
    echo "Unexpected commits on $branch. Leaving the branch untouched." >&2
    exit 1
  }
fi
if [[ -z "$previous" ]] || ! git diff --cached --quiet "$previous"; then
  git -c user.name="$bot" -c user.email="41898282+github-actions[bot]@users.noreply.github.com" commit -m "$subject"
  git push --force-with-lease="refs/heads/$branch:$previous" origin "HEAD:refs/heads/$branch"
fi
existing=$(gh pr list --base "$GITHUB_REF_NAME" --head "$branch" --state open --json url --jq '.[0].url // empty')
if [[ -n "$existing" ]]; then
  echo "Updated $existing"
else
  gh pr create --base "$GITHUB_REF_NAME" --head "$branch" --title "$subject" \
    --body "Reevaluated NuGet versions, verified locked restores and ran the unit, utility and robot suites. Review the dependency changes before merging. [Refresh run]($GITHUB_SERVER_URL/$GITHUB_REPOSITORY/actions/runs/$GITHUB_RUN_ID)"
fi
