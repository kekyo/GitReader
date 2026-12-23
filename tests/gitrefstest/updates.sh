# Sourced by verify.sh --extended --updates COUNT. Replay with GITREADER_SEED.
# Each batch is a transaction with exactly one command for each selected name.
total=${3:-4096}
width=64
if (( total == 100000 )); then width=1000; fi
(( total > 0 && total % width == 0 ))
echo "updates=$total width=$width" >> "$report/run"
: > "$report/operations"

verify_update() {
    local label=$1
    echo "$storage $label" >> "$report/run"
    {
        echo "HEAD $(git symbolic-ref --short HEAD) $(git rev-parse HEAD)"
        git reflog show HEAD --date=raw --format='log %H %gn <%ge> %gD %gs' |
            sed -E 's/HEAD@\{([^}]*)\}/\1/'
        git for-each-ref --format='%(refname) %(objectname)' refs/heads refs/remotes refs/tags
        git stash list --date=raw --format='stash %H %gn <%ge> %gD %gs' |
            sed -E 's/(refs\/)?stash@\{([^}]*)\}/\2/'
        git reflog show --branches --date=raw --format='%gD %H %gn <%ge> %gs' |
            sed -E 's|^(refs/heads/)?([^@]+)@\{([^}]*)\} ([0-9a-f]+) ([^>]*>) |\2 \4 \5 \3 |' |
            LC_ALL=C sort -s -k1,1
    } > "$scratch/expected"
    "${reader[@]}" "$PWD" --checkpoint > "$scratch/actual"
    diff -u "$scratch/expected" "$scratch/actual" > "$report/diff"
    if [[ $storage == files ]]; then
        cp "$scratch/actual" "$scratch/files"
    else
        diff -u "$scratch/files" "$scratch/actual" > "$report/backends.diff"
    fi
    compare_tags > "$report/tags.diff"
}

# Run exactly the same operations in both backends, including the identity and clock.
for storage in files reftable; do
    repo="$scratch/$storage"
    git init -q --template= --object-format="$hash" "--$format=$storage" -b main "$repo"
    cd "$repo"
    git config gc.auto 0
    echo base > file
    git add file
    git commit -qm base
    echo more >> file
    git commit -qam next
    git tag -am release release
    git update-ref refs/remotes/origin/main HEAD
    git update-ref refs/remotes/origin/next HEAD~
    git symbolic-ref refs/remotes/origin/HEAD refs/remotes/origin/main
    verify_update initial
done
ids=("$(git rev-parse HEAD)" "$(git rev-parse HEAD~)" "$(git rev-parse release)" "$(git rev-parse HEAD:file)")
declare -A live=()
state=$seed
for ((batch=1; batch<=total/width; ++batch)); do
    : > "$scratch/commands"
    for ((j=0; j<width; ++j)); do
        state=$(((state * 1103515245 + 12345) & 2147483647))
        slot=$((j + width * ((state >> 16) % 3)))
        if ((j%4 == 0)); then
            key=refs/heads/b-$slot
            types=2
        else
            key=refs/tags/t-$slot
            types=4
        fi
        if [[ -n ${live[$key]:-} ]] && (( (state >> 9) % 3 == 0 )); then
            echo "delete $key" >> "$scratch/commands"
            unset 'live[$key]'
        else
            index=$(((state >> 13) % types))
            if [[ ${live[$key]:-} == "$index" ]]; then index=$(((index + 1) % types)); fi
            echo "update $key ${ids[index]}" >> "$scratch/commands"
            live[$key]=$index
        fi
    done
    export GIT_COMMITTER_DATE="$((1700000000+batch)) +0000"
    { echo start; cat "$scratch/commands"; echo commit; } >> "$report/operations"
    for storage in files reftable; do
        cd "$scratch/$storage"
        echo "$storage begin transaction=$batch" >> "$report/run"
        git update-ref -m "batch $batch" --stdin < "$scratch/commands"
        verify_update "transaction=$batch"
    done
done

for action in symbolic stash1 stash2 drop delete-log expire-log pack-refs repack gc migrate restore; do
    for storage in files reftable; do
        cd "$scratch/$storage"
        echo "$storage begin $action" >> "$report/run"
        case "$action" in
            symbolic) git symbolic-ref refs/remotes/origin/HEAD refs/remotes/origin/next ;;
            stash1|stash2) echo "$action" >> file; git stash push -qm "$action" ;;
            drop) git stash drop -q 'stash@{1}' ;;
            delete-log) git reflog delete --rewrite 'HEAD@{1}' ;;
            expire-log) git reflog expire --expire=all refs/heads/main ;;
            pack-refs) git pack-refs --all ;;
            repack) git repack -adq ;;
            gc) git -c gc.reflogExpire=never -c gc.reflogExpireUnreachable=never gc -q ;;
            migrate|restore)
                target=$storage
                if [[ $action == migrate ]]; then
                    if [[ $storage == files ]]; then target=reftable; else target=files; fi
                fi
                git refs migrate "--$format=$target" --reflog
                test "$(git rev-parse "--show-$format")" = "$target" ;;
        esac
        verify_update "$action"
    done
done
echo PASS | tee -a "$report/run"
