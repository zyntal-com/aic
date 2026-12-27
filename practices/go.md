---
extensions: .go
words: go, golang
---
## Go
- gofmt style, short names in small scopes, no stutter in package names. Handle every error and wrap it: fmt.Errorf("open %s: %w", name, err).
- context.Context as the first parameter. defer for closing. No goroutine without knowing when it ends. Protect shared data with a mutex or channels.
- Accept interfaces, return structs. Small interfaces where they are used. Zero values that work.
- Timeouts on http.Server and http.Client. Table-driven tests. Check with `go vet ./...` and `go test ./...`.
