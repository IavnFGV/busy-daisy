"""Average-linkage clustering that never holds the interpreter for long."""

import numpy as np

ROWS = 256


def average_clusters(vectors, limit):
    """Same groups as SciPy linkage('average', 'cosine') cut at `limit`.

    SciPy keeps the interpreter lock while it works, which grows with the square
    of the call length. The sound callbacks then wait, and Windows drops audio.
    """
    count = len(vectors)
    unit = np.asarray(vectors, dtype=np.float64)
    unit = unit / np.linalg.norm(unit, axis=1, keepdims=True)
    distance = np.empty((count, count), dtype=np.float32)
    for at in range(0, count, ROWS):
        rows = slice(at, at + ROWS)
        block = (1 - unit[rows] @ unit[at:].T).astype(np.float32)
        square = block[:, :len(block)]
        square[:] = (square + square.T) / 2
        # Both halves must be equal to the last bit, or the chain may never end.
        distance[rows, at:] = block
        distance[at:, rows] = block.T
    for index in range(count):
        distance[index, index] = np.inf

    sizes = np.ones(count)
    parent = np.arange(count)
    alive = np.ones(count, dtype=bool)
    chain = []
    cursor = 0
    while True:
        if not chain:
            while cursor < count and not alive[cursor]:
                cursor += 1
            if cursor == count:
                break
            chain.append(cursor)
        last = chain[-1]
        row = distance[last]
        near = int(row.argmin())
        # On a tie go back, otherwise the chain could run in a circle.
        if len(chain) > 1 and row[chain[-2]] <= row[near]:
            near = chain[-2]
        if row[near] > limit:
            # Average linkage never brings clusters closer, so this chain is final.
            alive[chain.pop()] = False
            continue
        if len(chain) < 2 or near != chain[-2]:
            chain.append(near)
            continue
        del chain[-2:]
        total = sizes[last] + sizes[near]
        merged = (row * sizes[last] + distance[near] * sizes[near]) / total
        merged[near] = merged[last] = np.inf
        distance[near] = merged
        distance[:, near] = merged
        distance[last] = np.inf
        distance[:, last] = np.inf
        sizes[near] = total
        parent[last] = near
        alive[last] = False

    for index in range(count):
        root = index
        while parent[root] != root:
            root = parent[root]
        parent[index] = root
    return np.unique(parent, return_inverse=True)[1] + 1
