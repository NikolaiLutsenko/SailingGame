#!/bin/sh
# Brings the private part of the game (docs/private-assets.md) to the version this copy of the game asks for. Called by the git
# hook post-merge and by the session-start hook of Claude Code with `quiet`; by hand:  sh Tools/private_assets.sh
# Commits and changes made in it here are never thrown away. Without access the game is built with the older figures.

unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE GIT_PREFIX
cd "$(git -C "$(dirname "$0")" rev-parse --show-toplevel)" || exit 0
p=SailingGame/Assets/_Project/Art/Private
say() { echo "[private assets] $*"; }
[ "$1" = quiet ] && { GIT_TERMINAL_PROMPT=0; GCM_INTERACTIVE=never; export GIT_TERMINAL_PROMPT GCM_INTERACTIVE; }
want=$(git rev-parse -q --verify "HEAD:$p") || exit 0

if [ ! -e "$p/.git" ]; then
    if ! git submodule --quiet update --init -- "$p" >/dev/null 2>&1; then
        say "no access to accept-all-changes/SailingGame-assets: the crew is drawn with the older figures. A colleague accepts the invitation at https://github.com/accept-all-changes/SailingGame-assets/invitations and runs: sh Tools/private_assets.sh (docs/private-assets.md)"
        exit 0
    fi
    git -C "$p" checkout -q -B main "$want" && git -C "$p" branch -q -u origin/main main
    say "fetched for the first time; the game needs a build with data"
    exit 0
fi

have=$(git -C "$p" rev-parse HEAD)
[ "$have" = "$want" ] && { [ "$1" = quiet ] || say "up to date"; exit 0; }
git -C "$p" cat-file -e "$want" 2>/dev/null || git -C "$p" fetch -q origin || { say "could not fetch (network or access)"; exit 0; }
if git -C "$p" merge-base --is-ancestor "$have" "$want" 2>/dev/null; then
    if git -C "$p" merge -q --ff-only "$want"; then say "updated; the game needs a build with data"
    else say "not updated: uncommitted changes in $p are in the way"; fi
else
    say "$p is not at the version the game asks for, and has commits of its own: push them and commit the new version in the game, docs/private-assets.md"
fi
exit 0
