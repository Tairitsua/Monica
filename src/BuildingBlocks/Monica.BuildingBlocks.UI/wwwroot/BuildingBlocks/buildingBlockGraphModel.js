// Graph grouping and edge aggregation. The server supplies the visible population and group identities.
export const groupKeyForBlock = (record, dimension) => record.groups[dimension] ?? "all";

export function describeGroup(model, dimension, key) {
    return model.groups[dimension]?.[key]
        ?? { key, label: key, sub: "", role: "neutral", sortOrder: 90, runtimeStatus: null };
}

/** Build a dense directed matrix only after finding groups with an actual flow. */
export function computeDimensionFlowMatrix(model, visibleNodes, visibleEdges, dimension) {
    const buckets = new Map();
    for (const record of visibleNodes) {
        const key = groupKeyForBlock(record, dimension);
        let bucket = buckets.get(key);
        if (!bucket) buckets.set(key, bucket = { count: 0, topBlock: record, incoming: 0, outgoing: 0, targets: new Map() });
        bucket.count++;
        if (record.totalDegree > bucket.topBlock.totalDegree ||
            record.totalDegree === bucket.topBlock.totalDegree && record.dependedByCount > bucket.topBlock.dependedByCount)
            bucket.topBlock = record;
    }

    for (const edge of visibleEdges) {
        const source = model.recordByKey.get(edge.source);
        const target = model.recordByKey.get(edge.target);
        if (!source || !target) continue;
        const from = buckets.get(groupKeyForBlock(source, dimension));
        const toKey = groupKeyForBlock(target, dimension);
        from.outgoing++;
        buckets.get(toKey).incoming++;
        from.targets.set(toKey, (from.targets.get(toKey) ?? 0) + 1);
    }

    const ids = [...buckets.keys()].filter(key => {
        const bucket = buckets.get(key);
        return bucket.incoming + bucket.outgoing > 0;
    }).sort((a, b) => {
        const da = describeGroup(model, dimension, a);
        const db = describeGroup(model, dimension, b);
        return da.sortOrder - db.sortOrder || buckets.get(b).count - buckets.get(a).count || a.localeCompare(b);
    });
    const meta = ids.map(id => {
        const bucket = buckets.get(id);
        const { label, sub, role, runtimeStatus } = describeGroup(model, dimension, id);
        return { id, label, sub, role, runtimeStatus, count: bucket.count, topBlock: bucket.topBlock,
            outEdges: bucket.outgoing, inEdges: bucket.incoming };
    });
    const matrix = ids.map(id => {
        const targets = buckets.get(id).targets;
        return ids.map(target => targets.get(target) ?? 0);
    });
    return { dimension, ids, meta, matrix, edgeTotal: visibleEdges.length, isolatedGroupCount: buckets.size - ids.length };
}
