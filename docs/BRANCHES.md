# Гілки репозиторію

Remote `origin`: https://github.com/AlinaLadybug/BuyAndCook.git

| Гілка | Статус | Коміти | Остання зміна |
|---|---|---|---|
| `feature/silpo-mcp` (локальна) | Активна розробка: кошик через офіційний MCP Сільпо | від codex | 2026-12-29 |
| `codex/mvp-plan-implementation` (тільки на origin) | База для feature/silpo-mcp | 25 поверх `main` | 2026-03-16 |
| `main` (local + origin) | Початковий прототип | 2 | 2025-04-14 |

## Чим відрізняються
- `main`: один MAUI-проєкт у `BuyAndCook/`, target net8.0, 2 рецепти-заглушки в `MainViewModel`.
- `codex/mvp-plan-implementation`: переїзд у `src/` (Domain, Application, Infrastructure, Mobile, Web), net10.0, Silpo + Metro, SQLite, Playwright e2e.
- Файли переміщені (`BuyAndCook/...` → `src/BuyAndCook.Mobile/...`). Злиття в `main` дасть велику зміну з перейменуваннями.

## Як перемкнутись
- На активну гілку: `git switch codex/mvp-plan-implementation`
- Назад на прототип: `git switch main`

## Не гілки
- `refs/t3/...` — службові посилання інструмента, у `git log --all` видно як `t3 checkpoint`. Ігнорувати.
