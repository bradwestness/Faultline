# faultline_site

Pure-Terrane static site generator for **[faultline.westness.cc](https://faultline.westness.cc)**
powered by **Slipform**, **Tarmac** (`views/*.trn.{html,xml}`), and a pure-Terrane browser
WebAssembly controller (`client/`, `Only: alloc, dom`) — zero hand-written UI JavaScript.

## Permissions
- Only: `alloc, io, fs, dom`

## Dependencies
- `std` (allow: `alloc, io, fs`)
- `ext/browser` (allow: `alloc, dom`)

## Entrypoint
- `main`

## Limits
- Wasm size: <= 512 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Max fn params: <= 10
- Max fn branches: <= 35
- Max file lines: <= 450
- Overflow: checked
