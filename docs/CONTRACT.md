# Contract: importer, backend, app

## recipes.json (importer writes, backend reads)
Path: `artifacts/recipes.json` (gitignored; the repo is public, never commit recipe data). Backend setting: `Recipes:Path`; without it, use the committed sample data.

```json
{ "recipes": [ { "id": "src-123", "name": "Борщ", "imageUrl": null, "sourceUrl": "https://…",
  "ingredients": [ { "name": "Олія", "quantity": 2, "unit": "ст. л." } ], "steps": ["…"] } ] }
```
- `id`: from the source's own id, never the array index.
- `author`: optional string (may be absent or null), here and in the API response.
- `servings`: optional integer 1..100, only from a count of portions or persons; a range takes the upper bound. Pieces, weights and the like are left out, never guessed.
- `totalMinutes`: optional integer 1..10080, the source's cooking time; a range takes the upper bound.
- To add these three fields to an existing dataset without changing anything else: `python tools/recipe-import/update.py recipes.json recipes.new.json`.
- `quantity`: number. `½` = 0.5; a range takes the upper bound; unknown amount = 0.
- `unit`: `г кг мл л ч. л. ст. л. шт зубчик щіпка`, `за смаком`, or a passthrough (`пучок`, `банка`, `головка`, `пакетик`, `мг`). `склянка` = 250 `мл` for liquids, grams for dry goods.
- `name`: nominative, capitalised, no preparation notes ("Олія", not "олії").
- Lines that cannot be parsed are never dropped silently: print them.
- quantity 0: show only the unit; the shopping list merges an unknown amount into a known one of the same name.

### menus (optional)
Curated weekly menus without dates, next to `recipes` in the same file; missing means no menus.

```json
{ "recipes": [ … ], "menus": [ { "id": "home-week", "title": "Домашній тиждень", "author": "BuyAndCook", "topics": ["Для родини"],
  "dishes": [ { "day": 1, "meal": "dinner", "recipeId": "src-123" } ] } ] }
```
- `id`: unique, at most 60 characters, `^[a-z0-9]+(-[a-z0-9]+)*$` (it goes into the address of the menu). `title`: string. `author`: optional string. `topics`: optional array of strings.
- `day`: integer 1..7, Monday first. `meal`: `breakfast`, `lunch` or `dinner`. A week may be partly empty.
- A recipe appears once in a menu.
- The backend never fails on bad menu data: a menu without id, title or a `dishes` array, with a bad or repeated id, a dish with a bad day or meal and a repeated recipe are left out and logged by menu id.
- A dish with an unknown `recipeId` stays, marked unavailable (the page says "Рецепт недоступний"), and is logged.
- Menus keep the file order; dishes are ordered by day, then meal.
- `validate.py` reports all of the above; `crawl.py` keeps the existing `menus` when it writes the file again.

## API (JSON, `/api`)
Auth: ASP.NET Core Identity `MapIdentityApi` under `/api/auth`; `Authorization: Bearer <accessToken>`.

A password reset (on the website) ends the account's tokens at once: routes that need sign-in, and `GET /api/recipes/{id}` with a token, answer 401, and `/api/auth/refresh` refuses the old refresh token. `/api/auth/forgotPassword` and `/api/auth/resetPassword` answer 404: a password is restored only on the website.

Creating a two-factor key through `/api/auth/manage/2fa` changes the account's security stamp, so it ends the present tokens in the same way: sign in again.

| Route | Auth | Request | Success |
|---|---|---|---|
| POST /api/auth/register | no | {email,password} | 200 |
| POST /api/auth/login | no | {email,password} | 200 {tokenType,accessToken,expiresIn,refreshToken} |
| POST /api/auth/refresh | no | {refreshToken} | 200, same as login |
| DELETE /api/account | yes | | 204 |
| GET /api/recipes | no | | 200 [{id,name,imageUrl,ingredientCount,isOwn}]; signed in (bearer or website cookie) the person's own recipes follow the catalogue; 401 rejected token |
| GET /api/recipes/{id} | no | | 200 full recipe as above plus `isOwn` (`servings` and `totalMinutes` are null when unknown), `steps` empty unless signed in (bearer or website cookie); 401 rejected token; 404, also for someone else's own recipe |
| POST /api/own-recipes | yes | {name,sourceUrl?,author?,servings?,totalMinutes?,ingredients:[{name,quantity,unit}],steps:[""],submissionId?} | 201 {id}; 400; 409 `TooManyRecipes` |
| PUT /api/own-recipes/{id} | yes | as POST, plus {version} | 204; 400; 404 no such own recipe, also someone else's; 409 `ChangedMeanwhile` |
| DELETE /api/own-recipes/{id} | yes | | 204, also when there is no such recipe |
| GET /api/plan | yes | | 200 {recipeIds:[]} |
| PUT /api/plan/{recipeId} | yes | | 204; 404 unknown |
| DELETE /api/plan/{recipeId} | yes | | 204 |
| GET /api/saved | yes | | 200 {recipeIds:[]} |
| PUT /api/saved/{recipeId} | yes | | 204; 404 unknown |
| DELETE /api/saved/{recipeId} | yes | | 204 |
| GET /api/calendar?from=2026-12-28&to=2027-01-03 | yes | | 200 {entries:[{date,meal,recipeId,servings}]}; 400 |
| PUT /api/calendar/{date}/{meal}/{recipeId} | yes | {servings} | 204; 400; 404 unknown recipe or meal |
| DELETE /api/calendar/{date}/{meal}/{recipeId} | yes | | 204; 400 bad date; 404 unknown meal |
| POST /api/calendar/{date}/{meal}/{recipeId}/move | yes | {date,meal} | 204; 400 bad date; 404 unknown meal or missing entry; 409 the target meal already has this recipe |
| POST /api/calendar/weeks/{date}/move | yes | {date} | 200 {moved:[entry],stayed:[entry]}; 400 bad date or the same week; 404 the week is empty; 409 every dish is already in the target week |
| GET /api/list-days | yes | | 200 {dates:[]} |
| PUT /api/list-days/{date} | yes | | 204; 400 bad date; 409 the day has no dishes |
| DELETE /api/list-days/{date} | yes | | 204; 400 bad date |
| GET /api/shopping-list | yes | | 200 {items:[{name,quantity,unit}]} |

