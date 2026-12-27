---
extensions: .rs
words: rust, cargo
---
## Rust
- Borrow instead of clone, &str and slices in parameters. Result with `?`; thiserror for libraries and anyhow for applications. No unwrap outside tests, except with a reason in expect.
- Enums and match make wrong states impossible. Newtypes for ids and units. Derive Debug. Iterators over index loops.
- No unsafe unless needed, with a SAFETY comment. Never hold a lock across an await.
- Check with `cargo clippy` and `cargo test`.
