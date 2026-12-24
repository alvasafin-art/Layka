"""Build the optional selection graphs from verified checkpoints.

Run export-selection.py INPUT_DIR OUTPUT_DIR. Supply the two unmodified
mobile_sam_*.onnx files from vietanhdev/segment-anything-onnx-models
(mobile_sam_20230629.zip) and config.json + model.safetensors from
hustvl/vitmatte-small-distinctions-646 at 6a0e75d7214b01f4d1163ede0f15b23afbbd480b.
Export with onnx 1.19.1, torch 2.11.0 (CPU inference), transformers 5.8.0.
Distribute with packaging/model-licenses/{Selection-NOTICE,Apache-2.0,ViTMatte-MIT}.txt.
"""

import hashlib
import io
import sys
from pathlib import Path

import numpy as np
import onnx
import torch
from onnx import helper, numpy_helper, TensorProto
from transformers import VitMatteForImageMatting

root = Path(sys.argv[1])
out = Path(sys.argv[2])
out.mkdir(parents=True, exist_ok=True)


def verify(name, digest):
    path = root / name
    if hashlib.sha256(path.read_bytes()).hexdigest() != digest:
        raise ValueError(f"Unexpected source hash for {name}")
    return path


# Re-export the two unsliced tensors in the pinned ONNX, before its single-mask ArgMax.
def triple(dec):
    m = onnx.load(dec)
    g = m.graph
    scores = "/iou_prediction_head/layers.2/Gemm_output_0"
    masks = "/Reshape_5_output_0"
    assert g.node[1092].output[0] == scores and g.node[1087].output[0] == masks
    assert g.node[1102].op_type == "ArgMax"
    wanted = {masks, scores}
    keep = []
    for n in reversed(g.node):
        if set(n.output) & wanted:
            keep.append(n)
            wanted.update(n.input)
    init = [t for t in g.initializer if t.name in wanted]
    inputs = [i for i in g.input if i.name in wanted]
    assert len(inputs) == 5 and all(i.name != "orig_im_size" for i in inputs)
    for field in [g.node, g.initializer, g.input, g.output, g.value_info]:
        del field[:]
    g.node.extend(keep[::-1])
    g.initializer.extend(init)
    g.input.extend(inputs)
    # Standard SAM multimask_output=True uses mask tokens 1,2,3 and omits token 0.
    g.initializer.append(
        numpy_helper.from_array(np.array([1, 2, 3], np.int64), "multimask_indices")
    )
    for src, dest, shape in [
        (masks, "low_res_masks", [1, 3, 256, 256]),
        (scores, "iou_predictions", [1, 3]),
    ]:
        g.node.append(
            helper.make_node(
                "Gather",
                [src, "multimask_indices"],
                [dest],
                axis=1,
                name="triple_" + dest,
            )
        )
        g.output.append(helper.make_tensor_value_info(dest, TensorProto.FLOAT, shape))
    m.doc_string = "Modified MobileSAM ONNX. Three native hypotheses per prompt. Resize raw logits to 1024, unpad and resize before thresholding."
    onnx.checker.check_model(m, full_check=True)
    return m


def pack(m, name_out, notice):
    g = m.graph
    ops = {inp: n.op_type for n in g.node for inp in n.input}
    orig = list(g.initializer)
    del g.initializer[:]
    dq = []
    for v in orig:
        name = v.name
        if v.data_type != 1 or len(v.raw_data) < 16384 or len(v.dims) < 2:
            g.initializer.append(v)
            continue
        a = numpy_helper.to_array(v)
        axis = (
            1
            if ops.get(name) in ("MatMul", "ConvTranspose")
            or (len(a.shape) > 2 and a.shape[0] == 1)
            else 0
        )
        sc = np.maximum(
            np.max(
                np.abs(a),
                axis=tuple(i for i in range(a.ndim) if i != axis),
                keepdims=True,
            )
            / 127,
            1e-10,
        )
        q = np.rint(a / sc).clip(-127, 127).astype("int8")
        ts = [
            numpy_helper.from_array(t, name + tag)
            for t, tag in zip(
                (q, sc.flatten(), np.zeros(sc.size, "int8")), ("_q", "_step", "_zero")
            )
        ]
        g.initializer.extend(ts)
        dq.append(
            helper.make_node(
                "DequantizeLinear",
                [t.name for t in ts],
                [name],
                axis=axis,
                name="Restore_" + name,
            )
        )
    nodes = list(g.node)
    del g.node[:]
    g.node.extend(dq + nodes)
    onnx.checker.check_model(m)
    m.metadata_props.add(key="layka.changes", value=notice)
    onnx.save(m, out / name_out)


enc = verify(
    "mobile_sam_encoder.onnx",
    "20deef402855b31222b528f52b04807e41ebe47216ac0e39a0729f43491a0209",
)
dec = verify(
    "mobile_sam_decoder.onnx",
    "22cf85e35d14182f4b4712364264c06b22edbef63f065189586f080ef4e2f325",
)
verify(
    "config.json", "ae1006f5a83227048b563b2e60709d4203e432b2276949ebef41a8cfeeeaf45f"
)
verify(
    "model.safetensors",
    "7bbe217ec9d6945679b6191ccd071006a3975675326312df1ecb5518488049a8",
)
pack(
    onnx.load(enc),
    "mobile-sam-encoder-int8.onnx",
    "MobileSAM by Chaoning Zhang et al. Layka converted weights to per-channel INT8. Apache-2.0.",
)
pack(
    triple(dec),
    "mobile-sam-decoder-int8.onnx",
    "MobileSAM, Meta SAM. Layka exposed 3 masks and compressed weights to INT8. Apache-2.0.",
)

model = VitMatteForImageMatting.from_pretrained(root, local_files_only=True).eval()
axes = {2: "height", 3: "width"}
buffer = io.BytesIO()
torch.onnx.export(
    model,
    (torch.zeros(1, 4, 320, 480),),
    buffer,
    input_names=["pixel_values"],
    output_names=["alphas"],
    dynamic_axes={"pixel_values": axes, "alphas": axes},
    opset_version=17,
    dynamo=False,
)
m = onnx.load_model_from_string(buffer.getvalue())
casts = []
for t in m.graph.initializer:
    if t.data_type != TensorProto.FLOAT:
        continue
    x = numpy_helper.to_array(t)
    if x.size < 256 or not np.isfinite(x).all() or np.max(abs(x)) > 65504:
        continue
    name = t.name
    t.CopyFrom(numpy_helper.from_array(x.astype(np.float16), name=name + "__compact"))
    casts.append(helper.make_node("Cast", [t.name], [name], to=TensorProto.FLOAT))
for c in reversed(casts):
    m.graph.node.insert(0, c)
m.metadata_props.add(
    key="layka.changes",
    value="Copyright (c) 2023 Hust Vision Lab. Layka exported ViTMatte Small D646 to ONNX with FP16 weights. See MIT and Apache-2.0 notices.",
)
onnx.checker.check_model(m)
onnx.save(m, out / "vitmatte-small-d646.onnx")