Calendar: `date`, `from`, `to` are `yyyy-MM-dd`; `meal` is `breakfast`, `lunch` or `dinner`; `from`..`to` is inclusive, at most 31 days; entries are ordered by date, meal, recipe. `servings` is 1..20; it scales the amounts of the shopping list (see List days). PUT adds the recipe to the meal or replaces its servings. Recipes no longer in the dataset are left out. The calendar is separate from the plan. Move changes the date and meal of an entry and keeps its servings; an entry is never lost or doubled; an old day left without dishes leaves the list days, the new day is not added to them. Moving to the same place is 204.

Both GET recipes routes always answer with `Cache-Control: no-store`.

Own recipes: a person's own, seen by no one else; for others the id is unknown. Ids are `own-` and 32 hex digits, never a catalogue id. Wherever a signed-in route takes or returns a recipe id, own recipes count like catalogue ones. They have no `imageUrl`; `sourceUrl` is empty without a source. Text is trimmed and control characters removed (line breaks become spaces), empty steps are dropped. Limits: 200 recipes; `name` 1..200; at most 100 ingredients, each with a `name` of 1..200, a `unit` of at most 50 and a `quantity` of 0..1000000; at most 60 steps of 2000 characters; 64 KB of stored text in total; `servings` 1..100; `totalMinutes` 1..10080; `sourceUrl` http or https. Error codes: `TooManyRecipes`, `InvalidName`, `InvalidSourceUrl`, `InvalidServings`, `InvalidTotalMinutes`, `TooManyIngredients`, `InvalidIngredient`, `TooManySteps`, `StepTooLong`, `TooLarge`. Deleting a recipe removes it from the plan, saved and the calendar, days left without dishes leave the list days. Deleting the account removes them.

Repeated send: `submissionId` is 32 hex digits, chosen by the client for one filled form (another form of it is ignored). The same content sent again with it is the same recipe: 201 with the same `id`, nothing written. Other content, or no `submissionId`, is another recipe.

Editing: a signed-in `GET /api/recipes/{id}` of an own recipe has a `version` string (catalogue recipes have none). `PUT` replaces the whole content: send every field as in `POST` (`submissionId` is not read), and the `version` the edit started from. The id stays, and so do the plan, saved and calendar rows. A missing or old `version` gives 409 `ChangedMeanwhile` and writes nothing, unless the stored content already equals the sent one (a repeated send): 204.

Week move: both `date`s are any day of their week (Monday to Sunday). Every dish of the source week goes to the same weekday and meal of the target week and keeps its servings; one whose recipe is already there stays. All or nothing. `moved` has the new dates, `stayed` what is still in the source week, entries shaped as in GET. List days follow the rule of a single move.

List days: the calendar days whose dishes are on the shopping list, `yyyy-MM-dd`, ordered. The shopping list is every planned recipe once plus every calendar entry of every listed day, each occurrence counted. A calendar entry of a listed day counts its amounts × entry `servings` / recipe `servings`; a recipe without `servings`, and a planned recipe, counts whole. Amounts are summed per occurrence and are not rounded in the response: clients round what they show. Dishes are not copied: a later change of the day changes the list. PUT and DELETE are idempotent; a day whose last dish is removed leaves the list; past days stay until removed.

Errors: 400 `{errors:{Code:[..]}}` on registration, the calendar, list days and own recipes (the same body with 409 `EmptyDay`, `Occupied`, `TooManyRecipes` and `ChangedMeanwhile`), 401, 429 on rate limit. `/api` never returns HTML.
Client: on 401 refresh once and retry, then show login. The app keeps ticked items on the device; the website keeps its own per account, there is no API for them.

## Web pages
`/saved` (own and saved recipes, signed in only), `/recipes/new` (adding an own recipe, signed in only) and `/silpo` use the same accounts (Blazor login page). The bearer token never goes into a URL; disconnecting Silpo does not sign the user out.
