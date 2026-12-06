#!/bin/sh
# Runs the engine and app test suites under every git config profile of the
# hostile-environment matrix (see tests/CheeseGit.Core.Tests/TestEnvironment.cs).
set -e
# Runs from the repository root.
cd "$(dirname "$0")/.."
dotnet build tests/CheeseGit.Core.Tests -c Release -v q --nologo
dotnet build tests/CheeseGit.App.Tests -c Release -v q --nologo
status=0
for profile in default hostile crlf crlf-input merge status; do
    for suite in Core App; do
        printf '%-12s %-5s ' "$profile" "$suite"
        log="${TMPDIR:-/tmp}/cheesegit-matrix-$profile-$suite.log"
        # A suite whose tests fail to start still exits 0: the same minimums as CI (.github/workflows/ci.yml).
        case $suite in Core) min=550 ;; App) min=280 ;; esac
        if CHEESEGIT_TEST_PROFILE=$profile dotnet test --project "tests/CheeseGit.$suite.Tests" -c Release --no-build --no-ansi --no-progress --minimum-expected-tests $min > "$log" 2>&1; then
            awk '$1 == "succeeded:" { s = $2 } $1 == "total:" { t = $2 } END { print "Passed: " s ", Total: " t }' "$log"
        else
            echo "FAILED (see $log)"
            status=1
        fi
    done
done
exit $status
