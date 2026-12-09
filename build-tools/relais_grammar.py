"""Regenerate src/GlpiPilot/Core/RelaisGrammars.cs: the GBNF that llama.cpp b13077 builds from each Relais JSON schema.

llama-completion turns --json-schema into a grammar with common/json-schema-to-grammar.cpp. The resident engine passes
that grammar to llama.dll itself, so it is produced here by the same converter, built from SHA-256 pinned sources of
the commit of the shipped runtime. --check fails when the committed file differs from a fresh conversion.
"""
from __future__ import annotations
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import urllib.request

ROOT = Path(__file__).resolve().parent.parent
OUTPUT = ROOT / "src/GlpiPilot/Core/RelaisGrammars.cs"
COMMIT = "9b2d8001a3c9a1451e5de7cc480833801b8f4b82"  # tag b13077, the runtime pinned in relais_pack.py
SOURCES = {
    "common/common.h": "810c6c6ca4af978994205c0621a63a75439e5dad5c9779154c20e302f23b9d5f",
    "common/json-schema-to-grammar.cpp": "5106037fe47ca57300f7ac188725d3f9f990b7b273e37861d2a67a7d6eef6439",
    "common/json-schema-to-grammar.h": "9e4d9f1d426bef42e1ebcb66c551fe3f2eae700a361e7e698f2e382d600432ca",
    "common/json-schema.cpp": "c72f1992edbb1bcff4ce3eb0b3232c7fe06d8a2d7459b5dfbb216788e5f7f965",
    "common/json-schema.h": "89ad0af2c2ccb023633dd1f68630334e7d263159b887dacc01e73ead0ba3c279",
    "common/json.cpp": "d8c556445cef8e7c93b0857f6ca7ae7ebd8295f169403ac66641b72f6b0598f2",
    "common/json.h": "a352f31307f1be2bdb34c027b876f42a1c5d1ea775cc8e4f11d703b16c40d22f",
    "common/trie.cpp": "278dea76e8731607428838086adb703f147c69968ad897bb86e47eaed501a890",
    "common/trie.h": "4e17236571ca5b6e617e63519c502d6f0003a76fc5876cc182633f63cb701aa1",
    "common/unicode.cpp": "191c00abab788e59e83e29fb877047fcbac1f4d6088c5e9962d38ac2e694686c",
    "common/unicode.h": "219b9257ac567a3e6bcf0f552c9a9ddc01d46a15eb4d2829ae5e069e643f0ec5",
    "include/llama-cpp.h": "26175c5711004432b5678d6b14ce711a79388ff96eeff46dab3c9f8a3694521d",
    "include/llama.h": "17919510e657b54bd1e0da1aff7b52984bb70fa51f843cb6d255dcc4d48f7680",
    "ggml/include/ggml-alloc.h": "d114067f9099c4a0e2bbc0625c676d4894d9cf0ea27168ee072c7de0e71bb51d",
    "ggml/include/ggml-backend.h": "31879e16308b7894f2156d34d0fb4fbf62e919c11799ebe656e5f9b2d2415052",
    "ggml/include/ggml-cpu.h": "316279e004cdeb8e6ef78599acb602bf79a8abdf897fed9fd1914808c1518c6e",
    "ggml/include/ggml-opt.h": "3586de1bc8a934b5c72339e2b6937b0641e8f149b512231e666f67de0736eea2",
    "ggml/include/ggml.h": "b9d78326a718c78caadb2d64663026853f3995587bbce6faf1a35baf1057cbc1",
    "ggml/include/gguf.h": "108cb431b4e2c04e1ff1f1f21a8588a019da7d1f24ceca610d0d1ff0e24769fa",
    "vendor/nlohmann/json.hpp": "08f19bbcc66ff3082f5caf58867b1232987dba98d82e2b29d870722fce42776b",
    "vendor/nlohmann/json_fwd.hpp": "fb6aa70cbece087f37ab4685c182b287c53be54f785f981b9db9d30d2d028b37",
}
# The small linker shim below copies three functions from this separately verified translation unit.
SHIM_SOURCE = {"common/common.cpp": "328e8445882c2664d95d8e70842b0bb403740a2ae33273bf3d8c051f8ef6ee15"}
# Same call as common/arg.cpp for --json-schema: json_schema_to_grammar(json::parse(value)).
MAIN = r'''#include "json-schema-to-grammar.h"
#include "json.h"
#include <fstream>
#include <iostream>
#include <sstream>
int main(int argc, char ** argv) {
    if (argc != 2) { std::cerr << "usage: j2g schema.json\n"; return 2; }
    std::ifstream file(argv[1], std::ios::binary);
    std::stringstream text;
    text << file.rdbuf();
    std::cout << json_schema_to_grammar(common_json::parse(text.str()));
    return 0;
}
'''
# Verbatim copies of string_join, string_split and string_repeat from common/common.cpp at COMMIT, so the converter
# links without the rest of common and without llama. A failed GGML_ASSERT stops the conversion.
SHIM = r'''#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <sstream>
#include <string>
#include <vector>
std::string string_join(const std::vector<std::string> & values, const std::string & separator) {
    std::ostringstream result;
    for (size_t i = 0; i < values.size(); ++i) {
        if (i > 0) {
            result << separator;
        }
        result << values[i];
    }
    return result.str();
}
std::vector<std::string> string_split(const std::string & str, const std::string & delimiter) {
    std::vector<std::string> parts;
    size_t start = 0;
    size_t end = str.find(delimiter);

    while (end != std::string::npos) {
        parts.push_back(str.substr(start, end - start));
        start = end + delimiter.length();
        end = str.find(delimiter, start);
    }

    parts.push_back(str.substr(start));

    return parts;
}
std::string string_repeat(const std::string & str, size_t n) {
    if (n == 0) {
        return "";
    }

    std::string result;
    result.reserve(str.length() * n);

    for (size_t i = 0; i < n; ++i) {
        result += str;
    }

    return result;
}
extern "C" void ggml_abort(const char * file, int line, const char * fmt, ...) {
    va_list args;
    va_start(args, fmt);
    std::fprintf(stderr, "%s:%d: ", file, line);
    std::vfprintf(stderr, fmt, args);
    std::fprintf(stderr, "\n");
    va_end(args);
    std::abort();
}
'''
# The schemas as the application declares them: (C# file, constant name, label in the generated file).
SCHEMAS = [
    ("src/GlpiPilot/Core/RelaisAgentProtocol.cs", "PlanSchema", "RelaisAgentProtocol.PlanSchema"),
    ("src/GlpiPilot/Core/RelaisAgentProtocol.cs", "AnswerSchema", "RelaisAgentProtocol.AnswerSchema"),
    ("src/GlpiPilot/Core/RelaisLocalModel.cs", "Schema", "RelaisLocalModel.Schema"),
]


