// Graph grouping and edge aggregation. The server supplies the visible population and group identities.
export const groupKeyForBlock = (record, dimension) => record.groups[dimension] ?? "all";

export function describeGroup(model, dimension, key) {
    return model.groups[dimension]?.[key]
        ?? { key, label: key, sub: "", role: "neutral", sortOrder: 90, runtimeStatus: null };
}

export function computeDimensionFlowMatrix(model, visibleNodes, visibleEdges, dimension) {
    const dim = dimension;
    const bucketBlocks = new Map();

    for (const r of visibleNodes) {
        const gKey = groupKeyForBlock(r, dim);
        if (!bucketBlocks.has(gKey)) bucketBlocks.set(gKey, []);
        bucketBlocks.get(gKey).push(r);
    }

    const keys = [...bucketBlocks.keys()].sort((a, b) => {
        const da = describeGroup(model, dim, a);
        const db = describeGroup(model, dim, b);
        return (da.sortOrder - db.sortOrder) || (bucketBlocks.get(b).length - bucketBlocks.get(a).length) || a.localeCompare(b);
    });

    const idx = new Map(keys.map((k, i) => [k, i]));
    const matrix = keys.map(() => keys.map(() => 0));
    const outCount = keys.map(() => 0);
    const inCount = keys.map(() => 0);

    for (const e of visibleEdges) {
        const src = model.recordByKey.get(e.source);
        const tgt = model.recordByKey.get(e.target);
        if (!src || !tgt) continue;
        const si = idx.get(groupKeyForBlock(src, dim));
        const ti = idx.get(groupKeyForBlock(tgt, dim));
        if (si == null || ti == null) continue;
        matrix[si][ti] += 1;
        outCount[si] += 1;
        inCount[ti] += 1;
    }

    const meta = keys.map((key, i) => {
        const desc = describeGroup(model, dim, key);
        const list = (bucketBlocks.get(key) ?? [])
            .slice()
            .sort((a, b) => b.totalDegree - a.totalDegree || b.dependedByCount - a.dependedByCount);
        return {
            id: key,
            kind: key,
            label: desc.label,
            sub: desc.sub,
            role: desc.role,
            icon: desc.icon,
            runtimeStatus: desc.runtimeStatus ?? null,
            count: list.length,
            outEdges: outCount[i],
            inEdges: inCount[i],
            topBlock: list[0] ?? null
        };
    });

    const activeIndices = meta.map((m, i) => (m.outEdges + m.inEdges > 0 ? i : -1)).filter(i => i >= 0);
    const activeIds = activeIndices.map(i => keys[i]);
    const activeMeta = activeIndices.map(i => meta[i]);
    const activeMatrix = activeIndices.map(i => activeIndices.map(j => matrix[i][j]));

    return {
        dimension: dim,
        ids: activeIds,
        meta: activeMeta,
        matrix: activeMatrix,
        edgeTotal: visibleEdges.length,
        isolatedGroupCount: keys.length - activeIds.length
    };
}
