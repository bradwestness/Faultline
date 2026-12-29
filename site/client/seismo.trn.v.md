# faultline_site_client/seismo

Pure, Z3-verified fixed-point deterministic seismograph waveform generator, telemetry metadata
lookup, and SVG path serializer (`Only: alloc`).

## Permissions
- Only: `alloc`

## Dependencies
- `std/core` (allow: `pure`)
- `std/alloc` (allow: `alloc`)

## Limits
- Wasm size: <= 32 KB
- Memory: <= 1 MB
- Fuel: <= 1,000,000
- Max fn params: <= 10
- Max fn branches: <= 35
- Max file lines: <= 450
- Overflow: checked

## Behavior

### `sin_milli(mrad: int) -> int`

Computes `round(1000 * sin(mrad / 1000))` using Bhaskara I approximation in pure integer math.

- Returns `result >= -1000 and result <= 1000`

| mrad | returns |
| --- | --- |
| 0 | 0 |
| 1571 | 1000 |
| 3142 | 0 |
| 4713 | -1000 |

### `cos_milli(mrad: int) -> int`

Computes `round(1000 * cos(mrad / 1000))` via `sin_milli(mrad + 1571)`.

- Returns `result >= -1000 and result <= 1000`

| mrad | returns |
| --- | --- |
| 0 | 1000 |
| 3142 | -1000 |

### `exp_neg_milli(num: int, den: int) -> int`

Computes `round(1000 * exp(-num / den))` for non-negative `num` and positive `den`.

- Given `num >= 0 and den > 0`
- Returns `result >= 0 and result <= 1000`

| num | den | returns |
| --- | --- | --- |
| 0 | 22 | 1000 |

### `lcg_next(state: int) -> int`

Advances a deterministic MINSTD PRNG state (`(state * 48271) % 2147483647`).

- Given `state >= 1 and state < 2147483647`
- Returns `result >= 1 and result < 2147483647`

### `generate_y_tenths(seed: int, amp_pct: int) -> bytes`

Generates `153` deterministic seismic trace Y coordinates (in tenths of a pixel, clamped to
`[220, 1020]`, encoded as 2 bytes big-endian per point = `306` bytes) for `seed` and amplitude
percentage `amp_pct` (`0..200`).

- Given `amp_pct >= 0 and amp_pct <= 200`
- Returns `len(result) == 306`

### `point_y_tenths(pts: bytes, idx: int) -> int`

Extracts the `idx`-th Y coordinate in tenths of a pixel (`[220, 1020]`) from a 306-byte point buffer.

- Returns `result >= 220 and result <= 1020`

### `format_tenths(v: int) -> bytes`

Formats a non-negative tenths value (e.g., `600 -> "60.0"`, `7600 -> "760.0"`).

- Given `v >= 0 and v <= 100000`
- Returns `len(result) >= 3`

| v | returns |
| --- | --- |
| 0 | "0.0" |
| 600 | "60.0" |
| 7600 | "760.0" |
| 583 | "58.3" |

### `build_svg_path(pts: bytes, count: int) -> bytes`

Builds an SVG path `d` string (`"M0.0 <y0> L5.0 <y1> ..."`) for the first `count` points (`[2, 153]`).

- Returns `len(result) >= 12`

### `format_seed_label(seed: int) -> bytes`

Formats the telemetry seed readout (`"42 (0x0000002A)"`, `"481516 (0x000758EC)"`,
`"1337 (0x00000539)"`, or dynamic `"<seed> (0x<HEX>)"`).

- Returns `len(result) >= 6`

| seed | returns |
| --- | --- |
| 42 | "42 (0x0000002A)" |
| 481516 | "481516 (0x000758EC)" |
| 1337 | "1337 (0x00000539)" |

### `seed_wall_time(seed: int) -> bytes`

Returns the telemetry wall-clock readout for a preset seed (or default `"0.21 ms"`).

- Returns `len(result) >= 4`

| seed | returns |
| --- | --- |
| 42 | "0.19 ms" |
| 481516 | "0.24 ms" |
| 1337 | "0.16 ms" |
| 99 | "0.21 ms" |

### `seed_hash(seed: int) -> bytes`

Returns the deterministic trace hash readout for a preset seed (or default `"0x7F12A04C"`).

- Returns `len(result) >= 4`

| seed | returns |
| --- | --- |
| 42 | "0x9A4F1C2E" |
| 481516 | "0x3E7B82D1" |
| 1337 | "0xC41D0F8A" |
| 99 | "0x7F12A04C" |
