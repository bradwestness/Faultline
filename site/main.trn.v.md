# faultline_site/main

Pure-Terrane Slipform + Tarmac static site builder entrypoint for **`faultline.westness.cc`**.

Renders `index.html` and `sitemap.xml` from compile-time verified Tarmac views, audits internal
links and `#anchor` fragments via `ext/slipform/site_index::ssg_check_links`, emits
`wasm/terrane.boot.mjs` from `ext/browser/bridge::boot_module_js`, copies static site assets
(`styles.css`, `robots.txt`, `og-image.png`, and `assets/oss/*`) into the output directory
(default `site/dist`, or `--out <dir>` / positional `<dir>`), and supports `--serve [--port <N>]`
live-reload local preview via `ext/slipform/serve::slipform_serve`.

## Permissions
- Only: `alloc, async, clock, fs, io, net, rng`

## Dependencies
- `std` (allow: `alloc, async, clock, fs, io, net, rng`)
- `ext/slipform` (allow: `alloc, async, clock, fs, io, net, rng`)
- `ext/browser` (allow: `alloc`)

## Limits
- Wasm size: <= 768 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Max fn params: <= 10
- Max fn branches: <= 35
- Max file lines: <= 450
- Overflow: checked

## Behavior

### `parse_out_dir(args: bytes) -> bytes`

Parses `--out <dir>` or a positional `<dir>` argument, defaulting to `"site/dist"` when omitted
or when only flags such as `--serve` / `--port <N>` are passed.

- Returns `len(result) >= 1`

| args | returns |
| --- | --- |
| "" | "site/dist" |
| "  --out dist  " | "dist" |
| "site/dist" | "site/dist" |
| "--serve --port 8081" | "site/dist" |

### `main(args: string) -> int`

Builds the complete Faultline static landing site into the target output directory and verifies
all internal links and `#anchor` references. Pass `--serve` (with optional `--port <N>`, default
`8080`) to launch Slipform's live-reload preview server on `127.0.0.1:<port>`. Returns `0` on
success or `1` if link checking fails, a required write or asset copy fails, or preview server
binding fails.

- Returns `result == 0 or result == 1`
