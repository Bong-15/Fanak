#!/bin/bash
# Runs outside the bundle being replaced. All transaction files are on its volume.
set -u
bundle="$1"
work="$2"
pid="$3"
smoke="${4:-}"
parent="$(dirname "$bundle")"
case "$(basename "$work")" in .fanak-update-*) ;; *) exit 1 ;; esac
[[ "$(dirname "$work")" == "$parent" && "$bundle" == *.app && -d "$bundle" && -d "$work/Fanak.app" ]] || exit 1
backup="$work/previous.app"
staged="$work/Fanak.app"
log="$work/install.log"
exec >>"$log" 2>&1

fail() {
    if [[ -d "$backup" ]]; then
        if [[ -d "$bundle" ]]; then /bin/mv "$bundle" "$work/failed.app" || return 1; fi
        /bin/mv "$backup" "$bundle" || return 1
    fi
    if [[ "$smoke" != "--smoke" ]]; then
        /usr/bin/osascript -e 'display alert "FoxDrop 업데이트 실패" message "기존 FoxDrop을 다시 실행해 주세요."' >/dev/null 2>&1 || true
        /usr/bin/open -n "$bundle" || true
    fi
    return 1
}

if [[ "$smoke" != "--smoke" ]]; then
    for ((i=0; i<60; i++)); do
        /bin/kill -0 "$pid" 2>/dev/null || break
        /bin/sleep 1
    done
    if /bin/kill -0 "$pid" 2>/dev/null; then fail; exit 1; fi
fi
/usr/bin/codesign --verify --deep --strict "$staged" || { fail; exit 1; }
/bin/mv "$bundle" "$backup" || { fail; exit 1; }
/bin/mv "$staged" "$bundle" || { fail; exit 1; }
/usr/bin/codesign --verify --deep --strict "$bundle" || { fail; exit 1; }
if [[ "$smoke" == "--smoke" ]]; then
    /usr/bin/open -W -n -a "$bundle" --args --gui-smoke || { fail; exit 1; }
else
    /usr/bin/open -n "$bundle" || { fail; exit 1; }
fi
/bin/rm -rf -- "$work"
