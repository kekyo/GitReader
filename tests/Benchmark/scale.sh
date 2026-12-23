#!/bin/bash
# Git 2.54, Bash and GNU time. Run "baseline" before "million".
# Reuse the report directory to validate and time the exact same inputs.
set -euo pipefail
export LC_ALL=C GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "${1:?Usage: scale.sh REPORT baseline|million|variants [sha1|sha256]}"
out=$(cd "$1" && pwd)
reader=(dotnet "$here/../gitrefstest/bin/Release/net10.0/gitrefstest.dll")
bench=(dotnet "$here/bin/Release/net10.0/Benchmark.dll" --tags)
group=$2
hash=${3:-sha1}
[[ $hash == sha1 || $hash == sha256 ]] || exit 2
summary="$out/$group.csv"
echo "input,refs,distinct_outer,distinct_final,annotated,log_entries,tables,packs,mode,peak_kib" > "$summary"
{ echo "object-format=$hash"; git --version; dotnet --version; date -u; } > "$out/$group.environment"
trap 'echo "Failed at line $LINENO in $PWD" >&2' ERR

init() {
    mkdir "$out/$1"
    cd "$out/$1"
    git init -q --template= --ref-format="${2:-reftable}" --object-format="$hash" -b main
    git config user.name Test
    git config user.email test@example.org
    git config core.logAllRefUpdates false
    git config gc.auto 0
}

measure() {
    local mode=$1 target=${2:-} samples=5 warmups=1
    if (( count >= 100000 )); then samples=3; fi
    if (( count >= 1000000 )); then warmups=0; fi
    local csv="$out/$name.$mode.csv"
    /usr/bin/time -f %M -o "$csv.peak" timeout 900 "${bench[@]}" "$PWD" "$mode" "$samples" "$warmups" 16 "$target" > "$csv"
    awk -F, 'NR>1 && $10!=0 {exit 1}' "$csv"
    echo "$name,$refs,$direct,$final,$annotated,$logs,$tables,$packs,$mode,$(cat "$csv.peak")" | tee -a "$summary"
}

check() {
    local kind=$1
    cd "$out/$name"
    test "$(git rev-parse --show-object-format)" = "$hash"
    git for-each-ref --format='%(refname) %(objectname) %(objecttype) %(*objecttype) %(*objectname) %(contents:size)' refs/tags |
        awk '$3=="tag" {print $1,$2,$4,$5,$6;next} {print $1,$2,$3,$2,0}' > "$out/$name.tags"
    direct=$(cut -d' ' -f2 "$out/$name.tags" | sort -u | wc -l)
    final=$(cut -d' ' -f4 "$out/$name.tags" | sort -u | wc -l)
    annotated=$(awk '$2!=$4 {++n} END {print n+0}' "$out/$name.tags")
    refs=$(git for-each-ref --format='%(refname)' | wc -l)
    tables=$(wc -l < .git/reftable/tables.list)
    packs=$(git count-objects -v | awk '$1=="packs:"{print $2}')
    logs=0
    local options=()
    case $kind in
        tags)
            test "$(wc -l < "$out/$name.tags")" -eq "$count"
            cp "$out/$name.tags" "$out/$name.expected"
            options=(--bulk) ;;
        branches|reflog)
            if [[ $kind == branches ]]; then
                test "$refs" -eq "$count"
                options=(--snapshot)
            else
                git reflog show HEAD --date=raw --format='log %H %gn <%ge> %gD %gs' |
                    sed -E 's/HEAD@\{([^}]*)\}/\1/' > "$out/$name.log"
                logs=$(wc -l < "$out/$name.log")
                test "$logs" -eq "$count"
            fi
            {
                echo "HEAD main $(git rev-parse HEAD)"
                if [[ $kind == reflog ]]; then cat "$out/$name.log"; fi
                git for-each-ref --format='%(refname) %(objectname)' refs/heads
            } > "$out/$name.expected" ;;
    esac
    /usr/bin/time -f '%e %M' -o "$out/$name.check" timeout 900 "${reader[@]}" "$PWD" "${options[@]}" > "$out/$name.actual"
    diff -u "$out/$name.expected" "$out/$name.actual" > "$out/$name.diff"
    measure open
    if [[ $kind != tags ]]; then measure "$kind"; fi
}

