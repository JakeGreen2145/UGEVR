"""CPU handoff for one externally synchronized final stereo presentation.

The producer owns completion, exclusivity and provenance. No graphics API or
driver calls. The output is a candidate for the independent scene observer,
never authorization or proof that a runtime supplied the pixels.
"""
from copy import deepcopy
import re
from threading import Lock

from diagnostics import steamxr_evidence as evidence


WIDTH = 2048
HEIGHT = 1024
ROW = WIDTH * 4


class FinalSurfaceCopy:
    """Single-use selection made before the producer offers a completed map.

    The source context manager must hold an exclusive read lease until exit.
    No result escapes if acquisition, validation, copying or release fails.
    """

    def __init__(self, compositor, luid, frame_id, ticks):
        evidence.process(compositor, "vrcompositor.exe")
        evidence.require(re.fullmatch("[a-f0-9]{16}", luid) and int(luid, 16), "adapter LUID")
        evidence.require(evidence.integer(ticks) > compositor["startTicks"], "stale presentation")
        self._lock = Lock()
        self._selection = dict(compositor=deepcopy(compositor), luid=luid, ticks=ticks,
                               frameId=evidence.integer(frame_id, 1, 2**64 - 1),
                               width=WIDTH, height=HEIGHT, format="BGRA8")

    def collect(self, source):
        with self._lock:
            selected = self._selection
            evidence.require(selected is not None, "presentation already consumed")
            self._selection = None
        pixels = None
        with source as (observed, pitch, mapped):
            evidence.exact(observed, selected, "different final presentation")
            evidence.integer(pitch, ROW, ROW + 4096)
            evidence.require(pitch % 4 == 0, "unaligned pitch")
            with memoryview(mapped) as view:
                evidence.require(view.ndim == 1 and view.c_contiguous and view.itemsize == 1 and
                                 view.nbytes == pitch * HEIGHT, "invalid staging map")
                # Alignment bytes may contain data left by another transfer.
                # Retain only the visible raster and declare its actual pitch.
                with view.cast("B") as raw:
                    pixels = b"".join(raw[y * pitch:y * pitch + ROW] for y in range(HEIGHT))
        # A context manager may have suppressed an exception inside the lease.
        evidence.require(pixels is not None, "incomplete final presentation")
        return dict(selected, kind="present", pitch=ROW, sha256=evidence.digest(pixels)), pixels
