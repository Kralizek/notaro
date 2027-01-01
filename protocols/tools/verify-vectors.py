#!/usr/bin/env python3
"""Recomputes the golden vectors without any Notaro code. `--write` regenerates the expected values."""
import hashlib, json, math, pathlib, sys
from decimal import Decimal

VECTORS = pathlib.Path(__file__).resolve().parent.parent / "vectors"
SAFE = 2**53 - 1


def number(text):
    value = float(text)
    if not math.isfinite(value) or (value.is_integer() and abs(value) > SAFE):
        raise ValueError("range")
    if Decimal(text) != Decimal(repr(value)):
        raise ValueError("precision")
    return value


def es6(value):
    if value == 0:
        return "0"
    sign, digits, exponent = Decimal(repr(value)).normalize().as_tuple()
    digits = "".join(map(str, digits))
    point = exponent + len(digits)
    if 0 < point <= 21:
        text = digits.ljust(point, "0") if len(digits) <= point else f"{digits[:point]}.{digits[point:]}"
    elif -6 < point <= 0:
        text = "0." + "0" * -point + digits
    else:
        mantissa = digits if len(digits) == 1 else f"{digits[0]}.{digits[1:]}"
        text = f"{mantissa}e{'+' if point > 0 else '-'}{abs(point - 1)}"
    return ("-" if sign else "") + text


def quote(text):
    text.encode("utf-8")  # rejects lone surrogates
    short = {'"': '\\"', "\\": "\\\\", "\b": "\\b", "\t": "\\t", "\n": "\\n", "\f": "\\f", "\r": "\\r"}
    return '"' + "".join(short.get(c) or (f"\\u{ord(c):04x}" if c < " " else c) for c in text) + '"'


def canonical(value):
    if value is None or isinstance(value, bool):
        return {None: "null", True: "true", False: "false"}[value]
    if isinstance(value, str):
        return quote(value)
    if isinstance(value, (int, float)):
        return es6(number(repr(value)))
    if isinstance(value, list):
        return "[" + ",".join(map(canonical, value)) + "]"
    return "{" + ",".join(f"{quote(k)}:{canonical(value[k])}" for k in sorted(value, key=lambda k: k.encode("utf-16-be"))) + "}"


def unique(pairs):
    if len({k for k, _ in pairs}) != len(pairs):
        raise ValueError("duplicate")
    return dict(pairs)


def parse(text):
    def reject(_):
        raise ValueError("constant")
    return json.loads(text, object_pairs_hook=unique, parse_int=number, parse_float=number, parse_constant=reject)


def digest(value):
    return hashlib.sha256(canonical(value).encode()).hexdigest()


def environment(vector):
    """The contribution of an environment input on a system with case-sensitive names, or None when it is ambiguous."""
    fold = (lambda s: "".join(chr(ord(c) + 32) if "A" <= c <= "Z" else c for c in s)) if vector["ignoreCase"] else str
    variables = {}
    for name in map(fold, vector["variables"]):
        values = {value for present, value in vector["environment"].items() if fold(present) == name}
        if len(values) > 1:
            return None
        variables[name] = values.pop() if values else None
    return {"schema": "environment/1", "ignoreCase": vector["ignoreCase"], "variables": variables}


def main():
    write, wrong, count = "--write" in sys.argv, [], 0

    def expect(vector, key, actual):
        nonlocal count
        count += 1
        if write:
            vector[key] = actual
        elif vector.get(key) != actual:
            wrong.append(f"{vector.get('name')}: {key} is {vector.get(key)!r}, computed {actual!r}")

    documents = {name: json.loads((VECTORS / name).read_text("utf-8")) for name in ("canonical-json.json", "fingerprints.json")}
    for v in documents["canonical-json.json"]["valid"]:
        expect(v, "canonical", canonical(parse(v["json"])))
        expect(v, "sha256", digest(parse(v["json"])))
    for v in documents["canonical-json.json"]["invalid"]:
        count += 1
        try:
            canonical(parse(v["json"]))
            wrong.append(f"{v['name']}: accepted")
        except (ValueError, UnicodeEncodeError, OverflowError):
            pass
    for v in documents["fingerprints.json"]["fingerprints"]:
        expect(v, "fingerprint", digest({"version": 1, "validation": v["validation"], "inputs": parse(v["inputs"])}))
    for v in documents["fingerprints.json"]["commands"]:
        expect(v, "identity", "command:sha256:" + digest({"args": v["args"], "directory": v["directory"]}))
    for v in documents["fingerprints.json"]["structures"]:
        expect(v, "digest", digest(sorted(v["parts"], key=lambda p: p["validation"].encode("utf-16-be"))))
    for v in documents["fingerprints.json"]["snapshots"]:
        expect(v, "entriesDigest", digest(sorted(v["entries"], key=lambda e: e["path"].encode("utf-16-be"))))
    for v in documents["fingerprints.json"]["aliases"]:
        definition = {key: v[key] for key in ("command", "directory", "optionalPrefixes")}
        expect(v, "identity", f"alias:{v['alias']}:sha256:{digest(definition)}")
    for v in documents["fingerprints.json"]["environments"]:
        contribution = environment(v)
        expect(v, "digest", contribution and digest(contribution))
    if write:
        for name, content in documents.items():
            (VECTORS / name).write_text(json.dumps(content, indent=2) + "\n", "utf-8")
    print("\n".join(wrong) or f"{count} vector values {'written' if write else 'verified'}")
    return bool(wrong)


sys.exit(main())
