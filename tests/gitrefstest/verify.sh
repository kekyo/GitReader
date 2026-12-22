#!/bin/bash
set -euo pipefail

# GitReader
# Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
#
# Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

# Compare the Release builds with the Git that created the repositories.
driver="$(cd "$(dirname "$0")" && pwd)/bin/Release"
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
export LC_ALL=C GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
export GIT_AUTHOR_NAME="Git Reader" GIT_COMMITTER_NAME="Git Reader"
export GIT_AUTHOR_EMAIL=reader@example.com GIT_COMMITTER_EMAIL=reader@example.com
git --version
usage=$(git init -h 2>&1 || true)
if [[ "$usage" == *--ref-storage-format* ]]; then
    format=ref-storage-format
else
    format=ref-format
fi

check_reader() {
    local path=$1 error=${2:-} target
    if [[ -z "$error" ]]; then
        (
            cd "$path"
            echo "HEAD $(git symbolic-ref --short HEAD) $(git rev-parse HEAD)"
            git reflog show HEAD --format='log %H %gs'
            git for-each-ref --format='%(refname) %(objectname)' refs/heads refs/remotes refs/tags
            git stash list --format='stash %H %gs'
        ) > "$scratch/expected"
    fi
    for target in net35 net40 net10.0; do
        if [[ "$target" == net10.0 ]]; then
            run=(dotnet "$driver/$target/gitrefstest.dll")
        else
            run=(mono --runtime=v4.0 "$driver/$target/gitrefstest.exe")
        fi
        if [[ -z "$error" ]]; then
            "${run[@]}" "$path" > "$scratch/actual"
            diff -u "$scratch/expected" "$scratch/actual"
        elif "${run[@]}" "$path" 2> "$scratch/error"; then
            echo "Expected $error for $path on $target" >&2
            exit 1
        elif ! grep -Fq "$error" "$scratch/error"; then
            cat "$scratch/error" >&2
            exit 1
        fi
    done
}

for hash in sha1 sha256; do
    for storage in files reftable; do
        repo="$scratch/$hash-$storage"
        git init -q --template= --initial-branch=master --object-format="$hash" "--$format=$storage" "$repo"
        cd "$repo"
        git rev-parse --show-object-format "--show-$format"
        git config reftable.blockSize 384
        echo initial >file
        git add file
        git commit -qm initial
        git tag first
        git switch -qc topic
        echo topic >>file
        git commit -qam topic
        git switch -q master
        git merge -q --no-ff -m merge topic
        git tag -a release -m release
        git update-ref refs/remotes/origin/master HEAD
        git worktree add -q "$repo-linked" topic
        for i in 1 2 3; do
            echo "$i" >>file
            git stash push -qm "change-$i"
        done
        git stash drop -q 'stash@{1}'
        git pack-refs --all
        if [[ "$hash" == sha256 ]]; then
            check_reader "$repo" "NotSupportedException: Unsupported extensions.objectformat: sha256"
        else
            check_reader "$repo"
            check_reader "$repo-linked"
            if [[ "$storage" == reftable ]]; then
                truncate -s 12 ".git/reftable/$(head -n 1 .git/reftable/tables.list)"
                check_reader "$repo" "InvalidDataException"
            fi
        fi
    done
done
