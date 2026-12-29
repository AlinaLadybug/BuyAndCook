# BuyAndCook — guide for Claude Code

BuyAndCook turns a few chosen recipes into one shopping list, then builds a cart in a Ukrainian grocery store (Silpo, Metro). The Silpo cart page is in Ukrainian, the older recipe page is still in English; code is in English.

Start here:
1. `tasks/TODO.md` — open decisions and unfinished work.
2. `docs/PROJECT.md` — what the product does, integration status.
3. `docs/BRANCHES.md` — which branch is which.

## Which branch
- `feature/silpo-mcp` is the ACTIVE branch: the Silpo cart through the official MCP server. It starts from `codex/mvp-plan-implementation`.
- `main` is the original prototype: one MAUI project in `BuyAndCook/`. Do not add features there.
- Ask the user before merging, rebasing, or deleting any branch.
- The `docs/`, `tasks/`, `.claude/` folders are untracked on `main`. They do not exist on the codex branch, so they carry over when switching.

## Commands
- Build web: `dotnet build src/BuyAndCook.Web/BuyAndCook.Web.csproj` (verified: 0 errors, 4 warnings).
- Run web: `dotnet run --project src/BuyAndCook.Web/BuyAndCook.Web.csproj` → http://localhost:5165
- Unit tests: `dotnet test tests/BuyAndCook.Web.Tests`
- E2E setup, once: `npm install && npx playwright install chromium`
- E2E, deterministic stub: `SILPO_API_STUB=true npx playwright test`
- The Silpo cart flow is tested on the stub only: the real one writes to a real cart. Metro e2e: `METRO_E2E=true npx playwright test`
- Mobile `src/BuyAndCook.Mobile`: needs MAUI workloads, not verified here.

## Autonomy
- Do the work yourself instead of asking the owner to run steps: commands, installs, service setup (Neon, Render), CLI sign-ins, and clicks in the owner's system browser, where they are already signed in.
- Ask the owner only for what you cannot do: a password, a one-time code, a payment, or a decision that is theirs.
- For now everything must be free: use only free tiers, no paid plans, and do not add a payment card.
- Still ask first before merging, rebasing, deleting a branch or data, or spending money. Never print or commit secrets.
- Models: Sonnet writes code, Opus is consulted and does not write code, Haiku does routine tasks. One pull request per step.

## Working rules
- Read `agents.md` on the codex branch. Its rule: after each step in `plan.md`, run build, run tests, then commit and push.
- State the success check before coding: a build, a test, or a manual step.
- Minimum code that solves the task. Surgical diffs: do not reformat or move files you do not need to touch.
- Never commit secrets, cookies, tokens, or HAR captures. `artifacts/` is gitignored; keep it that way.
- Do not touch the stray file `er.email alinaladybug23@gmail.com` at repo root. See `tasks/TODO.md`.
- Grocery providers stay behind `IGroceryProvider` and the provider registry, so a new store plugs in without UI rewrites.

## Silpo integration (web)
- Code: `src/BuyAndCook.Web/Silpo`, page `/silpo`. Server: `https://mcp.silpo.ua/mcp`, sign-in through OAuth with PKCE.
- Do not call unofficial Silpo APIs from the web app. The old `SilpoApiClient` is used by the mobile app only.
- Silpo terms (https://ai-factory.silpo.ua/terms): never store or log product data, prices, carts or addresses; no background calls; no price comparison with other stores. Only tokens (encrypted) and the user's own search words are stored.
- Never remove or replace what is already in the guest's cart. Write only after the user presses the button.
- Other people may use the app only after Silpo approves the integration; the owner handles that.
- Metro UI is hidden: `MetroApi:Enabled` in `appsettings.json`.

## Layout
- `src/BuyAndCook.Domain` — entities: Recipe, Ingredient, MealPlanItem, IngredientMapping.
- `src/BuyAndCook.Application` — `Abstractions/` interfaces, `Services/ShoppingListGenerator`, Silpo and Metro models.
- `src/BuyAndCook.Infrastructure` — SQLite repositories, Silpo and Metro API clients, provider registry, recipe data service.
- `src/BuyAndCook.Mobile` — .NET MAUI Blazor Hybrid app (Android, iOS, Mac Catalyst, Windows). Main UI: `Pages/Main.razor`.
- `src/BuyAndCook.Web` — ASP.NET Core Blazor Web App (interactive server). Pages: Home, SilpoPage, MetroCartPage.
- `e2e/` — Playwright specs. `scripts/` — Silpo HAR capture and analysis.
- Root `*.md` — planning and integration notes (`plan.md`, `plan-*.md`, `silpo_*.md`, `metro_api_usage.md`).

## Layout (main branch, legacy)
- `BuyAndCook/` — single MAUI project (net8.0 targets). `ViewModels/MainViewModel.cs` holds 2 hard-coded sample recipes. `Services/ShoppingListGenerator.cs` sums ingredients by name and unit.

## Slash commands
- `/check` — build and test the project, report pass or fail per step.
- `/next` — pick the next task from `tasks/TODO.md`, plan it, wait for a go-ahead.
