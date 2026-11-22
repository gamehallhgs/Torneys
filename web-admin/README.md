# Painel de gestão (web-admin)

React + TypeScript + Vite + Tailwind + shadcn/ui. Em desenvolvimento corre no Docker: `make up` e abre http://localhost:5173.

- `make web-lint` / `make web-test` / `make web-build`: verificações (imagem Node descartável).
- `make web-install`: depois de alterar `package.json`.
- `make web-types`: gera os tipos da API (`src/api/schema.d.ts`).
- O Vite reencaminha `/api`, `/health` e `/dev` para a API, por isso o browser vê tudo na mesma origem (como em produção, atrás do Caddy).

## Rotas (11b)
`/entrar` · `/verificar` (MFA) · `/configurar-mfa` (primeiro acesso) · `/convite?token=…` · `/` (início) · `/seguranca`.
