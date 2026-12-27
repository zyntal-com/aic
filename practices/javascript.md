---
extensions: .js, .mjs, .cjs, .jsx, .ts, .tsx, .vue, .svelte
words: javascript, typescript, js, ts, node, nodejs, react, vue, svelte, angular, next, express, jquery, npm, vite
---
## JavaScript and TypeScript
- Look in package.json for the module type, framework, scripts and versions. Use the package manager whose lock file is there. Add no package for what a few lines or the platform can do.
- const by default, let when it changes, never var. `===`, `?.`, `??`, destructuring, template literals, ES modules.
- TypeScript: strict, no `any` (use unknown and narrow it), union types with a discriminator instead of many optional fields, `satisfies` over `as`. Types at borders, inference inside. Validate data from outside at run time too.
- async/await with try/catch where you can do something about the error. No floating promises. Promise.all for independent work. fetch does not fail on 404 or 500: check response.ok. Use AbortController to cancel.
- In the browser: textContent instead of innerHTML for data, addEventListener instead of inline handlers, event delegation for lists, scripts with type="module" or defer.
- reduce with a start value, sort with a comparison function, and a copy (toSorted, spread) instead of changing arrays of others.
- React: function components, state as small and as low as possible, compute instead of storing what can be derived, effects only to synchronise with something outside and with cleanup, stable keys from the data.
- Node: node: prefix for built-in modules, validate input, central error handling, no synchronous file access in request handlers, configuration from the environment.
- Amounts of money in whole cents. Dates as ISO strings in UTC, shown with Intl.
- Check with `node --check file`, `npx tsc --noEmit`, and the lint and test scripts of the project.
