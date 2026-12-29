# faultline_site_client/main

Pure-Terrane browser WebAssembly controller (`Only: alloc, dom`) replacing all inline UI
JavaScript on **`faultline.westness.cc`**.

## Permissions
- Only: `alloc, dom`

## Dependencies
- `std/core` (allow: `pure`)
- `std/alloc` (allow: `alloc`)
- `ext/browser` (allow: `alloc, dom`)

## Limits
- Wasm size: <= 64 KB
- Memory: <= 2 MB
- Fuel: <= 1,000,000
- Max fn params: <= 10
- Max fn branches: <= 35
- Max file lines: <= 450
- Overflow: checked

## Behavior

### `trim_ascii(s: bytes) -> bytes`

Trims leading and trailing ASCII whitespace (`' '`, `'\t'`, `'\n'`, `'\r'`) from `s`.

- Returns `len(result) <= len(s)`

| s | returns |
| --- | --- |
| "  hello  " | "hello" |
| "\n\tdotnet add package Faultline\n" | "dotnet add package Faultline" |
| "   " | "" |

### `parse_seed_i64(s: bytes) -> int`

Parses a non-negative ASCII decimal seed string (`"42"`, `"481516"`, `"1337"`), returning `42` on
empty or non-numeric input.

- Returns `result >= 0`

| s | returns |
| --- | --- |
| "42" | 42 |
| "481516" | 481516 |
| "1337" | 1337 |
| "" | 42 |

### `mount() -> unit`

Mounts the system-aware `#theme-toggle` switcher, clipboard copy handlers on `[data-copy-target]`,
and the interactive deterministic seismograph pen recorder (`#seismo-svg`, `.seed-btn`,
`#seismo-replay`).

- Unchecked: `browser DOM event listeners, timers, matchMedia, and clipboard host FFI`
