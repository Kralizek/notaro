#!/usr/bin/env bash
# Packs the spike and runs the matrix, one workspace per platform/SDK/group, at most four at a time.
set -uo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
bash src/pack.sh > .work-pack.log 2>&1 || { cat .work-pack.log; exit 1; }
rm -f .work-pack.log
for s in "${@:-10.0.405 11.0.100}"; do for v in $s; do for p in vstest mtp; do for g in reuse edges topology standalone failures local terminal exitcodes; do [[ $p$g == vstestexitcodes ]] || echo "$p $v $g"; done; done; done; done \
  | xargs -P 4 -L 1 python3 experiments.py
python3 matrix.py
