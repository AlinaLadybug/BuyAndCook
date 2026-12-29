# Deploy: Render (free web service) + Neon (PostgreSQL)

## 1. Neon
1. Create a project at https://neon.tech, region Frankfurt (same as `render.yaml`).
2. Open **Connect**, turn **Connection pooling** off (the app runs migrations on start), copy the `postgresql://…` string.

## 2. Render
1. At https://dashboard.render.com choose **New → Blueprint**, pick this repository and the branch that contains `render.yaml`.
2. Fill the values it asks for:

| Variable | Value |
|---|---|
| `DATABASE_URL` | the Neon string. `ConnectionStrings__Postgres` also works and wins if both are set |
| `SilpoMcp__PublicUrl` | `https://<service>.onrender.com`, no path. Leave empty if the address is not known yet |
| `Cors__Origins` | comma-separated web origins of the app client, e.g. `https://app.example.com`. Empty: `http://localhost:8081` only |

3. After the service exists, open **Environment → Secret Files → Add Secret File**: filename `recipes.json`, contents = your `artifacts/recipes.json`. Save and redeploy.
4. Set `SilpoMcp__PublicUrl` to the address Render shows, if you left it empty.

## recipes.json
- Never commit it: the repository is public.
- Render limit: all secret files of a service together must be under **1 MB**. Check with `wc -c artifacts/recipes.json` (limit about 1000000). To shrink: `jq -c . artifacts/recipes.json > artifacts/recipes.min.json`.
- Without the file, recipe pages and `/api/recipes` fail: `Recipes__Path` points at it. To use the sample recipes instead, delete that variable.

## Check
1. `curl https://<service>.onrender.com/api/recipes` returns your recipes.
2. Register on the site, then restart the service: the account still works.

## Free plan limits
- The service sleeps after 15 minutes without traffic; the next request takes about a minute.
- The disk is not persistent. Accounts, plans, tokens and sign-in keys are in Neon.
- No health check path is set, so Render only checks that the port is open and does not wake the database.
- The sign-in rate limit counts by the address of the last proxy hop, so several users can share one limit (`RateLimits__AuthPerMinute`, default 20).

## Run the image locally
`DATABASE_URL` is required: the image has no writable folder for the SQLite fallback.
```sh
docker build -t buyandcook .
docker run -p 8080:8080 -e DATABASE_URL=postgresql://user:password@host:5432/db buyandcook
```
