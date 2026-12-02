# Upstream pin and Pengo patch

Exact source tree: `hashblen/auto-artifactarium` commit
`04421c4f8a7ed7e7b65bb5e6e59231d4e98405cf`, MIT licensed.

Pengo removes captured-field printing and payload/plaintext/ciphertext/session
seed tracing. Release logging is compile-time disabled. `mhy-kcp` is pinned to
`1acf4ba5938ff91f7f2d2a31e16bf1f8d2db9c8f`.

Pengo also rejects short or malformed packet, KCP, key, and protobuf buffers
instead of indexing or unwrapping attacker-controlled lengths.

Pengo binds one network flow and KCP conversation at a time, and wipes retained
key, seed, generator, and decrypted command state on replacement, reset, or drop
as applicable.

The manifest declares Nyx's existing Rust 1.86 minimum, so newer Clippy versions
do not suggest APIs unavailable to that supported toolchain. Runtime parser and
key-generation code are unchanged by this declaration.

The optional `receive_packet_with_context` API preserves normalized flow,
packet direction, KCP conversation, and a per-sniffer reconnect generation. It
marks midstream starts, reports bound-flow transport rejection, and counts
undecodable commands. The existing achievement API remains compatible. Synthetic
packet tests cover fragmentation, retransmission, foreign flows, reconnect,
disconnect, malformed commands, and generation exhaustion. These observations do
not authenticate accounts or qualify full inventories. KCP elapsed time now uses
a monotonic clock so wall-clock corrections cannot panic the capture session.
