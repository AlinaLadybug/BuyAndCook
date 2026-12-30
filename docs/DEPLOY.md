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

## Sign-in with Google and Facebook
A button shows only when both values of its provider are set. Locally use `dotnet user-secrets`, on Render the environment variables. Never commit them.

| Provider | Where to create | Variables | Redirect URI |
|---|---|---|---|
| Google | https://console.cloud.google.com → APIs & Services → Credentials → OAuth client ID (Web) | `Authentication__Google__ClientId`, `Authentication__Google__ClientSecret` | `<site>/signin-google` |
| Facebook | https://developers.facebook.com → My Apps → Facebook Login | `Authentication__Facebook__AppId`, `Authentication__Facebook__AppSecret` | `<site>/signin-facebook` |

`<site>` is `http://localhost:5165` locally, `https://<service>.onrender.com` on Render.

## Password reset letters (Brevo)
Free plan: 300 letters a day. The app uses Brevo's HTTP API (SMTP is blocked on Render free).

1. Create a free account at https://www.brevo.com.
2. Add the sender address under **Senders, domains & dedicated IPs → Senders** and confirm it with the code Brevo mails to it. A free address such as Gmail may land in spam or be replaced by a Brevo address; a domain of your own, authenticated in Brevo, delivers better.
3. Create a key under **SMTP & API → API keys** (not an SMTP key). If Brevo blocks calls from unknown IP addresses, turn that off under **Security → Authorised IPs**: Render free has no fixed address.
4. Turn on anonymous tracking in the account settings. Brevo may still route the link in a letter through its own click-tracking address, and the API cannot turn that off for one letter: check the link in the first letter.
5. Set both variables, on Render in **Environment**, locally with `dotnet user-secrets`. Never commit them.

| Variable | Value |
|---|---|
| `Email__BrevoApiKey` | the API key |
| `Email__From` | the verified sender address |

The feature is on only when both are set and `SilpoMcp__PublicUrl` is an `https://` address: the links in letters are built from it alone. Otherwise the login page has no link and `/forgot-password` answers 404. The app sends at most one letter per account in 5 minutes, 5 per account and 250 in total per day (counted in memory).

In Development, `Email__UseStub=true` keeps letters in memory instead: read them at `/dev/letters?to=<email>`. It does nothing elsewhere.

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
