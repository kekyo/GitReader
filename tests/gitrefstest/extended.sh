# Sourced by verify.sh --extended. The caller sets a disposable workspace and
# provides check_reader (HEAD, refs, reflogs and stash) and check_details.
seed=${GITREADER_SEED:-1729}
report=${GITREADER_REPORT:-$(mktemp -d)}
mkdir -p "$report"
report=$(cd "$report" && pwd)
printf 'format=%s\nseed=%s\ngit=%s\n' "$hash" "$seed" "$(git version)" > "$report/run"
echo "Extended test log ($hash): $report"
trap 'rc=$?; if ((rc)); then cp -f "$scratch"/{expected,actual} "$report/" 2>/dev/null || true; echo "Failure after $(tail -1 "$report/run")" >&2; fi; rm -rf "$scratch"' EXIT
reader=(dotnet "$driver/net10.0/gitrefstest.dll")
step=0

compare_tags() {
    # The bulk datasets have at most one level of annotation. Nested tags
    # are verified with rev-parse in check_details.
    git for-each-ref --format='%(refname) %(objectname) %(objecttype) %(*objecttype) %(*objectname) %(contents:size)' refs/tags |
        awk '$3=="tag" { print $1,$2,$4,$5,$6; next } { print $1,$2,$3,$2,0 }' > "$scratch/expected"
    "${reader[@]}" "$PWD" --bulk > "$scratch/actual"
    diff -u "$scratch/expected" "$scratch/actual"
}

record_state() {
    echo "$storage $1" | tee -a "$report/run"
    check_reader "$repo" "" net10.0
    check_details "$repo"
}

if [[ ${2:-} == --updates ]]; then
    source "$(dirname "$0")/updates.sh"
    return
fi

# Check migration and maintenance independently, including an actual stash
# and reflogs on opposite sides of midnight in two negative time zones.
repo="$scratch/migration"
storage=files
git init -q --template= --object-format="$hash" -b main "--$format=$storage" "$repo"
cd "$repo"
echo base >file
git add file
GIT_AUTHOR_DATE="1704067800 -0045" GIT_COMMITTER_DATE="1704067800 -0045" git commit -qm first
git tag first
echo next >>file
GIT_AUTHOR_DATE="1704067900 -0930" GIT_COMMITTER_DATE="1704067900 -0930" git commit -qam second
git tag -a -m release release
git tag -a -m tree tree 'HEAD^{tree}'
git tag blob HEAD:file
git branch topic first
echo dirty >>file
git stash push -qm keep
git pack-refs --all
record_state initial
for storage in reftable files reftable; do
    git refs migrate "--$format=$storage" --reflog
    record_state migrated
done
oid=$(git rev-parse HEAD)
echo "$oid refs/heads/obsolete" > .git/packed-refs
printf "%s\t\tbranch 'ghost' of /nonexistent\n" "$oid" > .git/FETCH_HEAD
record_state stale-files
rm .git/packed-refs .git/FETCH_HEAD
git repack -adq
record_state repacked
git branch -f topic HEAD
git pack-refs --all
record_state compacted
git -c gc.reflogExpire=never -c gc.reflogExpireUnreachable=never gc -q
record_state collected
git reflog expire --expire=1704067850 --expire-unreachable=never HEAD
record_state expired

# The gitlink and the child's separate git directory follow the layout of
# an absorbed submodule, without a network transport or a shell helper.
for storage in files reftable; do
    child=files
    if [[ $storage == files ]]; then child=reftable; fi
    repo="$scratch/parent-$storage"
    git init -q --template= --object-format="$hash" -b main "--$format=$storage" "$repo"
    cd "$repo"
    mkdir -p .git/modules
    git init -q --template= --object-format="$hash" -b topic "--$format=$child" --separate-git-dir="$repo/.git/modules/child" child
    git -C child commit -qm child --allow-empty
    git -C child tag -a -m nested inside
    git -C child pack-refs --all
    oid=$(git -C child rev-parse HEAD)
    git update-index --add --cacheinfo "160000,$oid,child"
    git commit -qm parent
    echo "$storage child=$child" | tee -a "$report/run"
    echo "topic $oid $oid nested" > "$scratch/expected"
    "${reader[@]}" "$repo" --submodule > "$scratch/actual"
    diff -u "$scratch/expected" "$scratch/actual"
    git worktree add -qb linked "$repo-linked"
    git worktree add -qd "$repo-detached"
    check_details "$repo" "$repo-linked" "$repo-detached"
    git worktree lock "$repo-linked"
    git pack-refs --all
    check_details "$repo" "$repo-linked" "$repo-detached"
    "${reader[@]}" "$repo" --submodule > "$scratch/actual"
    echo "topic $oid $oid nested" > "$scratch/expected"
    diff -u "$scratch/expected" "$scratch/actual"
done

# Each update-ref transaction touches 64 distinct names. Compare both APIs
# against Git immediately after every atomic change, including tombstones.
repo="$scratch/random"
storage=reftable
git init -q --template= --object-format="$hash" -b main "--$format=$storage" "$repo"
cd "$repo"
git config reftable.blockSize 512
git commit -qm first --allow-empty
git commit -qm second --allow-empty
git tag -a -m fixed tagged
ids=("$(git rev-parse HEAD)" "$(git rev-parse HEAD^)" "$(git rev-parse tagged)" "$(git rev-parse 'HEAD^{tree}')")
state=$seed
declare -A live=()
: > "$report/operations"
for batch in {1..64}; do
    : > "$scratch/commands"
    for ((j=0; j<64; j++)); do
        state=$(((state * 1103515245 + 12345) & 2147483647))
        key=refs/tags/sample-$((j + 64 * ((state >> 16) % 3)))
        if [[ -n ${live[$key]:-} ]] && (( (state >> 9) % 3 == 0 )); then
            echo "delete $key" >> "$scratch/commands"
            unset 'live[$key]'
        else
            index=$(((state >> 13) % 4))
            if [[ ${live[$key]:-} == "$index" ]]; then index=$(((index + 1) % 4)); fi
            echo "update $key ${ids[index]}" >> "$scratch/commands"
            live[$key]=$index
        fi
    done
    echo "transaction=$batch" >> "$report/run"
    { echo start; cat "$scratch/commands"; echo commit; } >> "$report/operations"
    git update-ref --stdin < "$scratch/commands"
    compare_tags
done
git pack-refs --all
compare_tags

# Scale separately from the random workload. Repeated IDs exercise aliasing.
for count in 1000 10000 100000; do
    repo="$scratch/scale-$count"
    echo "$storage tags=$count" | tee -a "$report/run"
    git init -q --template= --object-format="$hash" -b main "--$format=$storage" "$repo"
    cd "$repo"
    git config reftable.blockSize 512
    git commit --allow-empty -qm main
    git tag -a -m message v00001
    awk -v n="$count" -v a="$(git rev-parse HEAD)" -v b="$(git rev-parse v00001)" \
        'BEGIN { for(i=2;i<=n;i++) printf "create refs/tags/v%05d %s\n", i, (i%2 ? b : a) }' |
        git update-ref --stdin
    git pack-refs --all
    compare_tags
    test "$(wc -l < "$scratch/actual")" -eq "$count"
done
echo PASS | tee -a "$report/run"
