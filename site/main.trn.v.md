# faultline_site/main

Pure-Terrane Slipform + Tarmac static site builder entrypoint for **`faultline.westness.cc`**.

Renders `index.html` and `sitemap.xml` from compile-time verified Tarmac views, emits
`wasm/terrane.boot.mjs` from `ext/browser/bridge::boot_module_js`, and copies static site assets
(`styles.css`, `robots.txt`, `og-image.png`, and `assets/oss/*`) into the output directory
(default `site/dist`, or `--out <dir>` / positional `<dir>`).

## Permissions
- Only: `alloc, io, fs`

## Dependencies
- `std` (allow: `alloc, io, fs`)
- `ext/browser` (allow: `alloc`)

## Limits
- Wasm size: <= 512 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Max fn params: <= 10
- Max fn branches: <= 35
- Max file lines: <= 450
- Overflow: checked

## Behavior

### `parse_out_dir(args: bytes) -> bytes`

Parses `--out <dir>` or a positional `<dir>` argument, defaulting to `"site/dist"`.

- Returns `len(result) >= 1`

| args | returns |
| --- | --- |
| "" | "site/dist" |
| "  --out dist  " | "dist" |
| "site/dist" | "site/dist" |

### `main(args: string) -> int`

Builds the complete Faultline static landing site into the target output directory, returning `0`
on success or `1` if a required write or asset copy fails.

- Returns `result == 0 or result == 1`
