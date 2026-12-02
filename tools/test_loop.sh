#!/bin/sh
# tools/test_loop.sh [rounds] : run the test suite rounds times (normal and SLIMCS_VERIFY_REUSE=1) to catch flaky tests.
# Each failing test's name and message go to test_loop.log (the run is built once, then --no-build).
set -u
cd "$(dirname "$0")/.."
rounds=${1:-10}
log=test_loop.log
: > "$log"
dotnet build tests/SlimCs.Tests -c Release -v q -nologo > /dev/null || { echo "build failed"; exit 1; }
fails=0
i=1
while [ "$i" -le "$rounds" ]; do
    for mode in normal verify; do
        if [ "$mode" = verify ]; then out=$(SLIMCS_VERIFY_REUSE=1 dotnet test tests/SlimCs.Tests -c Release --no-build 2>&1)
        else out=$(dotnet test tests/SlimCs.Tests -c Release --no-build 2>&1); fi
        if echo "$out" | grep -q "失敗!\|Failed!"; then
            fails=$((fails + 1))
            { echo "=== round $i ($mode)"; echo "$out" | grep -E -A12 "^  (失敗|Failed) "; } >> "$log"
            echo "round $i $mode: FAIL $(echo "$out" | grep -E "^  (失敗|Failed) " | sed -E 's/^  (失敗|Failed) //' | tr '\n' ' ')"
        else
            echo "round $i $mode: ok"
        fi
    done
    i=$((i + 1))
done
echo "$fails failing runs (details: $log)"
[ "$fails" -eq 0 ]
