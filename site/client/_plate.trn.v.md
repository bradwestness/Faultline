# faultline_site_client

Pure-Terrane, Z3-verified browser WebAssembly controller (`Only: alloc, dom`) powering
client-side interactivity on **`faultline.westness.cc`** via `ext/browser/{js,dom,ux,device}`
and `terrane.boot.mjs` — zero hand-written UI JavaScript:
- System-aware light/dark observatory theme toggle (`#theme-toggle`, `matchMedia`, `localStorage`)
- One-click clipboard copy buttons (`[data-copy-target]`) with `.copied` confirmation state
- Interactive deterministic seismograph pen recorder (`#seismo-svg`, seed switching, animated stylus sweep, and reduced-motion support)

## Permissions
- Only: `alloc, dom`

## Dependencies
- `std/core` (allow: `pure`)
- `std/alloc` (allow: `alloc`)
- `ext/browser` (allow: `alloc, dom`)

## Entrypoint
- `main::mount`

## Limits
- Wasm size: <= 64 KB
- Memory: <= 2 MB
- Fuel: <= 1,000,000
- Max fn params: <= 10
- Max fn branches: <= 35
- Max file lines: <= 450
- Overflow: checked
