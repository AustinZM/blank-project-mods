"""Content-defined chunking for mod packages: splits a file into chunks whose edges depend on the bytes
around them, so an insertion or change early in a file leaves the later chunks the same. A mod update
then only carries the chunks the installed version doesn't have.

The manager (src/ModUpdate.cs) cuts the same way; any change here must be made there too, and the
format version in the manifest bumped.

Edges: s = sum of GEAR[byte] over the last WINDOW bytes (uint32, wrapping); a chunk may end after a
byte where s & MASK == 0, once it is at least MIN_SIZE long; it ends at MAX_SIZE regardless. GEAR[i] is
the first four bytes (little endian) of sha256(b"bpmod-cdc" + bytes([i])).
"""
import hashlib
import numpy as np

WINDOW = 48
MASK = (1 << 16) - 1          # about 64 KB on average
MIN_SIZE = 16 * 1024
MAX_SIZE = 256 * 1024
BLOCK = 16 << 20              # bytes scanned at a time

GEAR = np.array([int.from_bytes(hashlib.sha256(b"bpmod-cdc" + bytes([i])).digest()[:4], "little") for i in range(256)],
                dtype=np.uint64)


def _candidates(data):
    """Offsets just after every byte where the window sum hits the mask (ascending)."""
    n = len(data)
    out = []
    arr = np.frombuffer(data, dtype=np.uint8)
    for start in range(0, n, BLOCK):
        lo = max(0, start - WINDOW + 1)
        end = min(n, start + BLOCK)
        g = GEAR[arr[lo:end]]
        c = np.cumsum(g, dtype=np.uint64)
        idx = np.arange(start - lo, end - lo)
        prev = idx - WINDOW
        s = c[idx] - np.where(prev >= 0, c[np.maximum(prev, 0)], 0)
        s = (s & 0xFFFFFFFF).astype(np.uint32)
        hit = np.nonzero((s & MASK) == 0)[0]
        out.append(hit + start + 1)
    return np.concatenate(out) if out else np.zeros(0, dtype=np.int64)


def cuts(data):
    """Chunk end offsets for data (the last one is len(data))."""
    n = len(data)
    if n == 0:
        return []
    cand = _candidates(data)
    ends, start = [], 0
    while start < n:
        i = np.searchsorted(cand, start + MIN_SIZE, side="left")
        nxt = int(cand[i]) if i < len(cand) else n
        end = min(nxt, start + MAX_SIZE, n)
        ends.append(end)
        start = end
    return ends


def chunks(data):
    """[(sha256 hex, offset, size)] for data."""
    out, start = [], 0
    for end in cuts(data):
        piece = data[start:end]
        out.append((hashlib.sha256(piece).hexdigest(), start, end - start))
        start = end
    return out
