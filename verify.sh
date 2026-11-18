#!/usr/bin/env bash
# Verifies the whole repository with one command. Mirrors verify.ps1 for CI and Linux/macOS:
#
#   ./verify.sh [--skip-stage] [--skip-php]
#
# The staged-tree step copies exactly what git would commit into a temporary folder and builds and tests that, so a file
# that was never added - or a stale build output - cannot make a local green run lie.
set -uo pipefail
cd "$(dirname "$0")"

skip_stage=0
skip_php=0
for arg in "$@"; do
  case "$arg" in
    --skip-stage) skip_stage=1 ;;
    --skip-php) skip_php=1 ;;
    *) echo "unknown option: $arg" >&2; exit 2 ;;
  esac
done

failed=0
declare -a summary=()

step() {           # step <name> <command...>
  local name="$1"; shift
  echo "== $name"
  local out
  if out="$("$@" 2>&1)"; then
    local line
    line="$(printf '%s\n' "$out" | grep -E 'Passed!|Failed!|passed,' | tail -1)"
    [ -z "$line" ] && line="ok"
    summary+=("$(printf '%-12s %s' "$name" "$line")")
    echo "   $line"
  else
    printf '%s\n' "$out" | tail -20
    summary+=("$(printf '%-12s %s' "$name" 'FAILED')")
    echo "   FAILED"
    failed=$((failed + 1))
  fi
}

# Reference data sits beside the repository, not inside it.
if [ -z "${TUNEFORGE_TESTDATA:-}" ] && [ -d ../testdata/external ]; then
  export TUNEFORGE_TESTDATA="$(cd ../testdata/external && pwd)"
fi

echo "== build"
if build_out="$(dotnet build --nologo 2>&1)"; then
  warnings="$(printf '%s\n' "$build_out" | grep -oE '[0-9]+ Warning\(s\)' | grep -oE '[0-9]+' | tail -1)"
  if [ "${warnings:-0}" -gt 0 ]; then
    summary+=("$(printf '%-12s %s' build "$warnings warning(s)")"); failed=$((failed + 1)); echo "   $warnings warning(s)"
  else
    summary+=("$(printf '%-12s %s' build '0 warnings, 0 errors')"); echo "   0 warnings, 0 errors"
  fi
else
  printf '%s\n' "$build_out" | tail -20
  summary+=("$(printf '%-12s %s' build 'FAILED')"); failed=$((failed + 1))
fi

step tests dotnet test --nologo -v q

if [ "$skip_php" -eq 0 ]; then
  if command -v php >/dev/null 2>&1; then
    step "php units" php licensing/tests/run.php
    step "php http" php licensing/tests/http.php
  else
    summary+=("$(printf '%-12s %s' php 'skipped: not on PATH')"); echo "== php"; echo "   skipped: php is not on PATH"
  fi
fi

if [ "$skip_stage" -eq 0 ]; then
  echo "== staged tree"
  stage="$(mktemp -d)"
  git add -A -- . >/dev/null || failed=$((failed + 1))
  git checkout-index -a --prefix="$stage/" || failed=$((failed + 1))
  stage_log="$(mktemp)"
  if ( cd "$stage" && dotnet build --nologo >/dev/null 2>&1 && dotnet test --nologo -v q >"$stage_log" 2>&1 ); then
    line="$(grep -E 'Passed!|Failed!' "$stage_log" | head -1)"
    summary+=("$(printf '%-12s %s' staged "$line")"); echo "   $line"
  else
    tail -20 "$stage_log" 2>/dev/null
    summary+=("$(printf '%-12s %s' staged 'FAILED')"); failed=$((failed + 1)); echo "   FAILED"
  fi
  rm -rf "$stage" "$stage_log"
fi

echo
echo "Summary"
printf '  %s\n' "${summary[@]}"
if [ "$failed" -gt 0 ]; then echo; echo "$failed step(s) failed."; exit 1; fi
echo; echo "All green."
