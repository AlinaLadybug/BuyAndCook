---
description: Build and test the project, report pass or fail per step
---
Check project health on the current branch. Do not edit files.

1. Run `git branch --show-current`. If it is `main`, say so and stop.
2. Run `dotnet build src/BuyAndCook.Web/BuyAndCook.Web.csproj`. Report the error count and the first error lines.
3. Run `dotnet test tests/BuyAndCook.Web.Tests`. Report pass and fail counts.
4. If `node_modules` is missing, tell the user to run `npm install && npx playwright install chromium` and skip this step. Otherwise run `SILPO_API_STUB=true npx playwright test` and report pass and fail counts, plus the name of the first failing test.
5. Reply with one line per step: PASS, FAIL, or SKIPPED, with the reason.