def schema_text(path, name):
    source = (ROOT / path).read_text(encoding="utf-8")
    # Raw string literals of one JSON line, as written in both files.
    match = re.search(r'const string ' + re.escape(name) + r' = """\s*(.*?)\s*""";', source, re.S)
    if not match or "\n" in match.group(1):
        raise ValueError(f"{path}: {name} is not a one-line raw string literal")
    json.loads(match.group(1))
    return match.group(1)


def fetch(folder):
    for name, expected in (SOURCES | SHIM_SOURCE).items():
        url = f"https://raw.githubusercontent.com/ggml-org/llama.cpp/{COMMIT}/{name}"
        request = urllib.request.Request(url, headers={"User-Agent": "GLPI-Pilot-build/5"})
        with urllib.request.urlopen(request, timeout=90) as response:
            data = response.read()
        if hashlib.sha256(data).hexdigest() != expected:
            raise ValueError(f"{name}: downloaded SHA-256 mismatch")
        target = folder / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
    upstream = (folder / "common/common.cpp").read_text(encoding="utf-8")
    for name in ("string_join", "string_split", "string_repeat"):
        pattern = r"^std::[^\n]+\b" + name + r"\([^\n]*\) \{[\s\S]*?^\}"
        original, copied = re.search(pattern, upstream, re.M), re.search(pattern, SHIM, re.M)
        if not original or not copied or original.group() != copied.group():
            raise ValueError(f"{name}: the linker shim differs from the pinned upstream source")


