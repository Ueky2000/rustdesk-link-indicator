#!/bin/bash
# Managed by RustDesk Link Indicator
set -o pipefail
test "$#" -eq 0 || exit 64
export LC_ALL=C
printf 'rd-relay-traffic-v1\n'
/usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin LC_ALL=C /usr/bin/docker --host unix:///var/run/docker.sock logs --timestamps --since 168h --tail 20000 hbbr 2>&1 |
    /usr/bin/awk '
        /\] relay_traffic session="/ &&
        $1 ~ /^[0-9T:.+Z-]+$/ &&
        match($0, / forwarded_bytes=[0-9]+ duration_ms=[0-9]+ avg_bps=[0-9]+[[:space:]]*$/) {
            split(substr($0, RSTART + 1), fields, " ")
            sub(/^forwarded_bytes=/, "", fields[1])
            sub(/^duration_ms=/, "", fields[2])
            sub(/^avg_bps=/, "", fields[3])
            printf "%s\t%s\t%s\t%s\n", $1, fields[1], fields[2], fields[3]
        }
    ' | /usr/bin/tail -n 30
