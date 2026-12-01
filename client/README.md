# Nemcache client

A small React + TypeScript app (built with Vite) that exercises the Nemcache HTTP and
WebSocket endpoints. It subscribes to the `click` key over `ws://localhost:8222/sub/` and
`PUT`s a new value to `http://localhost:8222/cache/click` each time the button is pressed.

```bash
yarn install
yarn dev     # dev server with HMR
yarn lint
yarn build   # production build into dist/
```

The Node version used in CI is pinned in `.nvmrc`.

## TypeScript version

TypeScript is pinned to the 6.0 line because `typescript-eslint` does not support the
TypeScript 7 API, and `yarn lint` fails against it. Dependabot is configured to skip
TypeScript 7 until that changes.
