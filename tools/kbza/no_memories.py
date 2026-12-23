"""Prove that a KBZA component carries the engine and not one memory.

Three barriers read the files: a closed list, forbidden shapes (a database, model
weights, an archive or a link, whatever their name), and private content (address,
personal path, key, memory identifier, listed name). The fourth one, an empty first
start, runs the component (windows/qualify.py). A finding never prints its value.
"""
import argparse
import hashlib
import ipaddress
import json
from pathlib import Path
import re
import sys
import unicodedata

SCHEMA = "glpi-kbza-no-memories/1"
RUNTIME = "python/"  # Official python.org files, each pinned by build-tools/python_embarque.py.
SHAPES = {b"SQLite format 3\0": "database", b"GGUF": "model-weights", b"PK\x03\x04": "archive",
          b"\x1f\x8b": "archive", b"\x28\xb5\x2f\xfd": "archive"}
NAMES = re.compile(r"(^|/)(\.kbza|learnings|exchanges|memories|vault|conversations|held|etat|inbox|MEMORY\.md|INDEX\.md)(/|$)"
                   r"|\.(sqlite3?|db|jsonl|gguf|vec|npy|log|env|pem|key|age)$", re.I)
CONTENT = {
    "email": re.compile(r"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b"),
    "ip-address": re.compile(r"(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])"),
    "personal-path": re.compile(r"(?:/Users/|/home/|[A-Za-z]:\\+Users\\+)"
                                r"(?!(?:x|user|utilisateur|name|nom|me|example|alice|bob)\b)[A-Za-z0-9._-]{2,}"),
    "local-host": re.compile(r"\b[a-z0-9-]{2,}\.(?:lan|ts\.net|local(?=[:/\"\x27]))(?![A-Za-z])", re.I),
    "secret": re.compile(r"\b(?:ghp_|github_pat_|sk-(?:ant-|proj-)?|xox[abp]-|AKIA)[A-Za-z0-9_-]{16,}"
                         r"|-----BEGIN [A-Z ]*PRIVATE KEY-----"),
    "memory-identifier": re.compile(r"\b(?:event|learning|note|fiche):(?:codex|claude|qwen|opencode|antigravity|zcode|hermes)"
                                    r":[0-9a-f-]{20,}"),
    "web-address": re.compile(r"https?://[^\s\"'<>)\]]+"),
}
PUBLIC_WEB = re.compile(r"^https?://(127\.0\.0\.1|localhost|\[::1\]|(?:[a-z0-9.-]*\.)?example(?:\.(?:com|org|test|invalid))?|[a-z0-9.-]*\.(?:invalid|test)"
                        r"|(?:www\.w3|json-schema|docs\.python|(?:www\.)?sqlite)\.org|huggingface\.co)(?![a-z0-9.-])", re.I)
FIXTURE_NETWORKS = [ipaddress.ip_network(value) for value in ("192.0.2.0/24", "198.51.100.0/24", "203.0.113.0/24", "255.0.0.0/8")]
LIGATURES = str.maketrans({"œ": "oe", "æ": "ae", "ø": "o", "ł": "l"})  # NFKD leaves them closed.


def fold(text):
    return "".join(char for char in unicodedata.normalize("NFKD", text.casefold().translate(LIGATURES))
                   if not unicodedata.combining(char))


def readable(data):
    """The text of a file, or the printable strings of a compiled one, UTF-16 included."""
    if data[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return data.decode("utf-16", "replace")
    try:
        return data.decode("utf-8")
    except UnicodeDecodeError:
        wide = [value.replace(b"\0", b"") for value in re.findall(rb"(?:[\x20-\x7e]\0){6,}", data)]
        return "\n".join(value.decode("ascii") for value in re.findall(rb"[\x20-\x7e]{6,}", data) + wide)


def private_terms(path):
    terms = {}
    for line in Path(path).read_text(encoding="utf-8").splitlines():
        if line.strip():
            category, term = line.split("\t")
            terms[fold(term.strip())] = category.strip()
    if not terms or any(len(term) < 3 for term in terms):
        raise ValueError("The private term list is empty or holds a term too short to mean anything")
    return terms


def _allowed(category, value):
    if category == "web-address":
        return PUBLIC_WEB.match(value)
    if category == "ip-address":
        try:
            address = ipaddress.ip_address(value)
        except ValueError:
            return True
        return address.is_loopback or address.is_unspecified or any(address in network for network in FIXTURE_NETWORKS)
    return False


def findings(root, terms):
    """[(category, file, line)] for everything that is not the engine."""
    root, found = Path(root), []
    for path in sorted(root.rglob("*")):
        name = path.relative_to(root).as_posix()
        if path.is_symlink() or getattr(path, "is_junction", lambda: False)():
            found.append(("link", name, 0))
            continue
        if path.is_dir():
            continue
        data = path.read_bytes()
        if NAMES.search(name):
            found.append(("forbidden-name", name, 0))
        if name.startswith(RUNTIME):
            continue
        found.extend((shape, name, 0) for magic, shape in SHAPES.items() if data.startswith(magic))
        for number, line in enumerate(readable(data).split("\n"), 1):
            found.extend((category, name, number) for category, pattern in CONTENT.items()
                         for match in pattern.finditer(line) if not _allowed(category, match.group()))
            folded = fold(line)
            words = set(re.findall(r"[a-z0-9]+", folded))
            # A short name must be a whole word; a longer one may hide inside an identifier.
            found.extend(("private-term:" + category, name, number) for term, category in terms.items()
                         if (term in words if len(term) < 5 else term in folded))
    return found


def content_digest(root):
    """Identity of every file of the component but its receipt and the pinned runtime."""
    root = Path(root)
    # Ordered by their exact names: Windows compares paths without their letter case, and the same files would get another identity there.
    names = sorted((path.relative_to(root) for path in root.rglob("*") if path.is_file()), key=lambda name: name.parts)
    rows = [[name.as_posix(), hashlib.sha256((root / name).read_bytes()).hexdigest()] for name in names]
    outside = ("component.json", "runtime.json", "qualification-manifest.json")
    return hashlib.sha256(json.dumps([row for row in rows if row[0] not in outside and not row[0].startswith(RUNTIME)],
                                     separators=(",", ":")).encode()).hexdigest()


def refuse(found):
    if found:
        shown = ", ".join("%s %s:%d" % row for row in found[:20])
        raise ValueError("The component holds private content (%d): %s" % (len(found), shown))


def receipt(root, terms_path):
    terms = private_terms(terms_path)
    refuse(findings(root, terms))
    return {"schema": SCHEMA, "privateTerms": len(terms), "contentSha256": content_digest(root)}


def check(root, value):
    """Re-read a staged component; the name list itself never leaves the build machine."""
    if (type(value) is not dict or value.get("schema") != SCHEMA or not value.get("privateTerms")
            or value.get("contentSha256") != content_digest(root)):
        raise ValueError("The component has no valid proof that it carries no memory")
    refuse(findings(root, {}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("component")
    parser.add_argument("--private-terms", required=True)
    arguments = parser.parse_args()
    try:
        print(json.dumps(receipt(arguments.component, arguments.private_terms)))
    except ValueError as error:
        print(error, file=sys.stderr)
        raise SystemExit(1)