# Build distinct targets in one pack without creating one loose file per ref.
# Marks are reused for all distributions with the same target count and annotation size.
seed() {
    local n=$1 size=$2
    source="$out/seed-$n-$size"
    if [[ ! -f "$source/ready" ]]; then
        init "seed-$n-$size"
        awk -v n="$n" -v size="$size" 'BEGIN {
            person="Reader <reader@example.org> 1700000000 +0000"
            for (i=1; i<=n; ++i)
                printf "commit refs/heads/main\nmark :%d\ncommitter %s\ndata 8\nc%07d\n\n", i,person,i
            if(size) {
                padding=sprintf("%*s",size-9,"")
                gsub(/ /,"x",padding)
                for (i=1; i<=n; ++i)
                    printf "tag t%07d\nmark :%d\nfrom :%d\ntagger %s\ndata %d\nt%07d%s\n\n",i,n+i,i,person,size,i,padding
            }
            print "done"
        }' | git fast-import --quiet --export-marks=marks
        git repack -adq --window=0 --threads=2
        touch ready
    fi
}

targets() {
    local kind=$1 unique=$2 size=$3 split=${4:-1}
    name=$kind-$count-$unique-$size-$split
    if [[ ! -f "$out/$name/ready" ]]; then
        seed "$count" "$size"
        init "$name"
        if (( split == 1 )); then
            cp -a --reflink=auto "$source/.git/objects/pack/." .git/objects/pack/
        else
            # Partition identical objects. Disable deltas so only pack count varies.
            git -C "$source" cat-file --batch-all-objects --batch-check='%(objectname)' |
                awk -v n="$split" '{print > ("group-" NR%n)}'
            for list in group-*; do
                git -C "$source" pack-objects -q --window=0 --no-reuse-delta "$PWD/.git/objects/pack/pack" < "$list" > /dev/null
            done
        fi
        awk -v n="$count" -v u="$unique" -v kind="$kind" '
            {ids[substr($1,2)]=$2}
            END {
                print "create refs/heads/main",ids[n]
                for(i=1;i<=n;i++) {
                    j=(i-1)%u+1
                    if(kind=="branches") {
                        if(i<n) printf "create refs/heads/b%07d %s\n",i,ids[j]
                    } else {
                        if(kind=="annotated" || (kind=="mixed" && i%2)) j+=n
                        printf "create refs/tags/t%07d %s\n",i,ids[j]
                    }
                }
            }' "$source/marks" | git update-ref --stdin
        git pack-refs --all
        touch ready
    fi
    if [[ $kind == branches ]]; then check branches; else check tags; fi
    test "$packs" -eq "$split"
    if [[ $kind != branches ]]; then test "$direct" -eq "$unique"; test "$final" -eq "$unique"; fi
    if (( annotated )); then measure all; fi
}

history() {
    name=log-$count
    if [[ ! -f "$out/$name/ready" ]]; then
        init "$name" files
        git commit --allow-empty -qm zero
        git commit --allow-empty -qm one
        mkdir -p .git/logs
        # Import an exact, contiguous HEAD history without a million processes.
        awk -v n="$count" -v a="$(git rev-parse HEAD)" -v b="$(git rev-parse HEAD~)" 'BEGIN {
            for(i=1;i<=n;i++) print (i%2?a:b),(i%2?b:a),"Test <test@example.org>",1700000000+i,"+0000\tentry " i
        }' > .git/logs/HEAD
        git refs migrate --ref-format=reftable --reflog
        git pack-refs --all
        touch ready
    fi
    check reflog
}

case "$group" in
    baseline)
        for count in 1000 10000 100000; do
            targets light "$count" 0
            targets branches "$count" 0
            if (( count >= 10000 )); then history; fi
        done ;;
    million)
        count=1000000
        targets light "$count" 0
        history ;;
    variants) source "$here/variants.sh" ;;
    *) exit 2 ;;
esac
