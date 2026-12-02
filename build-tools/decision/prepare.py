"""Train the French intent router and produce the CPU/OpenVINO model without build dependencies."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import random
import re
import shutil
import struct
import unicodedata
import xml.etree.ElementTree as ET
import zipfile

WIDTH = 512
LABELS = ["search", "read", "next", "solutions", "modules", "objects", "clarify"]
WHEEL_SHA = "865d2e7e947e544d67117cf79dc160241584ce2138dd5a878e91053ba4f50bf0"
RUNTIME = ["openvino.dll", "openvino_c.dll", "openvino_ir_frontend.dll", "openvino_intel_npu_plugin.dll",
           "openvino_intel_npu_compiler.dll", "openvino_intel_npu_compiler_loader.dll", "openvino_intel_npu_vm_runtime.dll",
           "tbb12.dll", "tbbbind_2_5.dll", "tbbmalloc.dll", "tbbmalloc_proxy.dll"]


def features(text):
    ascii_text = "".join(c for c in unicodedata.normalize("NFD", text.lower().replace("œ", "oe")) if unicodedata.category(c) != "Mn")
    words = re.findall(r"[a-z]+|[0-9]+", ascii_text)
    words = ["num" if word.isdigit() else word for word in words]
    vector = {}
    def add(key, weight):
        code = 2166136261
        for char in key:
            code = ((code ^ ord(char)) * 16777619) & 0xFFFFFFFF
        slot = code % WIDTH
        vector[slot] = vector.get(slot, 0) + weight
    for i, word in enumerate(words):
        add("w:" + word, 2)
        padded = "^" + word + "$"
        for j in range(len(padded)-2):
            add("c:" + padded[j:j+3], 0.5)
        if i: add("b:" + words[i-1] + " " + word, 1)
    norm = math.sqrt(sum(x*x for x in vector.values())) or 1
    return {i: x/norm for i, x in vector.items()}


def train():
    rows = []
    for line in Path(__file__).with_name("intents.txt").read_text(encoding="utf-8").splitlines():
        if line.startswith("["): label = LABELS.index(line.strip("[]"))
        elif line: rows.append((features(line), label))
    # SGD on multiclass cross entropy; deterministic order and no external training data.
    rng = random.Random(42)
    weights = [[0.0] * len(LABELS) for _ in range(WIDTH)]
    bias = [0.0] * len(LABELS)
    for epoch in range(110):
        rng.shuffle(rows)
        rate = 0.6 / (1 + epoch / 35)
        for vector, target in rows:
            scores = [b + sum(weights[i][j]*x for i,x in vector.items()) for j,b in enumerate(bias)]
            exps = [math.exp(score - max(scores)) for score in scores]
            denom = sum(exps)
            for j in range(len(LABELS)):
                grad = rate * (exps[j]/denom - int(j == target))
                bias[j] -= grad
                for i,x in vector.items(): weights[i][j] -= grad*x
    return weights,bias


def ir(weights, bias):
    n = len(bias)
    graph = ET.Element("net", name="relais_intention_fr", version="11")
    layers = ET.SubElement(graph, "layers")
    edges = ET.SubElement(graph, "edges")
    def layer(idx, name, kind, version, data=None):
        node=ET.SubElement(layers,"layer",id=str(idx),name=name,type=kind,version=version)
        if data: ET.SubElement(node,"data",data)
        return node
    def ports(node, role, dims, first=0):
        group=ET.SubElement(node,role)
        for j, shape in enumerate(dims,first):
            port=ET.SubElement(group,"port",id=str(j),precision="FP32")
            for d in shape: ET.SubElement(port,"dim").text=str(d)
    def edge(a,p,b,q):
        ET.SubElement(edges,"edge",{"from-layer":str(a),"from-port":str(p),"to-layer":str(b),"to-port":str(q)})
    values = [x for row in weights for x in row]
    ports(layer(0,"features","Parameter","opset1",dict(shape=f"1,{WIDTH}",element_type="f32")),"output",[[1,WIDTH]])
    ports(layer(1,"weights","Const","opset1",dict(shape=f"{WIDTH},{n}",element_type="f32",offset="0",size=str(len(values)*4))),"output",[[WIDTH,n]])
    mul=layer(2,"projection","MatMul","opset1",dict(transpose_a="false",transpose_b="false"))
    ports(mul,"input",[[1,WIDTH],[WIDTH,n]]);ports(mul,"output",[[1,n]],2)
    ports(layer(3,"bias","Const","opset1",dict(shape=f"1,{n}",element_type="f32",offset=str(len(values)*4),size=str(n*4))),"output",[[1,n]])
    add=layer(4,"logits","Add","opset1",dict(auto_broadcast="numpy"));ports(add,"input",[[1,n],[1,n]]);ports(add,"output",[[1,n]],2)
    ports(layer(5,"output","Result","opset1"),"input",[[1,n]])
    for e in [(0,0,2,0),(1,0,2,1),(2,2,4,0),(3,0,4,1),(4,2,5,0)]: edge(*e)
    ET.indent(graph)
    return ET.tostring(graph, encoding="utf-8", xml_declaration=True), struct.pack("<"+"f"*(len(values)+n), *(values+bias))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output",required=True,type=Path)
    parser.add_argument("--wheel",type=Path,help="Official Windows x64 OpenVINO 2026.3.0 wheel")
    args = parser.parse_args()
    if args.wheel:
        with args.wheel.open("rb") as f:
            if hashlib.file_digest(f,"sha256").hexdigest() != WHEEL_SHA: parser.error("Unexpected OpenVINO wheel SHA-256.")
    out = args.output; out.mkdir(parents=True,exist_ok=True)
    xml,blob = ir(*train())
    (out/"intent.xml").write_bytes(xml); (out/"intent.bin").write_bytes(blob)
    manifest = dict(version=1,width=WIDTH,labels=LABELS,xmlSha256=hashlib.sha256(xml).hexdigest(),binSha256=hashlib.sha256(blob).hexdigest())
    (out/"intent.json").write_bytes((json.dumps(manifest, separators=(",",":"))+"\n").encode())
    if args.wheel:
        with zipfile.ZipFile(args.wheel) as z:
            for name in RUNTIME:
                target = out/"runtime"/name; target.parent.mkdir(exist_ok=True)
                with z.open("openvino/libs/"+name) as src,target.open("wb") as dst: shutil.copyfileobj(src,dst)
            for name in z.namelist():
                if not name.startswith("openvino-2026.3.0.dist-info/licenses/") or name.endswith("/"): continue
                target=out/"licenses"/name.split("/licenses/")[1];target.parent.mkdir(parents=True,exist_ok=True)
                with z.open(name) as src,target.open("wb") as dst: shutil.copyfileobj(src,dst)
    print(f"Generated {len(LABELS)} French intents at {out}")

if __name__ == "__main__": main()
