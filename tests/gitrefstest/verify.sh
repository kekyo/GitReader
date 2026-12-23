#!/bin/bash
set -euo pipefail

# GitReader
# Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
#
# Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

# Compare the Release builds with the Git that created the repositories.
driver="$(cd "$(dirname "$0")" && pwd)/bin/Release"
scripts=$(cd "$(dirname "$0")/.." && pwd)
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
export LC_ALL=C.UTF-8 GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
export GIT_AUTHOR_NAME="Git Reader" GIT_COMMITTER_NAME="Git Reader"
export GIT_AUTHOR_EMAIL=reader@example.com GIT_COMMITTER_EMAIL=reader@example.com
export GIT_AUTHOR_DATE="1700000000 +0000" GIT_COMMITTER_DATE="1700000000 +0000"
git --version
usage=$(git init -h 2>&1 || true)
if [[ "$usage" == *--ref-storage-format* ]]; then
    format=ref-storage-format
else
    format=ref-format
fi

check_reader() {
    local path=$1 error=${2:-} target
    local targets=(net35 net40 net10.0)
    if [[ -n "${3:-}" ]]; then
        targets=("$3")
    fi
    if [[ -z "$error" ]]; then
        (
            cd "$path"
            echo "HEAD $(git symbolic-ref --short HEAD) $(git rev-parse HEAD)"
            git reflog show HEAD --date=raw --format='log %H %gn <%ge> %gD %gs' |
                sed -E 's/HEAD@\{([^}]*)\}/\1/'
            git for-each-ref --format='%(refname) %(objectname)' refs/heads refs/remotes refs/tags
            git stash list --date=raw --format='stash %H %gn <%ge> %gD %gs' |
                sed -E 's/(refs\/)?stash@\{([^}]*)\}/\2/'
            # Git's files backend exposes the previous OID even after a
            # deletion without --rewrite. Replay identical, dated operations.
            if git show-ref --verify --quiet refs/heads/sequence; then
                if [[ "$storage" == files ]]; then
                    sed -e 's/^/sequence /' -e 's/\t/ /' "$(git rev-parse --git-path logs/refs/heads/sequence)" > "$scratch/log-$step"
                fi
                cat "$scratch/log-$step"
            fi
        ) > "$scratch/expected"
    fi
    for target in "${targets[@]}"; do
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

checkpoint() {
    step=$((step + 1))
    echo "$hash $storage $step: $1"
    check_reader "$repo" "" net10.0
}

# These fixtures change at most one path per state, with separate paths for
# the index and working tree. Check IDs independently of the status letters.
check_status() {
    {
        git rev-list -1 --parents HEAD
        git status --porcelain
        if [[ -f added ]]; then
            git ls-files --stage added file | awk '{print $2}'
            git hash-object file
        fi
    } > "$scratch/expected"
    dotnet "$driver/net10.0/gitrefstest.dll" "$PWD" --status > "$scratch/actual"
    diff -u "$scratch/expected" "$scratch/actual"
}

check_details() {
    local name id type subject target path
    {
        git for-each-ref --format='%(refname:strip=2) %(objectname) %(objecttype) %(subject)' refs/tags |
            while read -r name id type subject; do
                target=$(git rev-parse "refs/tags/$name^{}")
                if [[ "$type" != tag ]]; then subject=; fi
                echo "tag $name $id $(git cat-file -t "$target") $target $subject"
            done
        git worktree list --porcelain | awk '
            /^worktree / { path=substr($0, 10); branch=""; status="Normal" }
            /^HEAD /     { head=$2 }
            /^branch /   { branch=substr($2, 12) }
            /^detached/  { status="Detached" }
            /^locked/    { status="Locked" }
            /^$/         { print "worktree", path, head, status, branch }
        ' | LC_ALL=C sort
    } > "$scratch/expected"
    for path in "$@"; do
        dotnet "$driver/net10.0/gitrefstest.dll" "$path" --details > "$scratch/actual"
        diff -u "$scratch/expected" "$scratch/actual"
    done
}

exercise_worktrees() {
    git tag -a tree -m tree 'HEAD^{tree}'
    git tag -a blob -m blob HEAD:file
    git tag lightweight-blob HEAD:file
    git -c advice.nestedTag=false tag -a outer -m outer release
    git worktree add -qd "$repo-detached" first
    git worktree lock "$repo-linked"
    check_details "$repo" "$repo-linked" "$repo-detached"
    git pack-refs --all
    git worktree remove "$repo-detached"
    git worktree unlock "$repo-linked"
    check_details "$repo" "$repo-linked"
}

exercise_updates() {
    git config reftable.blockSize 4096
    git branch changing first
    checkpoint create
    git branch -f changing topic
    checkpoint update
    git branch -f changing master
    checkpoint update-again
    git branch -D changing >/dev/null
    checkpoint delete
    git branch changing first
    checkpoint recreate
    git branch -m changing renamed
    git tag -d release >/dev/null
    checkpoint rename-and-untag
    git tag -a release topic -m replaced
    git update-ref --stdin <<EOF
update refs/heads/origin/master $(git rev-parse topic)
update refs/heads/Topic $(git rev-parse master)
update refs/heads/café $(git rev-parse first)
update refs/heads/café $(git rev-parse master)
EOF
    local prefix
    prefix=$(printf '階層/%s' {1..24})
    git branch "${prefix}日本語😀" first
    git branch "${prefix}日本語😁" topic
    git symbolic-ref refs/remotes/origin/HEAD refs/remotes/origin/master
    git symbolic-ref refs/heads/alias refs/remotes/origin/HEAD
    checkpoint batch-and-symbolic-chain
    git symbolic-ref refs/heads/alias refs/heads/topic
    checkpoint retarget
    git update-ref --no-deref refs/heads/alias first
    checkpoint direct
    git symbolic-ref refs/heads/alias refs/heads/master
    checkpoint symbolic-again

    local ref=refs/heads/sequence
    git update-ref -m start "$ref" first
    git update-ref -m '日本語 😀' "$ref" topic
    GIT_COMMITTER_DATE="1699999800 -0930" git update-ref -m earlier "$ref" master
    GIT_COMMITTER_DATE="1700000100 +1245" git update-ref -m later "$ref" first
    git update-ref -m final "$ref" topic
    checkpoint before-compaction
    git pack-refs --all
    checkpoint after-compaction
    git update-ref -m post-pack "$ref" master
    checkpoint after-update
    git reflog delete 'sequence@{1}'
    checkpoint delete-log
    git reflog delete --rewrite 'sequence@{1}'
    checkpoint rewrite-log
    git reflog expire --expire=1699999900 --expire-unreachable=never "$ref"
    checkpoint partial-expiry
    git reflog expire --expire=all "$ref"
    checkpoint full-expiry

    git stash drop -q 'stash@{1}'
    checkpoint drop-oldest
    for i in 4 5; do
        echo "$i" >>file
        git stash push -qm "change-$i"
    done
    git stash drop -q 'stash@{0}'
    checkpoint drop-newest
    git stash pop -q
    git restore file
    checkpoint pop
    git stash clear
    checkpoint clear
    echo again >>file
    git stash push -qm '再作成 😀'
    checkpoint recreate-stash
}

if [[ ${1:-} == --extended ]]; then
    # The scale and migration checks are opt-in, outside the normal CI run.
    for hash in sha1 sha256; do
        (
            scratch="$scratch/$hash"
            mkdir "$scratch"
            if [[ -n "${GITREADER_REPORT:-}" ]]; then
                GITREADER_REPORT="$GITREADER_REPORT/$hash"
            fi
            source "$scripts/gitrefstest/extended.sh"
        )
    done
    exit 0
fi

# Gitlinks and links need no checkout. CRLF attributes must not affect raw blob comparison.
for hash in sha1 sha256; do (
    repo="$scratch/export-$hash"
    git init -q --template= --object-format="$hash" -b main "--$format=reftable" "$repo"
    cd "$repo"
    git commit --allow-empty -qm base
    echo '*.bat text eol=crlf' > .gitattributes
    git add .gitattributes
    link=$(printf '../target' | git hash-object -w --stdin)
    batch=$(printf '@echo off\n' | git hash-object -w --stdin)
    git update-index --add --cacheinfo "120000,$link,link"
    git update-index --add --cacheinfo "100644,$batch,script.bat"
    git update-index --add --cacheinfo "160000,$(git rev-parse HEAD),child"
    git commit -qm entries
    TMPDIR="$scratch" bash "$scripts/test-tree.sh" "$repo" HEAD
    git ls-tree -rtz HEAD > "$scratch/expected"
    dotnet "$scripts/gitexporttest/bin/Release/net10.0/gitexporttest.dll" \
        --manifest "$repo" "$(git rev-parse HEAD)" "$scratch/blobs" > "$scratch/actual"
    printf '%s %s' "$(git rev-parse 'HEAD^{tree}')" "$(git rev-parse HEAD)" | cmp - "$scratch/blobs.root"
    cmp "$scratch/expected" "$scratch/actual"
    git cat-file blob "$link" | cmp - "$scratch/blobs/$link"
    git cat-file blob "$batch" | cmp - "$scratch/blobs/$batch"
)
done

for hash in sha1 sha256; do
    for storage in files reftable; do
        ( source "$scripts/gitrefstest/objects.sh" )
        step=0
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
        check_status
        git tag -a release -m release
        git update-ref refs/remotes/origin/master HEAD
        git worktree add -q "$repo-linked" topic
        for i in 1 2 3; do
            echo "$i" >>file
            git stash push -qm "change-$i"
        done
        checkpoint before-drop
        git stash drop -q 'stash@{1}'
        checkpoint drop-middle
        git pack-refs --all
        check_reader "$repo"
        check_reader "$repo-linked"
        exercise_updates
        exercise_worktrees
        if [[ "$storage" == reftable ]]; then
            truncate -s 12 ".git/reftable/$(head -n 1 .git/reftable/tables.list)"
            check_reader "$repo" "InvalidDataException"
        fi
    done
done
