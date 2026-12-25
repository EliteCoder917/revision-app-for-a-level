# Supabase setup

This repository is already connected to the owner's project. Follow these steps to use your own.

About 15 minutes. The app works without this, so do it only when you want accounts and sync.

1. **Create a project** at [supabase.com](https://supabase.com). A London region keeps data in the UK.
2. **Create the database.** Open **SQL Editor**, paste all of [`supabase/setup.sql`](../supabase/setup.sql) and press **Run**. It's safe to run again.
3. **Choose how sign-up works.** The simple way: in **Authentication > Sign In / Providers > Email**, turn **Confirm email** off. New accounts then work straight away with just an email and password. The catch is that people can sign up with an address that isn't theirs.

   To check addresses instead, keep it on, set the code length to 6, and paste `supabase/templates/confirmation.html` into *Confirm signup* and `recovery.html` into *Reset password* under **Authentication > Emails**. The app needs the `{{ .Token }}` code, not a link.
4. **Add an email sender (optional).** You only need one for email codes and **Forgot password**. Supabase's built-in sender only emails your own team, a few times an hour. Without one, nobody can reset a forgotten password in the app.
5. **Connect the app.** Copy the project URL and the **publishable** (anon) key into `src/Revision.App/appsettings.json`, then build again. This key is meant to be public. Never put the secret or service-role key in the app: it refuses to start if you do.
6. **Create your account first**, before sharing the app. The first account becomes the owner. Everyone else can sign up and start straight away.

Accounts and sync now work. The steps below are only for AI marking.

## AI marking with Gemini

Your Gemini key stays on the server, so nobody needs their own. Everyone using it must be 18 or over. Google requires the paid plan when you share an app with other people in the UK.

1. Copy `.env.example` to `.env`, fill in `GEMINI_API_KEY`, and check the two prices.
2. Send the settings to your project and deploy the function:

   ```powershell
   npx supabase secrets set --env-file .env
   npx supabase functions deploy ai-gateway
   ```

3. In the app, each person chooses **AI marking with my account** in Settings.

To switch Gemini off, set `ALLOW_GEMINI=false`, or run `update app_settings set allow_gemini = false;`. Either one is enough.

If you only want AI marking for yourself, you don't need any of this. Paste your key into the app's Settings instead.

## AI marking from your own PC instead

The server never talks to a model directly on your network. It goes through a small gateway that checks a secret key.

1. Install a model, for example with Ollama: `ollama pull <model>`. Check that the model's licence suits your use.
2. Start the gateway with a long random key:

   ```powershell
   $env:REVISE_GATEWAY_KEY = python -c "import secrets; print(secrets.token_hex(32))"
   python tools/model-gateway/gateway.py --model <model>
   ```

3. Publish `http://127.0.0.1:8787` through an https tunnel, such as Cloudflare Tunnel. Never open the model's own port to the internet.
4. Deploy the server function and its secrets with the Supabase CLI:

   ```powershell
   npx supabase login
   npx supabase link --project-ref <your-project-ref>
   npx supabase secrets set AI_BASE_URL=https://<your-tunnel>/v1 AI_MODEL=<model> AI_API_KEY=<gateway key>
   npx supabase functions deploy ai-gateway
   ```

5. Run `update app_settings set ai_provider = 'openai_compatible';`. In the app, each person chooses **AI marking with my account** in Settings.

Marking only works while your PC, the model and the tunnel are running. Otherwise answers wait in a queue, and students can mark their own.

## Daily allowances

Each person has their own allowance, which resets at midnight UK time. There are no groups and nothing to approve. Failed calls and repeats of the same request cost nothing. Change the limits in the SQL editor:

```sql
update app_settings set daily_per_person = 50;                    -- AI requests each person gets a day
update app_settings set monthly_limit_micropence = 500 * 1000000; -- most you'll pay for everyone in a month: 500p
update app_settings set ai_enabled = false;                       -- switches AI marking off for everyone
```

Anyone with the app can sign up, so keep the monthly limit on. It relies on the prices in `AI_PRICE_INPUT` and `AI_PRICE_OUTPUT`. For a second safety net, set a budget in Google's billing settings too.

## Things that are off on purpose

- **Payments** aren't in the app. The unfinished work is on a separate `paid-credit` branch.
