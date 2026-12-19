"""Bounded data-only inventory for the 2019.4.31f1 cooperative metadata layout."""
from struct import Struct, unpack_from


# From this editor's il2cpp-metadata.h. The 32 pairs describe byte ranges.
HEADER = 8 + 32 * 8
IMAGE = Struct("<10i")
TYPE = Struct("<17i8H2I")
METHOD = Struct("<5iI4H")
FIELD = Struct("<iiI")
NESTED = Struct("<i")
PARAMETER = Struct("<iIi")
CORE = "UnityEngine.CoreModule.dll"
CALLBACK = "UnityEngine.Camera/CameraCallback"
INVOKE = f"System.Void {CALLBACK}::Invoke(UnityEngine.Camera)"
ACCESS = ("private_scope", "private", "family_and_assembly", "assembly", "family",
          "family_or_assembly", "public")
STATIC = {"get_main", "op_Equality", "FireOnPreRender", "ExecuteCommandBuffer",
          "Internal_ActiveSceneChanged", "Internal_SceneUnloaded", "add_activeSceneChanged",
          "remove_activeSceneChanged", "add_sceneUnloaded", "remove_sceneUnloaded"}


def check(condition):
    if not condition:
        raise ValueError("Invalid or unsupported cooperative declaration tables")


def indices(start, count, limit):
    if not count and start == -1:
        return range(0)
    check(0 <= start <= start + count <= limit)
    return range(start, start + count)


def inventory(raw, signatures):
    check(len(raw) >= HEADER and unpack_from("<III", raw) == (0xFAB11BAF, 24, HEADER))
    pairs = [unpack_from("<ii", raw, 8 + 8 * i) for i in range(32)]
    end = HEADER
    for offset, size in sorted(pairs):
        check(size >= 0 and 0 <= offset <= len(raw) - size)
        if size:
            check(offset >= end)
            end = offset + size

    def table(slot, layout, maximum):
        offset, size = pairs[slot]
        check(size % layout.size == 0 and size <= maximum * layout.size)
        return memoryview(raw)[offset:offset + size]

    strings, length = pairs[2]

    def name(index):
        check(0 <= index < length)
        start = strings + index
        stop = raw.find(b"\0", start, min(strings + length, start + 513))
        check(stop >= start)
        return raw[start:stop].decode("utf-8")

    methods = table(5, METHOD, 500000)
    parameters = table(10, PARAMETER, 1000000)
    fields = table(11, FIELD, 500000)
    nested = table(15, NESTED, 100000)
    types = table(19, TYPE, 100000)
    images = table(20, IMAGE, 1024)
    owners, by_value, seen = {}, {}, set()
    resolved = set()
    occupied = set()
    core_types = range(0)
    wanted = {signature.split(" ", 1)[1].split("::")[0] for signature in signatures}
    for image in IMAGE.iter_unpack(images):
        module = name(image[0])
        check(module and module not in seen)
        seen.add(module)
        image_types = indices(image[2], image[3], len(types) // TYPE.size)
        if module == CORE:
            core_types = image_types
        for i in image_types:
            check(i not in occupied)
            occupied.add(i)
            row = TYPE.unpack_from(types, i * TYPE.size)
            # TypeIndex is not a TypeDefinitionIndex. Only an exact by-value
            # join to a top-level definition can resolve a simple type here.
            check(row[2] >= 0 and row[2] not in by_value)
            by_value[row[2]] = None
            if module not in (CORE, "mscorlib.dll") or row[4] != -1:
                continue
            namespace, simple = name(row[1]), name(row[0])
            if not simple or "." in simple:
                continue
            full = namespace + "." + simple
            if full.startswith("System." if module == "mscorlib.dll" else "UnityEngine."):
                check(full not in resolved)
                resolved.add(full)
                by_value[row[2]] = full
            if module == CORE and full in wanted:
                check(full not in owners)
                owners[full] = (i, row)
    check(len(occupied) == len(types) // TYPE.size)

    def describe(signature):
        result, member = signature.split(" ", 1)
        owner, method = member.split("::")
        key, args = method[:-1].split("(")
        if key in ("get_onPreRender", "set_onPreRender"):
            return dict(state="field_projection", field="UnityEngine.Camera::onPreRender")
        if owner not in owners:
            return dict(state="owner_not_observed")
        index, row = owners[owner]
        generic = "<" in args
        expected = [] if not args else [args] if generic else args.split(",")
        candidates = []
        check(row[17] <= 4096)
        for i in indices(row[10], row[17], len(methods) // METHOD.size):
            item = METHOD.unpack_from(methods, i * METHOD.size)
            check(item[1] == index)
            if name(item[0]) != key or item[9] != len(expected) or item[4] != -1:
                continue
            flags = item[6]
            check((flags & 7) < len(ACCESS))
            if bool(flags & 16) != (key in STATIC):
                continue
            refs = [item[2]]
            for j in indices(item[3], item[9], len(parameters) // PARAMETER.size):
                refs.append(PARAMETER.unpack_from(parameters, j * PARAMETER.size)[2])
            check(min(refs) >= 0)
            actual = [by_value.get(ref) for ref in refs]
            if any(value and value != target for value, target in zip(actual, [result, *expected])):
                continue
            state = "shape_only" if generic or None in actual else "declaration_match"
            candidates.append(dict(state=state, visibility=ACCESS[flags & 7], static=bool(flags & 16)))
        if len(candidates) == 1:
            return candidates[0]
        return dict(state="ambiguous" if candidates else "not_observed")

    field = "owner_not_observed"
    field_type = "unknown"
    if "UnityEngine.Camera" in owners:
        _, camera = owners["UnityEngine.Camera"]
        check(camera[19] <= 4096 and camera[21] <= 4096)
        hits = []
        for i in indices(camera[9], camera[19], len(fields) // FIELD.size):
            label, ref, _ = FIELD.unpack_from(fields, i * FIELD.size)
            if name(label) == "onPreRender":
                check(ref >= 0)
                hits.append(ref)
        field = "name_observed" if len(hits) == 1 else "ambiguous" if hits else "not_observed"

        # Nested entries point to type definitions. The reverse owner and
        # field references are TypeIndex values, never definition row numbers.
        for i in indices(camera[13], camera[21], len(nested) // NESTED.size):
            child, = NESTED.unpack_from(nested, i * NESTED.size)
            check(child in core_types)
            row = TYPE.unpack_from(types, child * TYPE.size)
            check(row[4] == camera[2])
            if name(row[0]) == "CameraCallback":
                check(CALLBACK not in owners and name(row[1]) == "" and row[7] == -1)
                owners[CALLBACK] = (child, row)
                if hits == [row[2]]:
                    field_type = "callback_by_value"
    return dict(core_image=CORE in seen, on_pre_render_field=field,
                camera_callback=dict(invoke=describe(INVOKE), field_type=field_type),
                methods=[dict(signature=s, **describe(s)) for s in signatures])
