#!/usr/bin/env bash
set -euo pipefail
# Promote only the original, inspected release editions retained by the successful Windows build. No application build here.
: "${GH_TOKEN:?GitHub token required}"
: "${GITHUB_REPOSITORY:?Repository required}"
: "${GITHUB_SHA:?Tested commit required}"
: "${QUALIFIED_RUN_ID:?Inspected complete Windows run required}"
: "${QUALIFIED_RUN_ATTEMPT:?Inspected run attempt required}"
: "${EXPECTED_LIGHT_SHA256:?Inspected PROD-LIGHT digest required}"
version=$(python3 -c 'import xml.etree.ElementTree as E; print(E.parse("src/GlpiPilot/GlpiPilot.csproj").findtext("PropertyGroup/Version"))')
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo 'Invalid release version'; exit 1; }
mapfile -t editions < <(python3 build-tools/release58_policy.py editions "$version")
[[ ${#editions[@]} -gt 0 ]] || { echo 'No verified release edition'; exit 1; }
selection_args=()
verification_args=()
if [[ ${#editions[@]} == 2 ]]; then
  : "${EXPECTED_PROD_SHA256:?Independently inspected PROD digest required for the complete 5.8 release}"
  : "${GLPI_KBZA_RUNTIME_MANIFEST_SHA256:?Approved KBZA runtime manifest required}"
  : "${GLPI_KBZA_QUALIFICATION:?Inspected Windows qualification report required}"
  : "${GLPI_KBZA_QUALIFICATION_SHA256:?Inspected Windows qualification report digest required}"
  selection_args=(--prod-sha256 "$EXPECTED_PROD_SHA256")
  verification_args=(--kbza-runtime-manifest-sha256 "$GLPI_KBZA_RUNTIME_MANIFEST_SHA256" --kbza-qualification "$GLPI_KBZA_QUALIFICATION")
fi
tag="v$version"
notes="docs/RELEASE-$version.md"
[[ -f "$notes" ]] || { echo 'Release notes are missing'; exit 1; }
release_dir=$(mktemp -d)
published_dir=$(mktemp -d)
evidence_dir="$PWD/artifacts/published-verification"
mkdir -p "$evidence_dir"
trap 'rm -rf "$release_dir" "$published_dir"' EXIT
python3 tests/ReleasePackChecks/test_verify.py
# Re-check run receipts even when invoked outside the Actions step. The worker must possess the same bytes.
python3 build-tools/select-verified-release.py --stored "$evidence_dir" "$GITHUB_SHA" "$QUALIFIED_RUN_ID" \
  "$QUALIFIED_RUN_ATTEMPT" "$version" "$EXPECTED_LIGHT_SHA256" "${selection_args[@]}"
store="${GLPI_CI_EVIDENCE_ROOT:-$HOME/GLPI-Pilot-Evidence}/$QUALIFIED_RUN_ID/$QUALIFIED_RUN_ATTEMPT/$GITHUB_SHA"
assets=()
for edition in "${editions[@]}"; do
  name="GLPI-Pilot_${version}_${edition}_Windows-x64.zip"
  [[ -f "$store/$name" && ! -L "$store/$name" ]] || {
    echo "Missing retained original: $name (expected in $store)."
    echo 'The publication workflow must select this original from the fully qualified run using its independently inspected SHA-256.'
    exit 1; }
  cp -- "$store/$name" "$release_dir/$name"
  assets+=("$name")
done
python3 - "$release_dir" "$version" "$GITHUB_SHA" <<'PY'
import hashlib, importlib.util, json, os, pathlib, sys, zipfile
root, version, commit = pathlib.Path(sys.argv[1]), sys.argv[2], sys.argv[3]
spec = importlib.util.spec_from_file_location('release_policy', 'build-tools/release58_policy.py')
policy = importlib.util.module_from_spec(spec); spec.loader.exec_module(policy)
policy.qualification_options(version, os.environ)
digests = {edition: os.environ['EXPECTED_LIGHT_SHA256' if edition == 'PROD-LIGHT' else 'EXPECTED_PROD_SHA256'] for edition in policy.editions(version)}
policy.checked_digests(version, digests)
lines = []
for edition in policy.editions(version):
    path = root / policy.archive_name(version, edition)
    policy.public_receipt(path, version, commit, edition)
    with zipfile.ZipFile(path) as archive:
        roots = {name.split('/')[0] for name in archive.namelist()}
        if roots != {'GLPI-Pilot.exe', 'wad'}:
            raise SystemExit(f'{edition}: incorrect ZIP root or nested artifact wrapper')
        info = json.loads(archive.read('wad/version.json'))
        exe = hashlib.sha256(archive.read('GLPI-Pilot.exe')).hexdigest()
        if exe != info['executable_sha256']: raise SystemExit(f'{edition}: executable digest mismatch')
        if info.get('operator_profiles') != ['admin','tech','user']:
            raise SystemExit(f'{edition}: missing operator profiles')
    with path.open('rb') as stream: digest = hashlib.file_digest(stream, 'sha256').hexdigest()
    if digest != digests[edition]:
        raise SystemExit(f'{edition}: downloaded bytes differ from the independently inspected archive')
    lines.append(digest + '  ' + path.name)
(root / 'SHA256SUMS.txt').write_text('\n'.join(lines) + '\n', encoding='utf-8')
PY
# Historical 5.0–5.7 releases had a separate model archive. Complete 5.8 releases
# contain the two application ZIPs only; chat weights are installed from the catalogue.
model_name=$(python3 build-tools/release58_policy.py model "$version")
if [[ -n "$model_name" ]]; then
  python3 build-tools/relais_pack.py model --download --cache "$published_dir/model-inputs" --output "$release_dir/$model_name" >/dev/null
  python3 build-tools/relais_pack.py verify-model "$release_dir/$model_name" >> "$release_dir/SHA256SUMS.txt"
  assets+=("$model_name")
fi
# No private-evaluation option is accepted here. This canonical gate rejects the
# current private KBZA kernel even if its manifest was relabeled as public.
python3 build-tools/verify-release-packs.py "$release_dir" "$version" "$GITHUB_SHA" "${verification_args[@]}" --output "$evidence_dir/candidate-archives.json"
for edition in "${editions[@]}"; do
  name="GLPI-Pilot_${version}_${edition}_Windows-x64.zip"
  stable_name="GLPI-Pilot_${edition}_Windows-x64.zip"
  ln -- "$release_dir/$name" "$release_dir/$stable_name"
  assets+=("$stable_name")
done
check_refs() {
  local main_sha tag_refs
  main_sha=$(gh api "repos/$GITHUB_REPOSITORY/git/ref/heads/main" --jq '.object.sha')
  [[ "$main_sha" == "$GITHUB_SHA" ]] || { echo 'main changed; refusing stale publication.'; return 1; }
  tag_refs=$(gh api "repos/$GITHUB_REPOSITORY/git/matching-refs/tags/$tag")
  if jq -e --arg ref "refs/tags/$tag" 'any(.[]; .ref==$ref)' <<< "$tag_refs" >/dev/null; then
    [[ "$(gh api "repos/$GITHUB_REPOSITORY/commits/$tag" --jq '.sha')" == "$GITHUB_SHA" ]] || { echo 'Existing tag belongs to another commit'; return 1; }
  fi
}
download_and_compare() {
  local output="$1" original asset
  local patterns=(--pattern 'SHA256SUMS.txt')
  for asset in "${assets[@]}"; do patterns+=(--pattern "$asset"); done
  gh release download "$tag" --repo "$GITHUB_REPOSITORY" --dir "$output" "${patterns[@]}"
  for original in "$release_dir"/*; do cmp "$original" "$output/${original##*/}"; done
}
check_inventory() {
  local draft="$1" metadata
  metadata=$(gh release view "$tag" --repo "$GITHUB_REPOSITORY" --json isDraft,targetCommitish,assets)
  python3 - "$draft" "$GITHUB_SHA" "$metadata" "${assets[@]}" <<'PYINV'
import json, sys
state, commit, metadata, *archives = sys.argv[1:]
release = json.loads(metadata)
expected = sorted(['SHA256SUMS.txt', *archives])
if (release['isDraft'] != (state == 'draft') or sorted(a['name'] for a in release['assets']) != expected
        or (release['isDraft'] and release['targetCommitish'] != commit)):
    raise SystemExit('Release state, target or asset inventory changed')
PYINV
}
check_refs
new_publication=true
existing=$(gh release view "$tag" --repo "$GITHUB_REPOSITORY" --json isDraft,targetCommitish,assets 2>/dev/null || true)
if [[ -n "$existing" ]]; then
  # An old draft must not silently reintroduce a withdrawn edition.
  python3 - "$existing" "${assets[@]}" <<'PYASSETS'
import json, sys
release = json.loads(sys.argv[1])
allowed = {'SHA256SUMS.txt', *sys.argv[2:]}
names = {a['name'] for a in release['assets']}
if names - allowed or (not release['isDraft'] and names != allowed):
    raise SystemExit('Unexpected assets in the existing release. Check its inventory before promotion.')
PYASSETS
  draft=$(python3 -c 'import json,sys; print(str(json.load(sys.stdin)["isDraft"]).lower())' <<< "$existing")
  if [[ "$draft" != true ]]; then
    published_sha=$(gh api "repos/$GITHUB_REPOSITORY/commits/$tag" --jq '.sha')
    [[ "$published_sha" == "$GITHUB_SHA" ]] || { echo 'This version is already published for another commit. Bump the version.'; exit 1; }
    echo "Release $tag already published for this tested commit; its assets remain unchanged."
    new_publication=false
  else
    target=$(python3 -c 'import json,sys; print(json.load(sys.stdin)["targetCommitish"])' <<< "$existing")
    [[ "$target" == "$GITHUB_SHA" ]] || { echo 'An existing draft targets another commit; refusing to replace it.'; exit 1; }
    for file in "$release_dir"/*; do
      asset=${file##*/}
      if jq -e --arg name "$asset" 'any(.assets[]; .name==$name)' <<< "$existing" >/dev/null; then
        gh release download "$tag" --repo "$GITHUB_REPOSITORY" --pattern "$asset" --dir "$published_dir"
        cmp "$file" "$published_dir/$asset" || { echo "Existing draft asset differs: $asset"; exit 1; }
        rm -- "$published_dir/$asset"
      else
        gh release upload "$tag" "$file" --repo "$GITHUB_REPOSITORY"
      fi
    done
  fi
else
  gh release create "$tag" "$release_dir"/* --repo "$GITHUB_REPOSITORY" --target "$GITHUB_SHA" --title "GLPI-AIPilot $version · Windows x64" --notes-file "$notes" --draft
fi
if [[ "$new_publication" == true ]]; then
  mkdir "$published_dir/draft"
  download_and_compare "$published_dir/draft"
  check_inventory draft
  check_refs
  gh release edit "$tag" --repo "$GITHUB_REPOSITORY" --notes-file "$notes" --draft=false --latest
fi
# Download the distributed assets using release access, including for a private repository.
download_and_compare "$published_dir"
check_inventory published
[[ "$(gh api "repos/$GITHUB_REPOSITORY/releases/latest" --jq '.tag_name')" == "$tag" ]] || { echo 'Latest release points to another tag'; exit 1; }
if [[ "$(gh api "repos/$GITHUB_REPOSITORY" --jq '.visibility')" == public ]]; then
  for edition in "${editions[@]}"; do
    name="GLPI-Pilot_${version}_${edition}_Windows-x64.zip"
    stable_name="GLPI-Pilot_${edition}_Windows-x64.zip"
    stable_url="${GITHUB_SERVER_URL:-https://github.com}/$GITHUB_REPOSITORY/releases/latest/download/$stable_name"
    verified=false
    for delay in 0 5 15 30; do
      sleep "$delay"
      if curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --output "$published_dir/latest.zip" "$stable_url" \
          && cmp -s "$release_dir/$name" "$published_dir/latest.zip"; then
        verified=true
        break
      fi
    done
    [[ "$verified" == true ]] || { echo "Latest public download differs from the qualified original: $edition"; exit 1; }
  done
fi
python3 build-tools/verify-release-packs.py "$published_dir" "$version" "$GITHUB_SHA" "${verification_args[@]}" --output "$evidence_dir/published-archives.json"
[[ "$(gh api "repos/$GITHUB_REPOSITORY/commits/$tag" --jq '.sha')" == "$GITHUB_SHA" ]]
cp "$published_dir/SHA256SUMS.txt" "$evidence_dir/SHA256SUMS.txt"
gh release view "$tag" --repo "$GITHUB_REPOSITORY" --json url,tagName,isDraft,isPrerelease,targetCommitish > "$evidence_dir/release.json"
printf 'Verified source commit: %s\nQualified Windows run: %s / %s\nPublication run: %s / %s\nNew publication: %s\n' "$GITHUB_SHA" "$QUALIFIED_RUN_ID" "$QUALIFIED_RUN_ATTEMPT" "${GITHUB_RUN_ID:-unknown}" "${GITHUB_RUN_ATTEMPT:-unknown}" "$new_publication" > "$evidence_dir/verification.log"
cat "$release_dir/SHA256SUMS.txt" >> "$evidence_dir/verification.log"
printf '\n## Pack publié\n[GLPI Pilot %s](https://github.com/%s/releases/tag/%s)\n' "$version" "$GITHUB_REPOSITORY" "$tag" >> "$GITHUB_STEP_SUMMARY"