def build(folder, compiler):
    (folder / "main.cpp").write_text(MAIN, encoding="utf-8")
    (folder / "shim.cpp").write_text(SHIM, encoding="utf-8")
    exe = folder / ("j2g.exe" if sys.platform == "win32" else "j2g")
    units = ["main.cpp", "shim.cpp"] + [n for n in SOURCES if n.endswith(".cpp")]
    subprocess.run([compiler, "-std=c++17", "-O1", "-I", "common", "-I", "include", "-I", "ggml/include", "-I", "vendor",
                    *units, "-o", str(exe)], cwd=folder, check=True)
    return exe


def render(grammars):
    lines = ["// <auto-generated>",
             "// Written by build-tools/relais_grammar.py with common/json-schema-to-grammar.cpp of llama.cpp b13077",
             f"// ({COMMIT}). Do not edit: change the schema, then run the script.",
             "// </auto-generated>",
             "#nullable enable",
             "using System.Security.Cryptography;",
             "using System.Text;",
             "",
             "namespace GlpiPilot.Core;",
             "",
             "/// <summary>The grammar llama-completion builds from each JSON schema of the application (--json-schema).</summary>",
             "internal static class RelaisGrammars",
             "{",
             f'    internal const string Converter = "llama.cpp b13077 {COMMIT} common/json-schema-to-grammar.cpp";',
             "    // Keyed by the SHA-256 of the UTF-8 schema: a changed schema has no grammar until the script runs again.",
             "    private static readonly Dictionary<string, string> BySchema = new(StringComparer.Ordinal)",
             "    {"]
    for label, schema, grammar in grammars:
        if '""""' in grammar:
            raise ValueError(f"{label}: grammar cannot be written as a raw string literal")
        lines.append(f"        // {label}")
        lines.append(f'        ["{hashlib.sha256(schema.encode("utf-8")).hexdigest()}"] = """"')
        lines.extend("            " + line for line in grammar.rstrip("\n").split("\n"))
        lines.append('            """" + "\\n",')
    lines += ["    };",
              "",
              "    internal static string? For(string schema) =>",
              "        BySchema.GetValueOrDefault(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schema))));",
              "}",
              ""]
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="fail if the committed file differs from a fresh conversion")
    parser.add_argument("--compiler", default=shutil.which("c++") or "clang++")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as temporary:
        folder = Path(temporary)
        fetch(folder)
        exe = build(folder, args.compiler)
        grammars = []
        for index, (path, name, label) in enumerate(SCHEMAS):
            schema = schema_text(path, name)
            source = folder / f"schema{index}.json"
            source.write_text(schema, encoding="utf-8")
            grammar = subprocess.run([str(exe), str(source)], check=True, capture_output=True).stdout.decode("utf-8")
            if grammar.startswith("%llguidance") or "root ::=" not in grammar or any(ord(c) > 127 for c in grammar):
                raise ValueError(f"{label}: unexpected converter output")
            grammars.append((label, schema, grammar))
    text = render(grammars)
    if args.check:
        if OUTPUT.read_text(encoding="utf-8") != text:
            print(f"{OUTPUT.relative_to(ROOT)} differs from the grammars of the current schemas: run build-tools/relais_grammar.py", file=sys.stderr)
            return 1
        print("Relais grammars match their schemas.")
        return 0
    OUTPUT.write_text(text, encoding="utf-8", newline="\n")
    print(f"Wrote {OUTPUT.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
