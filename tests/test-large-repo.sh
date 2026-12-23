#!/bin/bash
# Run after a Release build. The source is read only. Reuse a report directory
# to test exactly the same tips and packs, even if the source has moved.
set -euo pipefail
export LC_ALL=C GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
here=$(cd "$(dirname "$0")" && pwd)
if (( $# == 0 )); then
    for name in kekyo/RelaxVersioner kekyo/IL2C git/git; do
        path="$here/${name##*/}"
        if [[ ! -d "$path/.git" ]]; then
            git clone --no-checkout "https://github.com/$name.git" "$path"
        fi
        bash "$0" "$path" "$(mktemp -d)"
    done
    exit
fi
source=$(cd "${1:?Usage: test-large-repo.sh SOURCE REPORT}" && pwd)
mkdir -p "${2:?Missing report directory}"
out=$(cd "$2" && pwd)
echo "Report: $out"
log=(dotnet "$here/gitlogtest/bin/Release/net10.0/gitlogtest.dll")
reader=(dotnet "$here/gitrefstest/bin/Release/net10.0/gitrefstest.dll")
format=ref-format
usage=$(git init -h 2>&1 || true)
if [[ "$usage" == *--ref-storage-format* ]]; then format=ref-storage-format; fi

if [[ ! -e "$out/ready" ]]; then
    cd "$source"
    test "$(git rev-parse --is-shallow-repository)" = false
    head=$(git rev-parse HEAD)
    branch=$(git symbolic-ref -q HEAD || true)
    git for-each-ref --format='%(refname) %(objectname) %(symref)' refs/heads refs/remotes refs/tags > "$out/tips"
    # Only the new copies are migrated. Keep the pack layout identical.
    mkdir "$out/files"
    git init -q --template= --object-format="$(git rev-parse --show-object-format)" "--$format=files" -b main "$out/files"
    cp -a --reflink=auto "$(git rev-parse --absolute-git-dir)/objects/." "$out/files/.git/objects/"
    cd "$out/files"
    awk 'NF==2 { print "create", $1, $2 }' "$out/tips" | git update-ref --stdin
    while read -r name id target; do
        if [[ -n "$target" ]]; then git symbolic-ref "$name" "$target"; fi
    done < "$out/tips"
    if [[ -n "$branch" ]]; then git symbolic-ref HEAD "$branch"; else git update-ref --no-deref HEAD "$head"; fi
    test "$(git rev-parse HEAD)" = "$head"
    git pack-refs --all
    {
        name=${branch#refs/heads/}
        echo "HEAD ${name:-HEAD} $head"
        cut -d' ' -f1,2 "$out/tips" | sort
    } > "$out/refs.expected"
    # Include local-only branches and commits reachable only from a tag.
    { echo HEAD; cut -d' ' -f1 "$out/tips"; } |
        git cat-file --batch-check='%(objectname) %(objecttype)' |
        awk '$2=="tag" {print $1 "^{}"} $2=="commit" {print $1}' |
        git cat-file --batch-check='%(objectname) %(objecttype)' |
        awk '$2=="commit" {print $1}' | sort -u > "$out/roots"
    test -s "$out/roots"
    git rev-list --date-order --stdin < "$out/roots" > "$out/git.order"
    git cat-file --batch < "$out/git.order" | "${log[@]}" --git | sort > "$out/graph.expected"
    mkdir "$out/reftable"
    cp -a --reflink=auto .git "$out/reftable/"
    git -C "$out/reftable" refs migrate "--$format=reftable" --reflog
    { echo "$source"; echo "$head"; git --version; dotnet --version; git count-objects -v; } > "$out/ready"
fi
test "$(head -1 "$out/ready")" = "$source"
for storage in files reftable; do
    cd "$out/$storage"
    base="$out/$storage"
    test "$(git rev-parse "--show-$format")" = "$storage"
    "${reader[@]}" "$PWD" --snapshot > "$base.refs"
    diff -u "$out/refs.expected" "$base.refs" > "$base.refs.diff"
    time "${log[@]}" --graph "$PWD" "$out/roots" |
        awk -v order="$base.order" '{ print $1 > order; print }' | sort > "$base.graph"
    diff -u "$out/graph.expected" "$base.graph" > "$base.graph.diff"
    if cmp -s "$out/git.order" "$base.order"; then order=same; else order=different; fi
    echo "$storage refs=$(wc -l < "$base.refs") commits=$(wc -l < "$base.graph") order=$order"
done
bash "$here/test-large-objects.sh" "$out"
