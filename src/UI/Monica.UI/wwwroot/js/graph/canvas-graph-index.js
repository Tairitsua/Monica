/** A uniform grid for world-space bounding boxes. Rebuild when the indexed geometry changes. */
export function createSpatialGrid(cellSize = 220) {
    const cells = new Map();
    let stamp = 0;
    const cell = value => Math.floor(value / cellSize);

    function insert(item, minX, minY, maxX, maxY) {
        const entry = { item, minX, minY, maxX, maxY, stamp: 0 };
        for (let y = cell(minY); y <= cell(maxY); y++) {
            for (let x = cell(minX); x <= cell(maxX); x++) {
                const key = x + ":" + y;
                let bucket = cells.get(key);
                if (!bucket) cells.set(key, bucket = []);
                bucket.push(entry);
            }
        }
    }

    function queryRect(minX, minY, maxX, maxY) {
        const result = [];
        const current = ++stamp;
        for (let y = cell(minY); y <= cell(maxY); y++) {
            for (let x = cell(minX); x <= cell(maxX); x++) {
                const bucket = cells.get(x + ":" + y);
                if (!bucket) continue;
                for (const entry of bucket) {
                    if (entry.stamp === current) continue;
                    entry.stamp = current;
                    if (entry.minX <= maxX && entry.maxX >= minX && entry.minY <= maxY && entry.maxY >= minY)
                        result.push(entry.item);
                }
            }
        }
        return result;
    }

    return {
        clear() { cells.clear(); stamp = 0; },
        insert, queryRect,
        queryPoint(x, y) { return queryRect(x, y, x, y); }
    };
}
