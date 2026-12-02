# Upstream pin

Exact source tree: `hashblen/mhy-kcp` commit
`1acf4ba5938ff91f7f2d2a31e16bf1f8d2db9c8f`, MIT licensed. It is vendored as
the root Cargo patch so both pinned parser forks use this reviewed revision.

Pengo replaces deprecated `u32::max_value()` calls with the identical `u32::MAX`
constant for compatibility with newer Rust compilers. Wire behavior is unchanged.
The three substitutions are the entire `src/kcp.rs` patch; its normalized LF
SHA-256 is `39bd6efdf362b36c729ee4f0b5b941841bbadd6f41a1664cf8500e02f4e48fa4`.
