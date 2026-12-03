#!/bin/sh
# Compares the compiled bytecode of tools/bytecode's scripts between a revision (default HEAD) and the working tree.
# A cleanup of the compiler should print "same". Usage: tools/bytecode_diff.sh [rev]
set -e
root=$(cd "$(dirname "$0")/.." && pwd)
rev=${1:-HEAD}
tmp=$(mktemp -d)
trap 'git -C "$root" worktree remove --force "$tmp/base" 2>/dev/null; rm -rf "$tmp"' EXIT
git -C "$root" worktree add -f -q "$tmp/base" "$rev"
cd "$root/tools/bytecode"
dotnet run -c Release -p:SlimCsProject="$tmp/base/src/SlimCs/SlimCs.csproj" -- "$tmp/base.txt" | tail -1
rm -rf bin obj
dotnet run -c Release -- "$tmp/work.txt" | tail -1
rm -rf bin obj
if diff -q "$tmp/base.txt" "$tmp/work.txt" >/dev/null; then echo "same"; else diff "$tmp/base.txt" "$tmp/work.txt" | head -40; echo "DIFFERENT"; exit 1; fi
