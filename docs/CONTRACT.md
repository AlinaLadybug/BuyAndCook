# Contract: importer, backend, app

## recipes.json (importer writes, backend reads)
Path: `artifacts/recipes.json` (gitignored; the repo is public, never commit recipe data). Backend setting: `Recipes:Path`; without it, use the committed sample data.

```json
{ "recipes": [ { "id": "src-123", "name": "Борщ", "imageUrl": null, "sourceUrl": "https://…",
  "ingredients": [ { "name": "Олія", "quantity": 2, "unit": "ст. л." } ], "steps": ["…"] } ] }
```
- `id`: from the source's own id, never the array index.
- `author`: optional string (may be absent or null), here and in the API response.
- `quantity`: number. `½` = 0.5; a range takes the upper bound; unknown amount = 0.
- `unit`: `г кг мл л ч. л. ст. л. шт зубчик щіпка`, `за смаком`, or a passthrough (`пучок`, `банка`, `головка`, `пакетик`, `мг`). `склянка` = 250 `мл` for liquids, grams for dry goods.
- `name`: nominative, capitalised, no preparation notes ("Олія", not "олії").
- Lines that cannot be parsed are never dropped silently: print them.
- quantity 0: show only the unit; the shopping list merges an unknown amount into a known one of the same name.

## API (JSON, `/api`)
Auth: ASP.NET Core Identity `MapIdentityApi` under `/api/auth`; `Authorization: Bearer <accessToken>`.

| Route | Auth | Request | Success |
|---|---|---|---|
| POST /api/auth/register | no | {email,password} | 200 |
| POST /api/auth/login | no | {email,password} | 200 {tokenType,accessToken,expiresIn,refreshToken} |
| POST /api/auth/refresh | no | {refreshToken} | 200, same as login |
| DELETE /api/account | yes | | 204 |
| GET /api/recipes | no | | 200 [{id,name,imageUrl,ingredientCount}] |
| GET /api/recipes/{id} | no | | 200 full recipe as above, `steps` empty unless signed in (bearer or website cookie); 401 rejected token; 404 |
| GET /api/plan | yes | | 200 {recipeIds:[]} |
| PUT /api/plan/{recipeId} | yes | | 204; 404 unknown |
| DELETE /api/plan/{recipeId} | yes | | 204 |
| GET /api/saved | yes | | 200 {recipeIds:[]} |
| PUT /api/saved/{recipeId} | yes | | 204; 404 unknown |
| DELETE /api/saved/{recipeId} | yes | | 204 |
| GET /api/shopping-list | yes | | 200 {items:[{name,quantity,unit}]} |

Errors: 400 `{errors:{Code:[..]}}` on registration, 401, 429 on rate limit. `/api` never returns HTML.
Client: on 401 refresh once and retry, then show login. Ticked items stay on the device.

## Web pages
`/saved` (saved recipes, signed in only) and `/silpo` use the same accounts (Blazor login page). The bearer token never goes into a URL; disconnecting Silpo does not sign the user out.
