set -eu
bench_root="${1:?Indiquez le dossier isolé des mesures}"
cd "$bench_root"
avail=$(awk '/^MemAvailable:/{print $2}' /proc/meminfo)
[ "$avail" -ge 25165824 ] || { echo "Essai différé : moins de 24 Gio disponibles ($avail Kio)." ; exit 75; }
export DOTNET_ROOT="$HOME/.dotnet" DOTNET_PROCESSOR_COUNT=3
cg="/sys/fs/cgroup$(sed -n 's/^0:://p' /proc/self/cgroup)"
printf 'cgroup=%s\n' "$cg"
for file in memory.max memory.high memory.swap.max cpu.max; do echo "$file $(cat "$cg/$file")"; done
[ "$(cat "$cg/memory.max")" = 20401094656 ] && [ "$(cat "$cg/memory.swap.max")" = 0 ] || exit 78
[ "$(cat "$cg/memory.high")" = 18253611008 ] && [ "$(cat "$cg/cpu.max")" = "300000 100000" ] || exit 78
date -u; free -h
nice -n 19 ionice -c3 "$DOTNET_ROOT/dotnet" "$bench_root/hote/Mesures.dll" catalogue "$bench_root" qwen4-35b-a3b "$bench_root/generation-35b.json" fast,balanced,deep adresse,version-recente,absence,contradiction,instruction-dans-source,valeur-document > generation-35b.log 2>&1 &
job=$!
while kill -0 "$job" 2>/dev/null; do
  avail=$(awk '/^MemAvailable:/{print $2}' /proc/meminfo)
  psifull=$(awk '$1=="full"{split($2,a,"=");print a[2]}' /proc/pressure/memory)
  rss=$(cat "$cg/memory.current")
  echo "$(date -u +%FT%TZ) avail_kib=$avail full_avg10=$psifull cgroup_bytes=$rss"
  if [ "$avail" -lt 8388608 ] || awk -v p="$psifull" 'BEGIN{exit !(p>0.5)}'; then
    echo "Arrêt du seul essai : marge mémoire ou pression insuffisante."
    kill -TERM "$job" || true
    wait "$job" || true
    cat "$cg/cpu.stat"
    exit 76
  fi
  sleep 4
done
wait "$job" && rc=0 || rc=$?
echo "rc=$rc"
for file in memory.events memory.peak cpu.stat; do cat "$cg/$file"; done
exit "$rc"
