"""Relever tous les descendants du PID du banc toutes les 0,5 s sur macOS."""

import json
from pathlib import Path
import subprocess
import sys
import time

parent = int(sys.argv[1])
output = Path(sys.argv[2])
samples = []
while True:
    processes = {}
    listing = subprocess.check_output(
        ["ps", "-axo", "pid=,ppid=,rss=,comm="], text=True
    )
    for line in listing.splitlines():
        fields = line.strip().split(None, 3)
        if len(fields) == 4:
            pid, ppid, rss, executable = fields
            processes[int(pid)] = (int(ppid), int(rss), Path(executable).name)
    if parent not in processes:
        break
    descendants = {parent}
    while True:
        children = {pid for pid, row in processes.items() if row[0] in descendants}
        if children <= descendants:
            break
        descendants.update(children)
    children = [(pid, *processes[pid][1:]) for pid in descendants if pid != parent]
    samples.append(
        {"utc": time.time(), "children": children, "parentRssKiB": processes[parent][1]}
    )
    if len(samples) % 10 == 1:
        output.write_text(json.dumps(samples))
    time.sleep(0.5)
output.write_text(json.dumps(samples))
